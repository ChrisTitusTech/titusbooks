using FinancialApp.Core.Accounting;

namespace FinancialApp.Reports.Tests;

public sealed class LedgerReportsTests
{
    private readonly Guid cash = Guid.NewGuid();
    private readonly Guid sales = Guid.NewGuid();
    private readonly Guid expense = Guid.NewGuid();

    private static LedgerLine Line(Guid id, string type, decimal debit, decimal credit) =>
        new(Guid.NewGuid(), new(2026, 1, 1), "Memo, quoted", id, type, type, debit, credit, false, null, null, null);

    [Fact]
    public void TrialBalanceNetsEachAccountBeforeSumming()
    {
        var report = LedgerReports.Build("trial-balance",
        [
            Line(cash, "Asset", 100, 0), Line(sales, "Income", 0, 100),
            Line(cash, "Asset", 0, 80), Line(expense, "Expense", 80, 0)
        ]);
        Assert.Equal(100, report.TotalDebits);
        Assert.Equal(100, report.TotalCredits);
        Assert.Equal(20, report.Balances.Single(row => row.Section == "Asset").Debit);
    }

    [Fact]
    public void BalanceSheetIncludesLossAndDebtWithoutDoubleCounting()
    {
        var report = LedgerReports.Build("balance-sheet",
        [
            Line(cash, "Asset", 100, 0), Line(Guid.NewGuid(), "Liability", 0, 100),
            Line(cash, "Asset", 0, 80), Line(expense, "Expense", 80, 0)
        ]);
        Assert.Equal(20, report.TotalDebits);
        Assert.Equal(20, report.TotalCredits);
        Assert.Equal(-80, report.Balances.Single(row => row.Section == "Equity").Credit);
    }

    [Fact]
    public void OnlyFilteredLedgerAllowsOneSidedTotals()
    {
        LedgerLine[] lines = [Line(cash, "Asset", 5, 0)];
        Assert.Throws<AccountingException>(() => LedgerReports.Build("trial-balance", lines));
        var ledger = LedgerReports.Build("general-ledger", lines);
        var csv = ReportCsvExporter.Export("general-ledger", null, new(2026, 1, 1), ledger);
        Assert.Contains("\"Memo, quoted\"", csv);
        Assert.Contains("Total,5.00,0.00", csv);
    }
}
