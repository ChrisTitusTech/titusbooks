using FinancialApp.Core.Imports;

namespace FinancialApp.Core.Tests.Imports;

public sealed class TransferMatcherTests
{
    private readonly Guid bank = Guid.NewGuid();
    private readonly Guid wallet = Guid.NewGuid();
    private readonly ImportedTransaction deposit;
    private readonly ImportedTransaction debit;

    public TransferMatcherTests()
    {
        deposit = new ImportedTransaction
        {
            Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), SourceAccountId = wallet,
            Source = "PayPal", SourceType = "Bank Deposit to PP Account", SourceStatus = "Pending",
            Kind = ImportedTransactionKind.Transfer, SourceTransactionId = "DEPOSIT123", ReferenceTransactionId = "SALE123",
            Description = "Bank deposit", Amount = 50, PostedDate = new(2026, 4, 10), Fingerprint = "one"
        };
        debit = deposit with
        {
            Id = Guid.NewGuid(), SourceAccountId = bank, Source = "Bank of America", SourceType = null,
            SourceTransactionId = null, ReferenceTransactionId = null, SourceStatus = null,
            Kind = ImportedTransactionKind.Other, Description = "PAYPAL DES:INST XFER ID:123",
            Amount = -50, PostedDate = deposit.PostedDate.AddDays(5), Fingerprint = "two"
        };
    }

    private TransferInbox Inbox(params ImportedTransaction[] rows) =>
        new(rows, new HashSet<Guid> { bank }, new HashSet<Guid> { wallet });

    [Fact]
    public void MatchesBothDirectionsAndOrdersButLeavesThePurchaseAlone()
    {
        var purchase = deposit with { Id = Guid.NewGuid(), Kind = ImportedTransactionKind.Payment, Amount = -50 };
        Assert.True(Assert.Single(Inbox(debit, purchase, deposit).Candidates).Automatic);
        var withdrawal = deposit with { SourceType = "User Initiated Withdrawal", SourceStatus = "Completed", Amount = -50 };
        var credit = debit with { Amount = 50, PostedDate = deposit.PostedDate.AddDays(-5), Description = "PAYPAL DES:TRANSFER" };
        Assert.True(Assert.Single(Inbox(withdrawal, credit).Candidates).Automatic);
        var reference = debit with { Description = "ACH ID:DEPOSIT123" };
        Assert.True(Assert.Single(Inbox(deposit, reference).Candidates).Automatic);
    }

    [Fact]
    public void RejectsOtherCompaniesCurrenciesDatesAccountsAndUnrelatedMovements()
    {
        foreach (var other in new[]
        {
            debit with { OrganizationId = Guid.NewGuid() }, debit with { Currency = "EUR" },
            debit with { PostedDate = debit.PostedDate.AddDays(1) }, debit with { SourceAccountId = wallet },
            debit with { SourceAccountId = null }, debit with { Status = ImportedTransactionStatus.Posted },
            debit with { Status = ImportedTransactionStatus.Ignored }, debit with { CategoryAccountId = Guid.NewGuid() },
            debit with { Amount = -50.01m }, debit with { Amount = 50 }, debit with { Description = "PayPal REVERSAL" }
        })
        {
            Assert.Empty(Inbox(deposit, other).Candidates);
        }
        Assert.Empty(Inbox(debit, deposit with { SourceType = "General Card Deposit" }).Candidates);
        Assert.Empty(Inbox(debit, deposit with { SourceStatus = "Denied" }).Candidates);
        Assert.Empty(Inbox(debit, deposit with { FeeAmount = 2 }).Candidates);
    }

    [Fact]
    public void WeakRepeatedAndUndoneMatchesRequireManualReview()
    {
        var weak = debit with { Description = "Card payment via PayPal" };
        Assert.False(Assert.Single(Inbox(deposit, weak).Candidates).Automatic);
        Assert.False(Assert.Single(Inbox(deposit, debit with { AutoMatchDisabled = true }).Candidates).Automatic);
        var repeated = Inbox(deposit, debit, debit with { Id = Guid.NewGuid() });
        Assert.Equal(2, repeated.Candidates.Count);
        Assert.All(repeated.Candidates, pair => Assert.False(pair.Automatic));
        Assert.All(repeated.Review(), row => Assert.Equal("possible", row.Transfer?.State));
        Assert.All(Inbox(debit, deposit, deposit with { Id = Guid.NewGuid() }).Candidates,
            pair => Assert.False(pair.Automatic));
    }

    [Fact]
    public void ReversalsBlockFundingAndRefundedPurchasesRequireReview()
    {
        var reversal = deposit with
        {
            Id = Guid.NewGuid(), SourceTransactionId = "REVERSAL", ReferenceTransactionId = "DEPOSIT123",
            SourceType = "Reversal of ACH Deposit", Amount = -50, SourceStatus = "Completed"
        };
        Assert.Empty(Inbox(debit, deposit, reversal).Candidates);
        var refund = reversal with { Kind = ImportedTransactionKind.Refund, SourceType = "Payment Refund",
            ReferenceTransactionId = "SALE123", Amount = 20 };
        Assert.False(Assert.Single(Inbox(debit, deposit, refund).Candidates).Automatic);
        var posted = deposit with { TransferPeerId = debit.Id, Status = ImportedTransactionStatus.Posted };
        var excluded = debit with { TransferPeerId = deposit.Id, Status = ImportedTransactionStatus.Duplicate };
        Assert.All(Inbox(excluded, posted, reversal).Review(), t => Assert.Equal("reversed", t.Transfer?.State));
    }
}
