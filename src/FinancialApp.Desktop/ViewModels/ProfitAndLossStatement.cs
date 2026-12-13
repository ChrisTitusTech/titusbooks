using System.Globalization;
using FinancialApp.Core.Api;

namespace FinancialApp.Desktop.ViewModels;

public sealed class ProfitAndLossStatement
{
    public ProfitAndLossStatement(OrganizationSummary company, ProfitAndLossReportSummary current,
        ProfitAndLossReportSummary? previous = null)
    {
        Company = company.Name;
        Current = current;
        Period = $"{current.StartDate:MMM d, yyyy} - {current.EndDate:MMM d, yyyy}";
        Context = $"{company.BaseCurrency}  /  {company.AccountingMethod} basis";
        Comparison = previous is null ? "" : $"Compared with {previous.StartDate:MMM d, yyyy} - {previous.EndDate:MMM d, yyyy}";
        Income = new("Income", current.TotalIncome, previous?.TotalIncome, current.TotalIncome, true);
        Expenses = new("Expenses", current.TotalExpenses, previous?.TotalExpenses, current.TotalIncome, true);
        Net = new(current.NetIncome < 0 ? "Net loss" : "Net income", current.NetIncome, previous?.NetIncome, current.TotalIncome, true);

        Rows = [
            Income, .. Accounts(current.Income, previous?.Income),
            Expenses, .. Accounts(current.Expenses, previous?.Expenses),
            Net
        ];
    }

    public string Company { get; }
    public ProfitAndLossReportSummary Current { get; }
    public string Period { get; }
    public string Context { get; }
    public string Comparison { get; }
    public bool Comparing => Comparison.Length > 0;
    public StatementLine Income { get; }
    public StatementLine Expenses { get; }
    public StatementLine Net { get; }
    public bool IsLoss => Current.NetIncome < 0;
    public IReadOnlyList<StatementLine> Rows { get; }
    public bool Empty => Rows.Count == 3;

    private IEnumerable<StatementLine> Accounts(IReadOnlyList<AccountReportTotalSummary> current,
        IReadOnlyList<AccountReportTotalSummary>? previous)
    {
        var amounts = current.ToDictionary(a => a.AccountId, a => a.Amount);
        var prior = previous?.ToDictionary(a => a.AccountId, a => a.Amount);
        return current.UnionBy(previous ?? [], a => a.AccountId)
            .Select(a => new StatementLine(a.AccountName, amounts.GetValueOrDefault(a.AccountId),
                prior?.GetValueOrDefault(a.AccountId), Current.TotalIncome, false))
            .OrderByDescending(line => line.Amount).ThenBy(line => line.Name);
    }
}

public sealed record StatementLine(string Name, decimal Amount, decimal? Prior, decimal Revenue, bool IsTotal)
{
    public bool Comparing => Prior.HasValue;
    public string Value => Amount.ToString("N2", CultureInfo.InvariantCulture);
    public string LastYear => Prior?.ToString("N2", CultureInfo.InvariantCulture) ?? "";
    public string Change => (Amount - Prior)?.ToString("+#,##0.00;-#,##0.00;0.00", CultureInfo.InvariantCulture) ?? "";
    public string Share => Revenue > 0 ? (Amount / Revenue).ToString("0.0%", CultureInfo.InvariantCulture) : "N/A";
    public double Bar => Revenue > 0 ? (double)Math.Clamp(Amount / Revenue * 100, 0, 100) : 0;
}
