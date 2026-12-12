using FinancialApp.Core.Imports;

namespace FinancialApp.Importers.Tests;

internal sealed class InMemoryImportRepository : IImportRepository
{
    public List<ImportBatch> Batches { get; } = [];

    public List<ImportedTransaction> Transactions { get; } = [];

    public Task<IReadOnlySet<string>> FindExistingFingerprintsAsync(
        Guid organizationId,
        IReadOnlyCollection<string> fingerprints,
        CancellationToken cancellationToken = default)
    {
        IReadOnlySet<string> existing = Transactions
            .Where(transaction =>
                transaction.OrganizationId == organizationId
                && fingerprints.Contains(transaction.Fingerprint))
            .Select(transaction => transaction.Fingerprint)
            .ToHashSet(StringComparer.Ordinal);
        return Task.FromResult(existing);
    }

    public Task AddBatchAsync(
        ImportBatch batch,
        IReadOnlyCollection<ImportedTransaction> transactions,
        CancellationToken cancellationToken = default)
    {
        Batches.Add(batch);
        Transactions.AddRange(transactions);
        return Task.CompletedTask;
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

    public Task<bool> CategorizeTransactionsAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> transactionIds,
        Guid categoryAccountId,
        CancellationToken cancellationToken = default)
    {
        throw new NotSupportedException();
    }
}
