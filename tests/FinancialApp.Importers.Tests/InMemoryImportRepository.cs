using FinancialApp.Core.Imports;

namespace FinancialApp.Importers.Tests;

internal sealed class InMemoryImportRepository : IImportRepository
{
    public List<ImportBatch> Batches { get; } = [];

    public List<ImportedTransaction> Transactions { get; } = [];

    public Task<IReadOnlySet<string>> FindExistingFingerprintsAsync(
        Guid organizationId,
        Guid? sourceAccountId,
        IReadOnlyCollection<string> fingerprints,
        CancellationToken cancellationToken = default)
    {
        IReadOnlySet<string> existing = Transactions
            .Where(transaction =>
                transaction.OrganizationId == organizationId
                && (transaction.SourceAccountId is null || transaction.SourceAccountId == sourceAccountId)
                && fingerprints.Contains(transaction.Fingerprint))
            .Select(transaction => transaction.Fingerprint)
            .ToHashSet(StringComparer.Ordinal);
        return Task.FromResult(existing);
    }

    public Task StageBankTransferAsync(Guid organizationId, Guid transactionId, Guid? otherAccountId, Guid? peerId,
        CancellationToken token) => throw new NotSupportedException();

    public Task<bool> ChangeTransferAsync(Guid organizationId, Guid firstId, Guid secondId, bool undo,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<ImportedTransaction>> AddBatchAsync(
        ImportBatch batch,
        IReadOnlyCollection<ImportedTransaction> transactions,
        CancellationToken cancellationToken = default)
    {
        Batches.Add(batch);
        Transactions.AddRange(transactions);
        return Task.FromResult<IReadOnlyList<ImportedTransaction>>(transactions.ToList());
    }

    public Task<IReadOnlyList<ImportedTransaction>> ListTransactionsAsync(
        Guid organizationId,
        ImportedTransactionStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<ImportedTransaction>>(
            Transactions
                .Where(transaction => transaction.OrganizationId == organizationId)
                .Where(transaction => status is null || transaction.Status == status)
                .ToList());
    }

    public Task<int> ApplyRuleAsync(FinancialApp.Core.Categorization.CategorizationRule rule, Guid[] ids, CancellationToken token)
        => throw new NotSupportedException();

    public Task<int> CreateAndApplyRuleAsync(Guid organizationId, Guid transactionId, Guid categoryAccountId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<int> CategorizeTransactionsAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> transactionIds,
        Guid categoryAccountId,
        CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException();
    }
}
