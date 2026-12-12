using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Api;

public sealed record BalanceRow(string Section, string Account, decimal Debit, decimal Credit);

public sealed record LedgerReport(
    IReadOnlyList<LedgerLine> Lines, IReadOnlyList<BalanceRow> Balances,
    decimal TotalDebits, decimal TotalCredits);
