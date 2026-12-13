using System.Globalization;
using FinancialApp.Core.Imports;
using Microsoft.VisualBasic.FileIO;

namespace FinancialApp.Importers;

public static class ShopifyCsv
{
    private static IEnumerable<Dictionary<string, string>> Rows(string csv)
    {
        using var parser = new TextFieldParser(new StringReader(csv.TrimStart('\uFEFF')));
        parser.SetDelimiters(",");
        var headers = parser.ReadFields();
        if (headers == null || headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length)
            throw new ImportPostingException("CSV requires unique column headers.");
        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields();
            if (fields?.Length != headers.Length)
                throw new ImportPostingException($"Check the CSV columns near line {parser.LineNumber}.");
            yield return headers.Zip(fields).ToDictionary(x => x.First, x => x.Second, StringComparer.OrdinalIgnoreCase);
        }
    }

    private static decimal Amount(string value) =>
        decimal.TryParse(value.Replace("$", ""), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint |
            NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var result) &&
            Core.Accounting.Money.FitsLedger(result) ? result :
            throw new ImportPostingException("Enter USD amounts to the cent, with negative refunds.");

    private static DateOnly Date(string value) =>
        DateOnly.TryParseExact(value, ["yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy", "MMM d, yyyy"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date :
            throw new ImportPostingException("Use yyyy-MM-dd or US dates in the CSV.");

    public static ShopifyFeed Settlements(string csv)
    {
        var payouts = new List<ShopifyPayout>();
        foreach (var group in Rows(csv).GroupBy(row => row["Payout ID"]))
        {
            var first = group.First();
            if (group.Any(r => r["Date"] != first["Date"] || Amount(r["Net"]) != Amount(first["Net"]) ||
                    r["Currency"] != "USD" || r["Status"].ToUpperInvariant() != "PAID"))
                throw new ImportPostingException("Each payout requires one paid date, one net amount and USD.");
            var items = group.Select(r => new ShopifyComponent(r["Reference"], r["Region"].ToUpperInvariant(),
                Amount(r["Sales"]), Amount(r["Tax"]), Amount(r["Channel Tax"]), Amount(r["Fees"]),
                r.GetValueOrDefault("Order"), Amount(r.GetValueOrDefault("Disputes", "0")),
                Amount(r.GetValueOrDefault("Marketplace", "0")), r.GetValueOrDefault("Movement"))).ToArray();
            var payout = new ShopifyPayout(group.Key, Date(first["Date"]), Amount(first["Net"]), items);
            payout.Validate();
            payouts.Add(payout);
        }
        if (payouts.Count == 0) throw new ImportPostingException("No settlement rows found.");
        return new(payouts, []);
    }

    // Statement rows are evidence only. Never import the Balance side of a payout or bank transfer twice.
    public static string[] MatchStatement(string csv, IReadOnlyList<ImportedTransaction> rows, Guid balance, Guid checking)
    {
        var statement = Rows(csv).Where(r => !r.TryGetValue("Status", out var status) ||
            status.ToUpperInvariant() is "POSTED" or "COMPLETED" or "SETTLED").Select(r =>
        {
            if (r.TryGetValue("Currency", out var currency) && currency != "USD")
                throw new ImportPostingException("Select a USD Balance statement.");
            return (Date: Date(r.GetValueOrDefault("Posted Date") ?? r.GetValueOrDefault("Transaction Date") ?? r["Date"]),
                Amount: Amount(r["Amount"]), Description: r.GetValueOrDefault("Description") ?? r.GetValueOrDefault("Type") ?? "");
        }).ToList();
        if (statement.Count == 0) throw new ImportPostingException("No posted statement rows found.");
        var candidates = rows.Where(r => r.Currency == "USD" &&
            r.Status is ImportedTransactionStatus.Categorized or ImportedTransactionStatus.Posted &&
            ((r.SourceAccountId == checking && r.CategoryAccountId == balance && r.Amount > 0) ||
             (r.SourceAccountId == balance && r.Source == ShopifyPayout.Source))).ToList();
        var matches = statement.Select(s => candidates.Where(t =>
            (t.SourceAccountId == checking ? -t.Amount : t.Amount) == s.Amount &&
            Math.Abs(t.PostedDate.DayNumber - s.Date.DayNumber) <= 5).ToList()).ToArray();
        var counts = matches.SelectMany(m => m).CountBy(t => t.Id).ToDictionary();
        return statement.Select((s, i) =>
        {
            var options = matches[i];
            var label = options.Count == 0 ? "Unmatched" : options.Count > 1 || counts[options[0].Id] != 1
                ? "Ambiguous" : options[0].SourceAccountId == checking
                    ? $"Checking transfer {options[0].PostedDate:yyyy-MM-dd}" : $"Payout {options[0].SourceTransactionId}";
            return $"{s.Date:yyyy-MM-dd}   {s.Amount:N2}   {label}   {s.Description}";
        }).ToArray();
    }
}
