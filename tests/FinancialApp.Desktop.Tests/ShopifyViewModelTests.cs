using System.Net;
using System.Net.Http.Json;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;
using FinancialApp.Desktop.Services;
using FinancialApp.Desktop.ViewModels;

namespace FinancialApp.Desktop.Tests;

public sealed class ShopifyViewModelTests
{
    [Fact]
    public async Task CsvOnlySetupPreviewsThenStagesAndOpensCategorizedInbox()
    {
        var requests = new List<ShopifyRequest>();
        using var client = Client((operation, request) =>
        {
            switch (operation)
            {
                case "summary": return new ShopifySummary(false, false, 0, 0, 0, 0, []);
                case "setup": return new ShopifySummary(false, true, 0, 0, 0, 0, []);
                case "payouts":
                    requests.Add(request!);
                    return Preview(request!.PreviewKey == null ? "confirmed" : null);
                default: return Array.Empty<object>();
            }
        });
        var workspace = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client),
            importFilePicker: new Picker())
        {
            CurrentPage = NavigationPage.Imports,
            SelectedOrganization = new(Guid.NewGuid(), "Example", "USD", 1, "cash"),
            ImportTab = 3
        };
        var model = Assert.IsType<ShopifyViewModel>(workspace.Shopify);
        await model.RefreshCommand.ExecutionTask!;
        Assert.True(model.NeedsSetup);
        Assert.False(model.Ready);
        await model.SetupCommand.ExecuteAsync(null);
        Assert.True(model.Ready);
        Assert.False(model.Configured);
        Assert.Empty(requests);

        await model.SettlementsCommand.ExecuteAsync(null);
        Assert.True(model.CanStage);
        Assert.False(model.Staged);
        Assert.Null(Assert.Single(requests).PreviewKey);
        Assert.Equal("sample CSV", requests[0].Csv);
        await model.StageCommand.ExecuteAsync(null);
        Assert.True(model.Staged);
        Assert.False(model.CanStage);
        Assert.Equal(requests[0] with { PreviewKey = "confirmed" }, requests[1]);
        await model.OpenInboxCommand.ExecuteAsync(null);
        Assert.Equal(1, workspace.ImportTab);
        Assert.Equal("Categorized", workspace.SelectedImportStatusFilter);
        Assert.False(workspace.CanPostSelected);
    }

    [Fact]
    public async Task DateOrTaxChangesInvalidateThePreviewAndResetConfirmationForNewDates()
    {
        var requests = new List<ShopifyRequest>();
        using var client = Client((_, request) =>
        {
            requests.Add(request!);
            return Preview("key");
        });
        var model = Model(client);
        await model.SyncCommand.ExecuteAsync(null);
        Assert.True(model.CanStage);
        model.WebTaxConfirmed = true;
        Assert.False(model.ShowingResults);
        await model.StageCommand.ExecuteAsync(null);
        Assert.Single(requests);
        await model.SyncCommand.ExecuteAsync(null);
        Assert.True(requests[1].WebTaxConfirmed);
        model.Start = model.Start!.Value.AddDays(-1);
        Assert.False(model.CanStage);
        Assert.False(model.WebTaxConfirmed);
        await model.StageCommand.ExecuteAsync(null);
        Assert.Equal(2, requests.Count);
    }

    [Fact]
    public async Task HeldAndDuplicateOnlyPreviewShowsWarningsWithoutAnImportAction()
    {
        using var client = Client((_, _) => Preview(null) with { Count = 0, Duplicates = 1, Warnings = ["Held for review"] });
        var model = Model(client);
        await model.SyncCommand.ExecuteAsync(null);
        Assert.True(model.ShowingResults);
        Assert.False(model.CanStage);
        Assert.False(model.Staged);
        Assert.Equal("Held for review", Assert.Single(model.Warnings));
        Assert.Contains("1 already imported", model.Message);
        model.ResetCommand.Execute(null);
        Assert.Empty(model.Warnings);
        Assert.False(model.ShowingResults);
    }

    private static ShopifyViewModel Model(HttpClient client) =>
        new(Guid.NewGuid(), new TitusBooksApiClient(client), null, () => Task.CompletedTask, () => Task.CompletedTask);

    private static ShopifyPreview Preview(string? key) =>
        new(key, 1, 0, 100, 0, 3, 0, 0, 97, ["Example payout"], []);

    private sealed class Picker : IImportFilePicker
    {
        public Task<ImportFileContent?> PickCsvAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ImportFileContent?>(new("sample.csv", "sample CSV"));
    }

    private static HttpClient Client(Func<string, ShopifyRequest?, object> respond) =>
        new(new Handler(respond)) { BaseAddress = new Uri("http://localhost") };

    private sealed class Handler(Func<string, ShopifyRequest?, object> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = request.Content == null ? null : await request.Content.ReadFromJsonAsync<ShopifyRequest>(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(respond(request.RequestUri!.Segments.Last(), body))
            };
        }
    }
}
