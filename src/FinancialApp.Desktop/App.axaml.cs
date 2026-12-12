using System.IO;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;
using FinancialApp.Desktop.Services;
using FinancialApp.Desktop.ViewModels;
using FinancialApp.Desktop.Views;
using Microsoft.Extensions.Configuration;

namespace FinancialApp.Desktop;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        this.AttachDeveloperTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var startup = Task.Run(PrepareStartup);
            var window = new MainWindow();
            desktop.MainWindow = window;
            window.Opened += async (_, _) =>
            {
                // Let the splash paint before constructing the overview. Never wait for the network here.
                await Dispatcher.Yield(DispatcherPriority.Background);
                Startup session;
                try
                {
                    session = await startup;
                }
                catch (Exception error) when (error is IOException or InvalidOperationException
                    or UnauthorizedAccessException or FormatException or ArgumentException)
                {
                    window.ShowSettingsError();
                    return;
                }

                if (!window.IsVisible)
                {
                    session.Http.Dispose();
                    return;
                }

                window.Closed += (_, _) => session.Http.Dispose();
                var model = new MainWindowViewModel(session.Settings, session.Client,
                    new AvaloniaReportFileSaver(() => window.StorageProvider),
                    new AvaloniaImportFilePicker(() => window.StorageProvider), session.Store);
                var connecting = model.InitializeAsync(session.Companies);
                window.Content = new WorkspaceView { DataContext = model };
                window.Title = model.Title;
                await connecting;
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private sealed record Startup(AppSettings Settings, UserSettingsStore? Store, HttpClient Http,
        TitusBooksApiClient Client, Task<IReadOnlyList<OrganizationSummary>> Companies);

    private static Startup PrepareStartup()
    {
        var trialSocket = Environment.GetEnvironmentVariable("TITUSBOOKS_TRIAL_SOCKET");
        var path = GetUserSettingsPath();
        var settings = trialSocket is null
            ? LoadSettings(path)
            : new AppSettings
            {
                ApplicationName = "TitusBooks - Private trial - Data discarded on close",
                Api = new ApiSettings { BaseUrl = "http://localhost" }
            };
        var http = trialSocket is null ? CreateApiHttpClient(settings) : CreateTrialClient(trialSocket);
        var client = new TitusBooksApiClient(http);
        return new Startup(settings, trialSocket is null ? new UserSettingsStore(path) : null,
            http, client, client.ListOrganizationsAsync());
    }

    private static HttpClient CreateTrialClient(string path)
    {
        var endpoint = new UnixDomainSocketEndPoint(path);
        return new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(endpoint, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        }) { BaseAddress = new Uri("http://localhost") };
    }

    private static HttpClient CreateApiHttpClient(AppSettings settings)
    {
        try
        {
            var baseUri = ApiEndpointValidator.Validate(
                settings.Api.BaseUrl,
                settings.Api.AllowInsecureRemoteHttp);
            var timeoutSeconds = Math.Clamp(settings.Api.RequestTimeoutSeconds, 5, 300);

            return new HttpClient
            {
                BaseAddress = baseUri,
                Timeout = TimeSpan.FromSeconds(timeoutSeconds),
            };
        }
        catch (ArgumentException)
        {
            return new HttpClient();
        }
    }

    private static AppSettings LoadSettings(string userSettingsPath)
    {
        var currentDirectory = Directory.GetCurrentDirectory();
        var applicationDirectory = AppContext.BaseDirectory;
        var projectLocalSettings = Path.Combine(currentDirectory, "src", "FinancialApp.Desktop", "appsettings.Local.json");

        var configuration = new ConfigurationBuilder()
            .SetBasePath(applicationDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Local.json", optional: true)
            .AddJsonFile(Path.Combine(currentDirectory, "appsettings.json"), optional: true)
            .AddJsonFile(Path.Combine(currentDirectory, "appsettings.Local.json"), optional: true)
            .AddJsonFile(projectLocalSettings, optional: true)
            .AddJsonFile(userSettingsPath, optional: true)
            .Build();
        using var lifetime = configuration as IDisposable;
        return configuration.Get<AppSettings>() ?? new AppSettings();
    }

    private static string GetUserSettingsPath()
    {
        var applicationData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(applicationData, "TitusBooks", "settings.json");
    }
}
