using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;
using FinancialApp.Desktop.Services;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private static bool IsApiError(Exception exception) =>
        exception is HttpRequestException or InvalidOperationException or OperationCanceledException or System.Text.Json.JsonException;

    private void ShowError(Exception exception)
    {
        WorkspaceMessage = exception switch
        {
            HttpRequestException { StatusCode: null } => "Could not connect to the API. Check the address in Settings and retry.",
            OperationCanceledException => "The request timed out. Refresh to verify the result before retrying.",
            System.Text.Json.JsonException => "The API returned an invalid response. Check the API URL.",
            _ => exception.Message
        };
    }

    [ObservableProperty]
    private NavigationPage currentPage = NavigationPage.Home;

    [ObservableProperty]
    private string apiHealthMessage = "Connecting...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCompanySetup))]
    private bool isConnecting;

    [ObservableProperty]
    private string workspaceMessage = "Load or create an organization to begin.";

    [ObservableProperty]
    private string apiBaseUrl = string.Empty;

    [ObservableProperty]
    private bool allowInsecureRemoteHttp;

    [ObservableProperty]
    private string newOrganizationName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompany), nameof(ShowCompanySetup))]
    private OrganizationSummary? selectedOrganization;

    public bool ShowCompanySetup => !IsConnecting && !HasCompany;

    public bool HasCompany => SelectedOrganization is not null;

    private readonly TitusBooksApiClient? apiClient;
    private readonly UserSettingsStore? userSettingsStore;
    private readonly int apiRequestTimeoutSeconds;
    private ApiSettings savedApiSettings;

    public MainWindowViewModel()
        : this(new AppSettings())
    {
    }

    public MainWindowViewModel(
        AppSettings settings,
        TitusBooksApiClient? apiClient = null,
        IReportFileSaver? reportFileSaver = null,
        IImportFilePicker? importFilePicker = null,
        UserSettingsStore? userSettingsStore = null)
    {
        this.apiClient = apiClient;
        this.reportFileSaver = reportFileSaver;
        this.importFilePicker = importFilePicker;
        this.userSettingsStore = userSettingsStore;
        savedApiSettings = settings.Api;
        apiRequestTimeoutSeconds = settings.Api.RequestTimeoutSeconds;
        Title = settings.ApplicationName;
        ApiBaseUrl = settings.Api.BaseUrl;
        AllowInsecureRemoteHttp = settings.Api.AllowInsecureRemoteHttp;
        ApiEndpointSummary = $"API target: {settings.Api.BaseUrl}";
        filingStatus = FilingOptions.FirstOrDefault(option => option.Status == settings.FederalFilingStatus)
            ?? FilingOptions[0];
    }

    public string Title { get; }

    public string ApiEndpointSummary { get; }

    public string ApiTransportMessage =>
        AllowInsecureRemoteHttp
            ? "Remote HTTP is enabled. Use this only on a trusted development network."
            : "HTTPS is required when the API is not running on this computer.";

    public string PageTitle => CurrentPage switch
    {
        NavigationPage.Home => "Overview",
        NavigationPage.Accounts => "Chart of accounts",
        NavigationPage.Transactions => "Transactions",
        NavigationPage.Imports => "Import transactions",
        NavigationPage.Reports => "Reports",
        NavigationPage.Ledger => "Ledger and adjustments",
        NavigationPage.Reconciliation => "Reconciliation",
        _ => "Company setup"
    };

    public bool IsHomePage => CurrentPage == NavigationPage.Home;

    public bool IsSetupPage => CurrentPage == NavigationPage.Setup;

    public bool IsAccountsPage => CurrentPage == NavigationPage.Accounts;

    public bool IsTransactionsPage => CurrentPage == NavigationPage.Transactions;

    public bool IsImportsPage => CurrentPage == NavigationPage.Imports;

    public bool IsReportsPage => CurrentPage == NavigationPage.Reports;

    public bool IsReconciliationPage => CurrentPage == NavigationPage.Reconciliation;

    public ObservableCollection<OrganizationSummary> Organizations { get; } = [];

    [RelayCommand]
    private async Task NavigateAsync(string page)
    {
        if (Enum.TryParse<NavigationPage>(page, ignoreCase: true, out var targetPage))
        {
            CurrentPage = targetPage;
            if (targetPage == NavigationPage.Home)
            {
                await LoadDashboardAsync();
            }
            else if (targetPage == NavigationPage.Reports && SelectedOrganization is not null)
            {
                await LoadReportAsync();
            }
            else if (targetPage == NavigationPage.Ledger)
            {
                await RunLedgerAsync();
            }
            else if (targetPage == NavigationPage.Imports)
            {
                await LoadImportedTransactionsAsync();
            }
            else if (targetPage == NavigationPage.Reconciliation && !string.IsNullOrWhiteSpace(ReconciliationStatementEndBalance))
            {
                await LoadReconciliationAsync();
            }
        }
    }

    [RelayCommand]
    private async Task SaveApiSettingsAsync()
    {
        if (userSettingsStore is null)
        {
            WorkspaceMessage = "User settings storage is not available.";
            return;
        }

        try
        {
            var endpoint = ApiEndpointValidator.Validate(ApiBaseUrl, AllowInsecureRemoteHttp);
            var settings = new ApiSettings
            {
                BaseUrl = endpoint.AbsoluteUri.TrimEnd('/'),
                RequestTimeoutSeconds = apiRequestTimeoutSeconds,
                AllowInsecureRemoteHttp = AllowInsecureRemoteHttp,
            };

            await userSettingsStore.SaveAsync(new DesktopUserSettings
            {
                Api = settings,
                FederalFilingStatus = FilingStatus?.Status ?? FederalFilingStatus.Single,
            });
            savedApiSettings = settings;
            ApiBaseUrl = settings.BaseUrl;
            WorkspaceMessage = "API settings saved. Restart TitusBooks to use the new endpoint.";
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or IOException
            or UnauthorizedAccessException)
        {
            ShowError(exception);
        }
    }

    [RelayCommand]
    public async Task LoadOrganizationsAsync()
    {
        if (apiClient is null)
        {
            WorkspaceMessage = "API client is not configured.";
            return;
        }

        if (!IsConnecting)
        {
            await InitializeAsync(apiClient.ListOrganizationsAsync());
        }
    }

    public async Task InitializeAsync(Task<IReadOnlyList<OrganizationSummary>> companies)
    {
        IsConnecting = true;
        ApiHealthMessage = "Connecting...";
        WorkspaceMessage = "Connecting to the bookkeeping server...";
        try
        {
            var organizations = await companies;
            ApiHealthMessage = "API is reachable.";
            var selectedId = SelectedOrganization?.Id;
            SelectedOrganization = null;
            Organizations.Clear();

            foreach (var organization in organizations)
            {
                Organizations.Add(organization);
            }

            SelectedOrganization = Organizations.FirstOrDefault(item => item.Id == selectedId)
                ?? Organizations.FirstOrDefault();
            if (SelectedOrganization is null)
            {
                ClearAccountState();
            }

            WorkspaceMessage = Organizations.Count == 0
                ? "Create an organization to start bookkeeping."
                : "Organizations loaded.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ApiHealthMessage = "Connection failed.";
            ShowError(exception);
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand]
    public async Task CreateOrganizationAsync()
    {
        if (apiClient is null)
        {
            WorkspaceMessage = "API client is not configured.";
            return;
        }

        if (string.IsNullOrWhiteSpace(NewOrganizationName))
        {
            WorkspaceMessage = "Organization name is required.";
            return;
        }

        try
        {
            var organization = await apiClient.CreateOrganizationAsync(new CreateOrganizationCommand(NewOrganizationName.Trim()));
            Organizations.Add(organization);
            SelectedOrganization = organization;
            NewOrganizationName = string.Empty;
            WorkspaceMessage = "Organization created.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    partial void OnSelectedOrganizationChanged(OrganizationSummary? value)
    {
        OnPropertyChanged(nameof(PageTitle));
        ClearAccountState();
        if (value is null)
        {
            return;
        }

        _ = LoadAccountsForOrganizationAsync(value);
        if (CurrentPage == NavigationPage.Home)
        {
            _ = LoadDashboardAsync();
        }
        else if (CurrentPage == NavigationPage.Imports)
        {
            _ = LoadImportedTransactionsAsync();
        }
    }

    partial void OnCurrentPageChanged(NavigationPage value)
    {
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(IsHomePage));
        OnPropertyChanged(nameof(IsSetupPage));
        OnPropertyChanged(nameof(IsAccountsPage));
        OnPropertyChanged(nameof(IsTransactionsPage));
        OnPropertyChanged(nameof(IsImportsPage));
        OnPropertyChanged(nameof(IsReportsPage));
        OnPropertyChanged(nameof(IsLedgerPage));
        OnPropertyChanged(nameof(IsReconciliationPage));
    }

    partial void OnAllowInsecureRemoteHttpChanged(bool value)
    {
        OnPropertyChanged(nameof(ApiTransportMessage));
    }

    private void ClearAccountState()
    {
        ResetLedger();
        Interlocked.Increment(ref accountLoadVersion);
        Interlocked.Increment(ref registerLoadVersion);
        Accounts.Clear();
        RegisterEntries.Clear();
        TransactionAmount = string.Empty;
        TransactionMemo = string.Empty;
        NewAccountName = string.Empty;
        AccountSubtype = string.Empty;
        importCsvContent = null;
        ImportTab = 0;
        Rules = null;
        Shopify = null;
        ResetInboxNotice();
        ImportFileName = null;
        CsvHeaders.Clear();
        ResetImportPreview();
        DefaultImportCurrency = SelectedOrganization?.BaseCurrency ?? "USD";
        ReconciliationStatementEndBalance = string.Empty;
        ChartSearch = "";
        ChartRows = [];
        SelectedChartRow = null;
        SelectedFromAccount = null;
        SelectedToAccount = null;
        SelectedRegisterAccount = null;
        SelectedImportCategory = null;
        SelectedImportPostingAccount = null;
        SelectedReconciliationAccount = null;
        ClearInbox();
        ImportPostingAccountOptions.Clear();
        ReconciliationAccountOptions.Clear();
        ReconciliationTransactions.Clear();
        Interlocked.Increment(ref dashboardLoadVersion);
        Interlocked.Increment(ref importLoadVersion);
        Interlocked.Increment(ref reconciliationLoadVersion);
        ClearDashboard();
        ClearReport();
        RefreshAccountOptions();
    }
}
