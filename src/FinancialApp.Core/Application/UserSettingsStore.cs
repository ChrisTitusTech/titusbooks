using System.Text.Json;
using System.Text.Json.Serialization;
using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Application;

public sealed class UserSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string filePath;
    private readonly SemaphoreSlim writeLock = new(1, 1);

    public UserSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.filePath = filePath;
    }

    public string FilePath => filePath;

    public async Task SaveApiSettingsAsync(ApiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var existingFilingStatus = await ReadExistingFilingStatusAsync(cancellationToken);
        await SaveAsync(
            new DesktopUserSettings
            {
                Api = settings,
                FederalFilingStatus = existingFilingStatus
            },
            cancellationToken);
    }

    public async Task SaveAsync(DesktopUserSettings userSettings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userSettings);
        ArgumentNullException.ThrowIfNull(userSettings.Api);
        ApiEndpointValidator.Validate(userSettings.Api.BaseUrl, userSettings.Api.AllowInsecureRemoteHttp);

        if (userSettings.Api.RequestTimeoutSeconds is < 5 or > 300)
        {
            throw new ArgumentOutOfRangeException(
                nameof(userSettings),
                "API request timeout must be between 5 and 300 seconds.");
        }

        if (!Enum.IsDefined(userSettings.FederalFilingStatus))
        {
            throw new ArgumentOutOfRangeException(
                nameof(userSettings),
                "Federal filing status is not recognized.");
        }

        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await writeLock.WaitAsync(cancellationToken);
        var temporaryPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    userSettings,
                    SerializerOptions,
                    cancellationToken);
            }

            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            writeLock.Release();
        }
    }

    private async Task<FederalFilingStatus> ReadExistingFilingStatusAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            return FederalFilingStatus.Single;
        }

        try
        {
            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);
            var existing = await JsonSerializer.DeserializeAsync<DesktopUserSettings>(
                stream,
                SerializerOptions,
                cancellationToken);
            return existing is not null && Enum.IsDefined(existing.FederalFilingStatus)
                ? existing.FederalFilingStatus
                : FederalFilingStatus.Single;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return FederalFilingStatus.Single;
        }
    }
}
