using FinancialApp.Core.Categorization;
using FinancialApp.Core.Imports;

namespace FinancialApp.Core.Tests.Categorization;

public sealed class SimilarTransactionsTests
{
    private readonly ImportedTransaction sample = new()
    {
        Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), SourceAccountId = Guid.NewGuid(),
        Source = "Bank of America", Description = "Example Store DES:SUBSCRIPTION ID:123 INDN:Example",
        Amount = -20, PostedDate = new(2026, 1, 4), Fingerprint = "example"
    };

    [Fact]
    public void SavedRuleIgnoresTraceNumbersButRespectsDirectionAccountAndReviewState()
    {
        var value = SimilarTransactions.RuleValue(sample);
        Assert.NotNull(value);
        Assert.Equal(value, SimilarTransactions.PendingRuleValue(sample with
            { Description = "Example Store DES:SUBSCRIPTION ID:456", Amount = -30 }));
        Assert.NotEqual(value, SimilarTransactions.PendingRuleValue(sample with { Amount = 20 }));
        Assert.NotEqual(value, SimilarTransactions.PendingRuleValue(sample with { SourceAccountId = Guid.NewGuid() }));
        Assert.Null(SimilarTransactions.PendingRuleValue(sample with { CategoryAccountId = Guid.NewGuid() }));
        Assert.Null(SimilarTransactions.PendingRuleValue(sample with { Status = ImportedTransactionStatus.Posted }));
        Assert.Null(SimilarTransactions.PendingRuleValue(sample with { Transfer = new("possible", "Verify") }));
    }

    [Fact]
    public void OnlyPendingMerchantMatchesReceiveTheCategory()
    {
        var similar = sample with
        {
            Id = Guid.NewGuid(), Description = " example   STORE DES:Subscription ID:456 INDN:Example", Amount = -45
        };
        ImportedTransaction[] other =
        [
            similar with { Amount = 10 }, similar with { Currency = "CAD" },
            similar with { Description = "Example Store DES:PAYMENT ID:456" },
            similar with { Description = "Example Store Plus DES:SUBSCRIPTION ID:456" },
            similar with { SourceAccountId = Guid.NewGuid() }, similar with { OrganizationId = Guid.NewGuid() },
            similar with { Source = "Other" }, similar with { TransferPeerId = Guid.NewGuid() },
            similar with { Transfer = new("possible", "Verify") }, similar with { AutoMatchDisabled = true },
            similar with { Status = ImportedTransactionStatus.Posted }, similar with { Status = ImportedTransactionStatus.Ignored },
            similar with { Status = ImportedTransactionStatus.Categorized }, similar with { Status = ImportedTransactionStatus.Duplicate },
            similar with { CategoryAccountId = Guid.NewGuid() }, similar with { MatchedRuleId = Guid.NewGuid() }
        ];
        var rows = other.Select(r => r with { Id = Guid.NewGuid() }).Append(sample).Append(similar).ToList();
        Assert.Equal([similar.Id], SimilarTransactions.PendingMatches(rows, new HashSet<Guid> { sample.Id }));
    }

    [Theory]
    [InlineData("PAYPAL DES:INST XFER ID:123")]
    [InlineData("ONLINE TRANSFER TO CHK")]
    [InlineData("Bank reversal")]
    [InlineData("12345")]
    public void GenericOrProtectedDescriptionsNeverSpread(string description)
    {
        var row = sample with { Description = description };
        Assert.Empty(SimilarTransactions.PendingMatches([row, row with { Id = Guid.NewGuid() }],
            new HashSet<Guid> { row.Id }));
    }

    [Fact]
    public void FutureImportsRequireConsistentHistoryAndRespectRulesAndRefunds()
    {
        var batch = Guid.NewGuid();
        var posted = sample with
        {
            Source = "PayPal", Description = "Sample vendor", Kind = ImportedTransactionKind.Payment,
            Status = ImportedTransactionStatus.Posted, CategoryAccountId = Guid.NewGuid()
        };
        var next = posted with
        {
            Id = Guid.NewGuid(), ImportBatchId = batch, Amount = -50, Description = "SAMPLE VENDOR",
            Status = ImportedTransactionStatus.Pending, CategoryAccountId = null
        };
        var other = posted with { Id = Guid.NewGuid(), CategoryAccountId = Guid.NewGuid() };
        var assignments = SimilarTransactions.FromHistory([posted, next,
            next with { Id = Guid.NewGuid(), Kind = ImportedTransactionKind.Refund },
            next with { Id = Guid.NewGuid(), MatchedRuleId = Guid.NewGuid() }], batch);
        Assert.Single(assignments);
        Assert.Equal(posted.CategoryAccountId, assignments[next.Id]);
        Assert.Empty(SimilarTransactions.FromHistory([posted, other, next], batch));
    }
}
