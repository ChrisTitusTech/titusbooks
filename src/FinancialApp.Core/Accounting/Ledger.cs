namespace FinancialApp.Core.Accounting;

public sealed record LedgerLine(
    Guid EntryId, DateOnly EntryDate, string? Memo, Guid AccountId, string AccountName,
    string AccountType, decimal Debit, decimal Credit, bool IsAdjustment,
    Guid? SourceImportId, Guid? ReversesId, Guid? ReversedById)
{
    public string Source => ReversesId.HasValue ? "Reversal"
        : IsAdjustment ? "Adjustment" : SourceImportId.HasValue ? "Import" : "Manual";
}

public interface ILedgerRepository
{
    Task<IReadOnlyList<LedgerLine>> ReadAsync(
        Guid organizationId, DateOnly? startDate, DateOnly? endDate,
        Guid? accountId, Guid? entryId, CancellationToken cancellationToken);
}
