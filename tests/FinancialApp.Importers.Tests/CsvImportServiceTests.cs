using FinancialApp.Core.Categorization;
using FinancialApp.Core.Imports;
using FinancialApp.Importers;

namespace FinancialApp.Importers.Tests;

public sealed class CsvImportServiceTests
{
    [Fact]
    public async Task ImportAsync_SkipsDuplicatesWithinFileAndAcrossRenamedFilesRegardlessOfSourceCase()
    {
        const string csv = """
            Date,Description,Amount
            2026-06-01,Same row,-10.00
            2026-06-01,Same row,-10.00
            2026-06-02,Unique row,20.00
            """;
        var repository = new InMemoryImportRepository();
        var service = new CsvImportService(new GenericCsvParser(), repository);
        var request = new CsvImportRequest(
            Guid.NewGuid(),
            "Generic CSV",
            "fake.csv",
            csv,
            new CsvColumnMapping("Date", "Description", AmountColumn: "Amount"));

        var first = await service.ImportAsync(request);
        var second = await service.ImportAsync(request with { Source = "generic csv", FileName = "second.csv" });

        Assert.Equal(2, first.PendingCount);
        Assert.Equal(1, first.DuplicateCount);
        Assert.Equal(0, first.ErrorCount);
        Assert.Equal(0, second.PendingCount);
        Assert.Equal(3, second.DuplicateCount);
        Assert.NotNull(first.ImportBatchId);
        Assert.Null(second.ImportBatchId);
        Assert.Single(repository.Batches);
        Assert.Equal(2, repository.Transactions.Count);
        Assert.All(repository.Transactions, transaction =>
            Assert.Equal(ImportedTransactionStatus.Pending, transaction.Status));
    }

    [Fact]
    public async Task ImportAsync_DoesNotCreateBatchWhenEveryRowIsInvalid()
    {
        const string csv = """
            Date,Description,Amount
            invalid,Bad date,5.00
            """;
        var repository = new InMemoryImportRepository();
        var service = new CsvImportService(new GenericCsvParser(), repository);
        var request = new CsvImportRequest(
            Guid.NewGuid(),
            "Generic CSV",
            "fake.csv",
            csv,
            new CsvColumnMapping("Date", "Description", AmountColumn: "Amount"));

        var result = await service.ImportAsync(request);

        Assert.Null(result.ImportBatchId);
        Assert.Equal(0, result.PendingCount);
        Assert.Equal(1, result.ErrorCount);
        Assert.Empty(repository.Batches);
        Assert.Empty(repository.Transactions);
    }

    [Fact]
    public async Task ImportAsync_AppliesHighestPriorityCategorizationRule()
    {
        var organizationId = Guid.NewGuid();
        var lowerPriorityAccountId = Guid.NewGuid();
        var higherPriorityAccountId = Guid.NewGuid();
        var repository = new InMemoryImportRepository();
        var ruleRepository = new InMemoryCategorizationRuleRepository(
        [
            new CategorizationRule
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                Name = "Office",
                MatchOperator = CategorizationRuleOperator.Contains,
                MatchValue = "office",
                TargetAccountId = lowerPriorityAccountId,
                Priority = 200
            },
            new CategorizationRule
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                Name = "Acme office",
                MatchOperator = CategorizationRuleOperator.StartsWith,
                MatchValue = "acme",
                TargetAccountId = higherPriorityAccountId,
                Priority = 10
            }
        ]);
        var service = new CsvImportService(
            new GenericCsvParser(),
            repository,
            categorizationRuleRepository: ruleRepository);
        var request = new CsvImportRequest(
            organizationId,
            "Generic CSV",
            "fake.csv",
            "Date,Description,Amount\n2026-06-01,ACME OFFICE STORE,-42.00",
            new CsvColumnMapping("Date", "Description", AmountColumn: "Amount"));

        var result = await service.ImportAsync(request);

        var transaction = Assert.Single(repository.Transactions);
        Assert.Equal(0, result.PendingCount);
        Assert.Equal(1, result.CategorizedCount);
        Assert.Equal(ImportedTransactionStatus.Categorized, transaction.Status);
        Assert.Equal(higherPriorityAccountId, transaction.CategoryAccountId);
        Assert.Equal(ruleRepository.Rules[1].Id, transaction.MatchedRuleId);
    }

    private sealed class InMemoryCategorizationRuleRepository(
        IReadOnlyList<CategorizationRule> rules) : ICategorizationRuleRepository
    {
        public IReadOnlyList<CategorizationRule> Rules { get; } = rules;

        public Task<bool> UpdateAsync(CategorizationRule original, CategorizationRule updated, CancellationToken token)
            => throw new NotSupportedException();

        public Task<bool> DeleteAsync(Guid organizationId, Guid ruleId, CancellationToken token)
            => throw new NotSupportedException();

        public Task AddAsync(
            CategorizationRule rule,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<CategorizationRule>> ListAsync(
            Guid organizationId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CategorizationRule>>(
                Rules.Where(rule => rule.OrganizationId == organizationId).ToList());
        }

        public Task<IReadOnlyList<CategorizationRule>> ListActiveAsync(
            Guid organizationId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CategorizationRule>>(
                Rules.Where(rule => rule.OrganizationId == organizationId && rule.IsActive).ToList());
        }
    }
}
