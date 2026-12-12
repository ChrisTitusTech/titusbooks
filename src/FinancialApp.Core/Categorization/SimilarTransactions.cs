using System.Text.RegularExpressions;
using FinancialApp.Core.Imports;

namespace FinancialApp.Core.Categorization;

public static partial class SimilarTransactions
{
    private sealed record Key(Guid Company, Guid Account, string Source, string Currency,
        int Direction, ImportedTransactionKind Kind, string Description);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\b(?:TRANSFER|XFER|REVERSAL|REVERSED|REFUND|RETURN|CHARGEBACK|WITHDRWL|ATM)\b")]
    private static partial Regex SpecialMovement();

    public static string NormalizeDescription(string value) => Whitespace().Replace(value.Trim(), " ").ToUpperInvariant();

    private static Key? GetKey(ImportedTransaction row)
    {
        if (row.SourceAccountId is not Guid account || row.Amount == 0 || row.TransferPeerId != null
            || row.Transfer != null || row.AutoMatchDisabled || row.MatchedRuleId != null
            || row.Kind is not (ImportedTransactionKind.Payment or ImportedTransactionKind.Other))
        {
            return null;
        }

        var description = NormalizeDescription(row.Description);
        if (description is "PAYMENT" or "PURCHASE" or "DEPOSIT" or "DEBIT" or "CREDIT" or "CHECK" or "WITHDRAWAL"
            || !description.Any(char.IsLetter) || SpecialMovement().IsMatch(description)
            || string.Equals(row.SourceType, description, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var source = row.Source.Trim().ToUpperInvariant();
        if (source == "BANK OF AMERICA")
        {
            if (description.Contains("PAYPAL", StringComparison.Ordinal))
            {
                return null;
            }

            // Retain the ACH merchant and purpose, dropping only the changing trace metadata.
            var purpose = description.IndexOf(" DES:", StringComparison.Ordinal);
            var trace = description.IndexOf(" ID:", StringComparison.Ordinal);
            if (purpose > 0 && trace > purpose + 5)
            {
                description = description[..trace];
            }
        }

        return new(row.OrganizationId, account, source, row.Currency, Math.Sign(row.Amount), row.Kind, description);
    }

    public const string RuleField = "similar_transaction";

    public static string? RuleValue(ImportedTransaction row) => GetKey(row) is { } key
        ? $"{key.Account:D}|{key.Currency}|{key.Direction}|{ImportedTransactionKindNames.ToStorageValue(key.Kind)}|{key.Source.Length}:{key.Source}|{key.Description}"
        : null;

    public static string? PendingRuleValue(ImportedTransaction row) =>
        row.Status == ImportedTransactionStatus.Pending && row.CategoryAccountId == null ? RuleValue(row) : null;

    public static Guid[] PendingMatches(IReadOnlyList<ImportedTransaction> rows, IReadOnlySet<Guid> selected)
    {
        var keys = rows.Where(t => selected.Contains(t.Id)).Select(GetKey).OfType<Key>().ToHashSet();
        return rows.Where(t => !selected.Contains(t.Id) && t.Status == ImportedTransactionStatus.Pending
                && t.CategoryAccountId == null && GetKey(t) is { } key && keys.Contains(key))
            .Select(t => t.Id).ToArray();
    }

    public static Dictionary<Guid, Guid> FromHistory(IReadOnlyList<ImportedTransaction> rows, Guid batchId)
    {
        var history = rows.Where(t => t.ImportBatchId != batchId && t.CategoryAccountId != null
                && t.Status is ImportedTransactionStatus.Categorized or ImportedTransactionStatus.Posted)
            .GroupBy(GetKey)
            .Where(g => g.Key != null && g.Select(t => t.CategoryAccountId).Distinct().Count() == 1)
            .ToDictionary(g => g.Key!, g => g.First().CategoryAccountId!.Value);
        var assignments = new Dictionary<Guid, Guid>();
        foreach (var row in rows.Where(t => t.ImportBatchId == batchId && t.Status == ImportedTransactionStatus.Pending
                     && t.CategoryAccountId == null))
        {
            if (GetKey(row) is { } key && history.TryGetValue(key, out var category) && category != key.Account)
            {
                assignments.Add(row.Id, category);
            }
        }
        return assignments;
    }
}
