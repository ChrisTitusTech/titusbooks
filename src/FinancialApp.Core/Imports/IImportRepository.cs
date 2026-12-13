namespace FinancialApp.Core.Imports;

public interface IImportRepository
{
    Task<IReadOnlySet<string>> FindExistingFingerprintsAsync(
        Guid organizationId,
        Guid? sourceAccountId,
        IReadOnlyCollection<string> fingerprints,
        CancellationToken cancellationToken = default);

    Task StageBankTransferAsync(Guid organizationId, Guid transactionId, Guid? otherAccountId, Guid? peerId,
        CancellationToken token);

    Task<bool> ChangeTransferAsync(Guid organizationId, Guid firstId, Guid secondId, bool undo,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImportedTransaction>> AddBatchAsync(
        ImportBatch batch,
        IReadOnlyCollection<ImportedTransaction> transactions,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ImportedTransaction>> ListTransactionsAsync(
        Guid organizationId,
        ImportedTransactionStatus? status = null,
        CancellationToken cancellationToken = default);

    Task<int> ApplyRuleAsync(Categorization.CategorizationRule rule, Guid[] ids, CancellationToken token);

    Task<int> CreateAndApplyRuleAsync(Guid organizationId, Guid transactionId, Guid categoryAccountId,
        CancellationToken cancellationToken = default);

    Task<int> CategorizeTransactionsAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> transactionIds,
        Guid categoryAccountId,
        CancellationToken cancellationToken = default);
}
