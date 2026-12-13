using System.Net;
using System.Net.Http.Json;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;
using FinancialApp.Desktop.Services;
using FinancialApp.Desktop.ViewModels;

namespace FinancialApp.Desktop.Tests;

public sealed class ProfitAndLossTests
{
    private static readonly OrganizationSummary Company = new(Guid.NewGuid(), "Sample Studio", "USD", 1, "cash");
    private static readonly DateOnly Day = new(2024, 2, 29);

    [Fact]
    public void ComparisonKeepsPriorOnlyAccountsAndMatchesById()
    {
        var sales = new AccountReportTotalSummary(Guid.NewGuid(), "Sales", 200);
        var fees = new AccountReportTotalSummary(Guid.NewGuid(), "Fees", 250);
        var current = new ProfitAndLossReportSummary(Day, Day, [sales], [fees], 200, 250, -50);
        var previous = new ProfitAndLossReportSummary(Day.AddYears(-1), Day.AddYears(-1),
            [sales with { AccountName = "Old sales", Amount = 125 }], [new(Guid.NewGuid(), "Rent", 75)], 125, 75, 50);

        var statement = new ProfitAndLossStatement(Company, current, previous);

        Assert.True(statement.IsLoss);
        Assert.Equal("-25.0%", statement.Net.Share);
        Assert.Equal("-100.00", statement.Net.Change);
        var accounts = statement.Rows.Where(row => !row.IsTotal).ToArray();
        Assert.Equal(3, accounts.Length);
        Assert.Equal("+75.00", accounts.Single(a => a.Name == "Sales").Change);
        Assert.Equal("+250.00", accounts.Single(a => a.Name == "Fees").Change);
        Assert.Equal("-75.00", accounts.Single(a => a.Name == "Rent").Change);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void MarginIsUnavailableWithoutPositiveIncome(decimal revenue)
    {
        var statement = new ProfitAndLossStatement(Company, new(Day, Day, [], [], revenue, 0, revenue));
        Assert.Equal("N/A", statement.Net.Share);
        Assert.Empty(statement.Net.Change);
        Assert.False(statement.Comparing);
    }

    [Fact]
    public async Task PdfUsesLoadedComparisonAndBecomesUnavailableWhenFiltersChange()
    {
        var handler = new ReportsHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        var saver = new PdfSaver();
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client), saver)
        {
            CurrentPage = NavigationPage.Reports,
            SelectedOrganization = Company,
            ReportStartDate = "2024-02-29",
            ReportEndDate = "2024-02-29",
            CompareLastYear = true
        };

        Assert.False(model.ExportPdfCommand.CanExecute(null));
        await model.LoadReportAsync();
        Assert.True(model.ExportPdfCommand.CanExecute(null));
        await model.ExportPdfAsync();

        Assert.Equal(["?startDate=2024-02-29&endDate=2024-02-29", "?startDate=2023-02-28&endDate=2023-02-28"], handler.Queries);
        Assert.Equal("profit-and-loss-2024-02-29-to-2024-02-29.pdf", saver.Name);
        Assert.True(saver.Bytes.AsSpan().StartsWith("%PDF-"u8));
        Assert.True(saver.Bytes.AsSpan().EndsWith("%%EOF\n"u8));
        Assert.Equal("PDF exported.", model.WorkspaceMessage);
        model.CompareLastYear = false;
        Assert.Null(model.Statement);
        Assert.False(model.ExportPdfCommand.CanExecute(null));
    }

    private sealed class ReportsHandler : HttpMessageHandler
    {
        public List<string> Queries { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/accounts", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Array.Empty<AccountSummary>()) });
            }

            Queries.Add(request.RequestUri!.Query);
            var day = Queries.Count == 1 ? Day : Day.AddYears(-1);
            var report = new ProfitAndLossReportSummary(day, day, [], [], 0, 0, 0);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(report) });
        }
    }

    private sealed class PdfSaver : IReportFileSaver
    {
        public byte[] Bytes { get; private set; } = [];
        public string? Name { get; private set; }

        public Task<bool> SavePdfAsync(string suggestedFileName, byte[] content, CancellationToken cancellationToken = default)
        {
            Name = suggestedFileName;
            Bytes = content;
            return Task.FromResult(true);
        }

        public Task<bool> SaveAsync(string suggestedFileName, string content, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
