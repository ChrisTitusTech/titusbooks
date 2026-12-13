using FinancialApp.Core.Imports;

namespace FinancialApp.Core.Tests;

public sealed class BankTransferTests
{
    private readonly ImportedTransaction bank = new()
    {
        Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), SourceAccountId = Guid.NewGuid(),
        Source = "Bank of America", Amount = -75, PostedDate = new(2026, 1, 3),
        Description = "Example", Fingerprint = "example"
    };

    [Fact]
    public void MatchKeepsOnePayPalMovementRegardlessOfOrderAndDirection()
    {
        var wallet = bank with
        {
            Id = Guid.NewGuid(), SourceAccountId = Guid.NewGuid(), Amount = 75, Source = "PayPal",
            Kind = ImportedTransactionKind.Transfer, SourceType = "Bank Deposit to PP Account", SourceStatus = "Pending"
        };
        var pair = BankTransfer.Plan([bank, wallet], bank.Id, null, wallet.Id);
        Assert.Equal(wallet, pair.Primary);
        Assert.Equal(bank.Id, pair.DuplicateId);
        Assert.Equal(bank.SourceAccountId, pair.OtherAccountId);
        Assert.Equal(pair, BankTransfer.Plan([bank, wallet], wallet.Id, null, bank.Id));
        var withdrawal = wallet with { Amount = -75, SourceType = "User Initiated Withdrawal", SourceStatus = "Completed" };
        Assert.Equal(withdrawal, BankTransfer.Plan([bank with { Amount = 75 }, withdrawal], bank.Id, null, wallet.Id).Primary);
    }

    [Fact]
    public void SingleTransferRejectsSameAccountOrAnExistingOppositeEntry()
    {
        var account = Guid.NewGuid();
        var single = BankTransfer.Plan([bank], bank.Id, account, null);
        Assert.Null(single.DuplicateId);
        Assert.Equal(account, single.OtherAccountId);
        Assert.Throws<ArgumentException>(() => BankTransfer.Plan([bank], bank.Id, bank.SourceAccountId, null));
        var opposite = bank with { Id = Guid.NewGuid(), Amount = 75, SourceAccountId = account };
        Assert.Throws<ArgumentException>(() => BankTransfer.Plan([bank, opposite], bank.Id, account, null));
        var posted = opposite with { Status = ImportedTransactionStatus.Posted, CategoryAccountId = bank.SourceAccountId };
        Assert.Throws<ArgumentException>(() => BankTransfer.Plan([bank, posted], bank.Id, account, null));
    }

    [Fact]
    public void RejectsUnrelatedOrProtectedPairs()
    {
        var other = bank with { Id = Guid.NewGuid(), SourceAccountId = Guid.NewGuid(), Amount = 75 };
        foreach (var invalid in new[]
        {
            other with { Amount = 74 }, other with { SourceAccountId = bank.SourceAccountId },
            other with { Currency = "CAD" }, other with { OrganizationId = Guid.NewGuid() },
            other with { PostedDate = bank.PostedDate.AddDays(6) }, other with { TransferPeerId = Guid.NewGuid() },
            other with { Kind = ImportedTransactionKind.Payment }, other with { Kind = ImportedTransactionKind.Refund },
            other with { FeeAmount = 1 }, other with { Transfer = new("reversed", "Review") },
            other with { Status = ImportedTransactionStatus.Posted }
        })
        {
            Assert.Throws<ArgumentException>(() => BankTransfer.Plan([bank, invalid], bank.Id, null, invalid.Id));
        }
    }
}
