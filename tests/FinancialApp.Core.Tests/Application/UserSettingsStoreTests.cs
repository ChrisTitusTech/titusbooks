using System.Text.Json;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Application;

namespace FinancialApp.Core.Tests.Application;

public sealed class UserSettingsStoreTests
{
    [Fact]
    public async Task SaveApiSettingsAsync_PersistsOnlyDesktopSafeApiConfiguration()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"titusbooks-tests-{Guid.NewGuid():N}");
        var filePath = Path.Combine(directory, "settings.json");

        try
        {
            var store = new UserSettingsStore(filePath);

            await store.SaveApiSettingsAsync(new ApiSettings
            {
                BaseUrl = "https://books.example.test",
                RequestTimeoutSeconds = 45,
            });

            var json = await File.ReadAllTextAsync(filePath);
            using var document = JsonDocument.Parse(json);

            Assert.Equal(
                "https://books.example.test",
                document.RootElement.GetProperty("Api").GetProperty("BaseUrl").GetString());
            Assert.Equal(
                "Single",
                document.RootElement.GetProperty("FederalFilingStatus").GetString());
            Assert.DoesNotContain("Database", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Password", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ConnectionString", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SaveAsync_PersistsFederalFilingStatusAndSaveApiSettingsPreservesIt()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"titusbooks-tests-{Guid.NewGuid():N}");
        var filePath = Path.Combine(directory, "settings.json");

        try
        {
            var store = new UserSettingsStore(filePath);

            await store.SaveAsync(new DesktopUserSettings
            {
                Api = new ApiSettings { BaseUrl = "https://books.example.test" },
                FederalFilingStatus = FederalFilingStatus.MarriedJoint,
            });

            await store.SaveApiSettingsAsync(new ApiSettings
            {
                BaseUrl = "https://books-updated.example.test",
                RequestTimeoutSeconds = 60,
            });

            var json = await File.ReadAllTextAsync(filePath);
            using var document = JsonDocument.Parse(json);

            Assert.Equal(
                "https://books-updated.example.test",
                document.RootElement.GetProperty("Api").GetProperty("BaseUrl").GetString());
            Assert.Equal(
                "MarriedJoint",
                document.RootElement.GetProperty("FederalFilingStatus").GetString());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
