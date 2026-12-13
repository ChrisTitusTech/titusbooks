namespace FinancialApp.Core.Imports;

public sealed record BankTransfer(ImportedTransaction Primary, Guid OtherAccountId, Guid? DuplicateId)
{
    public static BankTransfer Plan(IReadOnlyList<ImportedTransaction> rows, Guid transactionId,
        Guid? otherAccountId, Guid? peerId)
    {
        var first = rows.SingleOrDefault(t => t.Id == transactionId);
        if (first == null || (otherAccountId == null) == (peerId == null))
            throw new ArgumentException("Check one transfer and choose the other account, or check both pending sides.");
        if (!Eligible(first))
            throw new ArgumentException("Choose an unmatched bank movement. Review purchases, fees, refunds and reversals separately.");

        if (peerId != null)
        {
            var second = rows.SingleOrDefault(t => t.Id == peerId);
            if (second == null || !Eligible(second) || !Opposite(first, second)
                || first.Status != ImportedTransactionStatus.Pending || second.Status != ImportedTransactionStatus.Pending)
                throw new ArgumentException("Check two pending rows from different accounts with opposite amounts in the same currency within five days.");

            // Keep PayPal funding as the posting side so later reversals can identify it.
            var primary = TransferMatcher.IsFunding(first) ? first : TransferMatcher.IsFunding(second) ? second
                : first.Amount < 0 ? first : second;
            var duplicate = primary.Id == first.Id ? second : first;
            return new(primary, duplicate.SourceAccountId!.Value, duplicate.Id);
        }

        if (otherAccountId == first.SourceAccountId)
            throw new ArgumentException("Choose a different account.");
        foreach (var row in rows.Where(t => t.SourceAccountId == otherAccountId && Opposite(first, t)))
        {
            if (row.CategoryAccountId == first.SourceAccountId &&
                row.Status is ImportedTransactionStatus.Categorized or ImportedTransactionStatus.Posted)
                throw new ArgumentException("The opposite side may already be recorded. Check Ready to post and Posted first.");
            if (row.Status == ImportedTransactionStatus.Pending && Eligible(row))
                throw new ArgumentException("A possible opposite entry exists. Verify the two rows and check both to match them once.");
        }
        if (first.Transfer?.State == "possible")
            throw new ArgumentException("Check both rows of the possible transfer to match them.");
        return new(first, otherAccountId!.Value, null);
    }

    private static bool Eligible(ImportedTransaction row) =>
        row.Source != ShopifyPayout.Source && row.SourceAccountId != null && row.Amount != 0 && row.TransferPeerId == null
        && row.Status is ImportedTransactionStatus.Pending or ImportedTransactionStatus.Categorized
        && row.Transfer?.State is null or "possible" && row.FeeAmount is null or 0
        && row.Kind is ImportedTransactionKind.Other or ImportedTransactionKind.Transfer;

    private static bool Opposite(ImportedTransaction first, ImportedTransaction second) =>
        first.OrganizationId == second.OrganizationId && first.SourceAccountId != second.SourceAccountId
        && first.Currency == second.Currency && first.Amount == -second.Amount
        && Math.Abs(first.PostedDate.DayNumber - second.PostedDate.DayNumber) <= 5;
}
