namespace FinancialApp.Core.Imports;

public sealed class TransferInbox(IReadOnlyList<ImportedTransaction> rows, IReadOnlySet<Guid> checking,
    IReadOnlySet<Guid> wallets)
{
    public IReadOnlyList<ImportedTransaction> Rows => rows;
    public IReadOnlyList<TransferCandidate> Candidates { get; } = TransferMatcher.Find(rows, checking, wallets);
    public HashSet<Guid> Reversed { get; } = TransferMatcher.Reversed(rows);

    public IEnumerable<ImportedTransaction> Review()
    {
        var byId = rows.ToDictionary(r => r.Id);
        var peers = Candidates.SelectMany(c => new[] { (c.Bank.Id, Other: c.PayPal), (c.PayPal.Id, Other: c.Bank) })
            .ToLookup(x => x.Id, x => x.Other);
        foreach (var row in rows)
        {
            TransferReview? review = null;
            if (row.TransferPeerId is Guid id && byId.TryGetValue(id, out var peer))
            {
                var posted = row.Status == ImportedTransactionStatus.Posted || peer.Status == ImportedTransactionStatus.Posted;
                var action = row.Status == ImportedTransactionStatus.Duplicate ? "Excluded · PayPal" : "Matched · Checking";
                review = new(posted ? "posted" : "matched",
                    $"{action} {peer.PostedDate:yyyy-MM-dd} · {peer.Description}", id);
                if (Reversed.Contains(id) || Reversed.Contains(row.Id))
                {
                    review = new("reversed", "Posted transfer reversed by PayPal. Review the ledger.", id);
                }
            }
            else if (Reversed.Contains(row.Id) || row.SourceType == "Reversal of ACH Deposit")
            {
                review = new("reversed", "ACH reversal · check both movements");
            }
            else if (row.Kind == ImportedTransactionKind.Refund)
            {
                review = new("refund", "Refund · check the original payment");
            }
            else if (peers.Contains(row.Id))
            {
                var options = peers[row.Id].ToList();
                review = options.Count == 1
                    ? new("possible", $"Possible transfer {options[0].PostedDate:yyyy-MM-dd} · {options[0].Description}", options[0].Id)
                    : new("possible", $"{options.Count} possible transfers · verify the pair");
            }
            else if (row.Status == ImportedTransactionStatus.Posted && TransferMatcher.IsFunding(row)
                && row.CategoryAccountId is Guid category && checking.Contains(category)
                && row.SourceAccountId is Guid source && wallets.Contains(source))
            {
                review = new("historical", "Previously posted transfer · no saved pair");
            }

            yield return row with { Transfer = review };
        }
    }
}
