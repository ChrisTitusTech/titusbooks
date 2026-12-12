namespace FinancialApp.Core.Accounting;

public sealed record Adjustment(DateOnly EntryDate, string Memo, IReadOnlyList<JournalLineDraft> Lines);
public sealed record Reversal(DateOnly EntryDate, string Memo);

public sealed class AdjustmentService(
    IAccountRepository accounts, IJournalEntryRepository journal, ILedgerRepository ledger)
{
    public async Task<JournalEntry> PostAsync(Guid organizationId, string currency, Adjustment request, CancellationToken token)
    {
        if (request.Lines is null || request.Lines.Any(line => line is null)
            || request.Lines.Select(line => line.AccountId).Distinct().Count() < 2)
        {
            throw new AccountingException("Choose at least two different accounts.");
        }

        var entry = Create(organizationId, request.EntryDate, request.Memo, request.Lines);
        var available = await accounts.ListByOrganizationAsync(organizationId, token);
        var valid = available.Where(a => a.IsActive && a.Currency == currency).Select(a => a.Id).ToHashSet();
        if (entry.Lines.Any(line => !valid.Contains(line.AccountId)))
        {
            throw new AccountingException("Use active accounts in the company currency.");
        }

        await journal.AddAsync(entry, token);
        return entry;
    }

    public async Task<JournalEntry> ReverseAsync(Guid organizationId, Guid id, Reversal request, CancellationToken token)
    {
        var original = await ledger.ReadAsync(organizationId, null, null, null, id, token);
        if (original.Count == 0 || !original[0].IsAdjustment || original[0].ReversesId.HasValue
            || original[0].ReversedById.HasValue || request.EntryDate < original[0].EntryDate)
        {
            throw new AccountingException("Select an unreversed adjustment and a date on or after its posting.");
        }

        var lines = original.Select(line => new JournalLineDraft
        {
            AccountId = line.AccountId,
            Debit = line.Credit,
            Credit = line.Debit
        }).ToArray();
        var entry = Create(organizationId, request.EntryDate, request.Memo, lines) with { ReversesId = id };
        await journal.AddAsync(entry, token);
        return entry;
    }

    private static JournalEntry Create(Guid organizationId, DateOnly date, string memo, IReadOnlyList<JournalLineDraft> lines)
    {
        if (date == default || string.IsNullOrWhiteSpace(memo))
        {
            throw new AccountingException("Provide a posting date and a reason.");
        }

        var draft = new JournalEntryDraft { OrganizationId = organizationId, EntryDate = date, Memo = memo.Trim(), Lines = lines };
        var entry = draft.ToJournalEntry() with { IsAdjustment = true };
        entry.EnsureBalanced();
        return entry;
    }
}
