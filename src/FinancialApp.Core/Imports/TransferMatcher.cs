using System.Text.RegularExpressions;

namespace FinancialApp.Core.Imports;

public sealed record TransferReview(string State, string Detail, Guid? PeerId = null);

public sealed record TransferCandidate(ImportedTransaction PayPal, ImportedTransaction Bank, bool Automatic);

public static partial class TransferMatcher
{
    // An ACH descriptor identifies PayPal funding. A card purchase mentioning PayPal alone does not.
    [GeneratedRegex(@"(?:^\s*PAYPAL\s+(?:DES:\s*)?(?:INST\s+XFER|TRANSFER|PURCHASE|BANK\s+DEPOSIT|XFER)\b|\bDES:\s*IAT\s+PAYPAL\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PayPalDescriptor();

    [GeneratedRegex(@"\b(?:REFUND|REVERSAL|REVERSED|RETURN|CHARGEBACK|RETRY)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionDescriptor();

    public static bool NeedsBankReview(ImportedTransaction row) =>
        row.Source.Equals("Bank of America", StringComparison.OrdinalIgnoreCase)
        && (PayPalDescriptor().IsMatch(row.Description) || ExceptionDescriptor().IsMatch(row.Description));

    public static bool IsFunding(ImportedTransaction row) =>
        row.Source.Equals("PayPal", StringComparison.OrdinalIgnoreCase)
        && row.Kind == ImportedTransactionKind.Transfer && row.FeeAmount is null or 0
        && ((row.Amount > 0 && row.SourceType == "Bank Deposit to PP Account"
                && row.SourceStatus is "Pending" or "Completed")
            || (row.Amount < 0 && row.SourceType == "User Initiated Withdrawal"
                && row.SourceStatus == "Completed"));

    private static bool IsBank(ImportedTransaction row) =>
        row.Source.Equals("Bank of America", StringComparison.OrdinalIgnoreCase)
        && row.Kind == ImportedTransactionKind.Other && !ExceptionDescriptor().IsMatch(row.Description);

    private static bool HasEvidence(ImportedTransaction payment, ImportedTransaction bank)
    {
        if (PayPalDescriptor().IsMatch(bank.Description))
        {
            return true;
        }

        return payment.SourceTransactionId is { Length: >= 8 } reference
            && (string.Equals(reference, bank.SourceTransactionId, StringComparison.OrdinalIgnoreCase)
                || bank.Description.Split([' ', ':', '/', ',', ';', '#'], StringSplitOptions.RemoveEmptyEntries)
                    .Contains(reference, StringComparer.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<TransferCandidate> Find(
        IReadOnlyList<ImportedTransaction> rows, IReadOnlySet<Guid> checking, IReadOnlySet<Guid> wallets)
    {
        var reversed = Reversed(rows);
        var refunded = rows.Where(r => r.Kind == ImportedTransactionKind.Refund && r.ReferenceTransactionId != null)
            .Select(r => (r.OrganizationId, r.SourceAccountId, r.ReferenceTransactionId)).ToHashSet();
        var available = rows.Where(r => r.TransferPeerId == null && r.Status == ImportedTransactionStatus.Pending
            && r.CategoryAccountId == null && r.SourceAccountId != null).ToList();
        var bank = available.Where(r => checking.Contains(r.SourceAccountId!.Value) && IsBank(r))
            .ToLookup(r => (r.OrganizationId, r.Currency, r.Amount));
        var candidates = new List<TransferCandidate>();
        foreach (var payment in available.Where(r => wallets.Contains(r.SourceAccountId!.Value) && IsFunding(r)))
        {
            if (reversed.Contains(payment.Id))
            {
                continue;
            }

            foreach (var other in bank[(payment.OrganizationId, payment.Currency, -payment.Amount)])
            {
                if (other.SourceAccountId == payment.SourceAccountId
                    || Math.Abs(other.PostedDate.DayNumber - payment.PostedDate.DayNumber) > 5)
                {
                    continue;
                }

                var confident = !other.AutoMatchDisabled && !payment.AutoMatchDisabled
                    && !refunded.Contains((payment.OrganizationId, payment.SourceAccountId, payment.ReferenceTransactionId))
                    && HasEvidence(payment, other);
                candidates.Add(new(payment, other, confident));
            }
        }

        var counts = candidates.SelectMany(c => new[] { c.PayPal.Id, c.Bank.Id }).CountBy(id => id).ToDictionary();
        return candidates.Select(c => c with
        {
            Automatic = c.Automatic && counts[c.PayPal.Id] == 1 && counts[c.Bank.Id] == 1
        }).ToList();
    }

    public static HashSet<Guid> Reversed(IReadOnlyList<ImportedTransaction> rows)
    {
        var references = rows.Where(r => r.ReferenceTransactionId != null &&
                (r.SourceType == "Reversal of ACH Deposit" || r.Kind == ImportedTransactionKind.Refund))
            .Select(r => (r.OrganizationId, r.SourceAccountId, r.ReferenceTransactionId)).ToHashSet();
        return rows.Where(r => IsFunding(r) && references.Contains((r.OrganizationId, r.SourceAccountId, r.SourceTransactionId)))
            .Select(r => r.Id).ToHashSet();
    }
}
