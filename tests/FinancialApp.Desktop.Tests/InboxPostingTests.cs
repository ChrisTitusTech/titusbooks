using System.Net;
using System.Net.Http.Json;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;
using FinancialApp.Desktop.ViewModels;

namespace FinancialApp.Desktop.Tests;

public sealed class InboxPostingTests
{
    private static readonly ImportedTransactionSummary Ready = new(Guid.NewGuid(), null, "Bank", null, null,
        "other", new(2026, 1, 1), "Example", -20, null, null, null, null, "USD", "categorized",
        Guid.NewGuid(), null, Guid.NewGuid());

    private sealed class InboxApi : HttpMessageHandler
    {
        public List<ImportedTransactionSummary> Rows { get; } =
        [
            Ready, Ready with { Id = Guid.NewGuid(), Status = "pending", CategoryAccountId = null },
            Ready with { Id = Guid.NewGuid(), Status = "posted" },
            Ready with { Id = Guid.NewGuid(), Status = "duplicate", CategoryAccountId = null },
            Ready with { Id = Guid.NewGuid(), Status = "ignored", CategoryAccountId = null }
        ];
        public List<Guid> Submitted { get; } = [];
        public bool Reject { get; set; }
        public bool FailRefresh { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/post"))
            {
                var command = await request.Content!.ReadFromJsonAsync<PostImportedTransactionsCommand>(token);
                Submitted.AddRange(command!.TransactionIds);
                if (Reject) return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "Period locked." }) };
                Rows[0] = Ready with { Status = "posted" };
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new PostImportedTransactionsResult(1, [])) };
            }
            if (!uri.AbsolutePath.EndsWith("/imports/transactions"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<AccountSummary>()) };
            if (FailRefresh && Submitted.Count > 0) return new(HttpStatusCode.ServiceUnavailable);
            var filtered = Rows.Where(r => uri.Query == "" ||
                uri.Query.Equals("?status=" + r.Status, StringComparison.OrdinalIgnoreCase));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(filtered.ToArray()) };
        }
    }

    private static MainWindowViewModel Model(HttpClient client) =>
        new(new AppSettings(), new TitusBooksApiClient(client))
        {
            SelectedOrganization = new(Guid.NewGuid(), "Example", "USD", 1, "cash")
        };

    [Fact]
    public async Task SelectAllSkipsHistoryAndOnlySubmitsCheckedReadyIds()
    {
        var api = new InboxApi();
        using var client = new HttpClient(api) { BaseAddress = new Uri("http://localhost") };
        var model = Model(client);
        model.InboxTab = 3;
        model.MoreFilter = "All";
        await model.LoadImportedTransactionsAsync();
        model.HighlightedImport = model.ImportedTransactions[0];
        Assert.False(model.CanPostSelected);
        model.ImportedTransactions[1].IsSelected = true;
        Assert.Null(model.AllChecked);
        Assert.False(model.CanPostSelected);
        model.ToggleAllImportsCommand.Execute(null);
        Assert.True(model.AllChecked);
        Assert.Equal(2, model.ImportedTransactions.Count(t => t.IsSelected));
        Assert.Equal("Post selected (1)", model.PostLabel);
        Assert.Contains("skip 1", model.SelectionHint);
        model.ToggleAllImportsCommand.Execute(null);
        Assert.False(model.AllChecked);
        Assert.DoesNotContain(model.ImportedTransactions, t => t.IsSelected);
        model.ToggleAllImportsCommand.Execute(null);
        await model.PostSelectedImportsAsync();
        Assert.Equal([Ready.Id], api.Submitted);
        Assert.True(model.InboxSuccess);
        Assert.Contains("Skipped 1", model.InboxNotice);
        Assert.False(model.CanPostSelected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostedRowsLeaveReadyAndARefreshFailureDoesNotReportPostingFailure(bool failRefresh)
    {
        var api = new InboxApi { FailRefresh = failRefresh };
        using var client = new HttpClient(api) { BaseAddress = new Uri("http://localhost") };
        var model = Model(client);
        model.InboxTab = 1;
        await model.LoadImportedTransactionsAsync();
        Assert.Single(model.ImportedTransactions).IsSelected = true;
        await model.PostSelectedImportsAsync();
        Assert.Empty(model.ImportedTransactions);
        Assert.Contains("Posted 1 transaction", model.InboxNotice);
        Assert.Equal(failRefresh, model.InboxError);
        Assert.False(model.CanPostSelected);
        api.FailRefresh = false;
        model.InboxTab = 2;
        await model.LoadImportedTransactionsAsync();
        Assert.Equal(2, model.ImportedTransactions.Count);
        Assert.False(model.CanSelectAll);
        Assert.False(model.InboxError);
    }

    [Fact]
    public async Task RejectedPostKeepsSelectionAndShowsReason()
    {
        var api = new InboxApi { Reject = true };
        using var client = new HttpClient(api) { BaseAddress = new Uri("http://localhost") };
        var model = Model(client);
        model.InboxTab = 1;
        await model.LoadImportedTransactionsAsync();
        model.ToggleAllImportsCommand.Execute(null);
        await model.PostSelectedImportsAsync();
        Assert.True(model.InboxError);
        Assert.Contains("Period locked", model.InboxNotice);
        Assert.True(Assert.Single(model.ImportedTransactions).IsSelected);
        Assert.False(model.PostingImports);
    }
}
