using FinancialApp.Core.Accounting;
using FinancialApp.Core.Api;

namespace FinancialApp.Reports;

public static class LedgerReports
{
    public static LedgerReport Build(string name, IReadOnlyList<LedgerLine> lines)
    {
        var debits = lines.Sum(line => line.Debit);
        var credits = lines.Sum(line => line.Credit);
        if (name == "general-ledger")
        {
            // A filtered account is only one side of its entries.
            return new(lines, [], debits, credits);
        }

        if (debits != credits)
        {
            throw new AccountingException("The underlying ledger is out of balance.");
        }

        var rows = new List<BalanceRow>();
        decimal earnings = 0;
        foreach (var group in lines.GroupBy(line => (line.AccountId, line.AccountType, line.AccountName))
                     .OrderBy(group => group.Key.AccountType).ThenBy(group => group.Key.AccountName))
        {
            var net = group.Sum(line => line.Debit - line.Credit);
            if (name == "balance-sheet")
            {
                // Income and expenses have not been closed into equity by journal postings.
                if (group.Key.AccountType is "Income" or "Expense")
                {
                    earnings -= net;
                    continue;
                }

                var asset = group.Key.AccountType == "Asset";
                rows.Add(new(group.Key.AccountType, group.Key.AccountName, asset ? net : 0, asset ? 0 : -net));
            }
            else if (name == "trial-balance")
            {
                rows.Add(new(group.Key.AccountType, group.Key.AccountName, Math.Max(net, 0), Math.Max(-net, 0)));
            }
            else
            {
                throw new ArgumentException("Unknown report.");
            }
        }

        if (name == "balance-sheet")
        {
            rows.Add(new("Equity", "Accumulated net income", 0, earnings));
        }

        return new([], rows, rows.Sum(row => row.Debit), rows.Sum(row => row.Credit));
    }
}
