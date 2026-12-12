using FinancialApp.Core.Accounting;
using FinancialApp.Core.Imports;

namespace FinancialApp.Core.Tests.Imports;

public sealed class ImportPostingServiceTests
{
    private readonly Guid organizationId = Guid.NewGuid();
    private readonly Guid checkingAccountId = Guid.NewGuid();
    private readonly Guid cashAccountId = Guid.NewGuid();
    private readonly Guid expenseAccountId = Guid.NewGuid();
    private readonly Guid incomeAccountId = Guid.NewGuid();
    private readonly Guid merchantFeeAccountId = Guid.NewGuid();

    [Fact]
    public async Task MixedSourcesUseSavedAccountsInOneBalancedBatch()
    {
        var sale = Transaction(97, incomeAccountId) with
        {
            SourceAccountId = cashAccountId, Kind = ImportedTransactionKind.Payment,
            GrossAmount = 100, NetAmount = 97, FeeAmount = 3
        };
        var expense = Transaction(-10, expenseAccountId) with { SourceAccountId = checkingAccountId };
        var repository = new InMemoryPostingRepository([sale, expense]);

        await CreateService(repository).PostAsync(organizationId, null, [sale.Id, expense.Id]);

        Assert.Equal(1, repository.Writes);
        Assert.Equal(2, repository.Entries.Count);
        Assert.All(repository.Entries, entry => Assert.True(entry.IsBalanced));
        Assert.Contains(repository.Entries.Single(e => e.SourceImportedTransactionId == sale.Id).Lines,
            line => line.AccountId == cashAccountId && line.Debit == 97);
        Assert.Contains(repository.Entries.Single(e => e.SourceImportedTransactionId == expense.Id).Lines,
            line => line.AccountId == checkingAccountId && line.Credit == 10);
    }

    [Fact]
    public async Task MixedSourcesRejectMissingInvalidOrOverriddenAccountsBeforeWriting()
    {
        var valid = Transaction(-10, expenseAccountId) with { SourceAccountId = checkingAccountId };
        var other = Transaction(50, incomeAccountId);
        foreach (var id in new Guid?[] { null, expenseAccountId, Guid.NewGuid(), cashAccountId })
        {
            var repository = new InMemoryPostingRepository([valid, other with { SourceAccountId = id }]);
            Guid? requested = id == cashAccountId ? checkingAccountId : null;
            await Assert.ThrowsAsync<ImportPostingException>(() =>
                CreateService(repository).PostAsync(organizationId, requested, [valid.Id, other.Id]));
            Assert.Equal(0, repository.Writes);
        }
    }

    [Fact]
    public async Task PostAsync_RejectsMixedCurrencyBatchBeforeWritingAnyEntries()
    {
        var local = Transaction(-10m, expenseAccountId);
        var foreign = Transaction(50m, incomeAccountId) with { Currency = "EUR" };
        var repository = new InMemoryPostingRepository([local, foreign]);

        await Assert.ThrowsAsync<ImportPostingException>(() =>
            CreateService(repository).PostAsync(organizationId, checkingAccountId, [local.Id, foreign.Id]));
        Assert.Empty(repository.Entries);
    }

    [Fact]
    public async Task PostAsync_PostsExpenseAndIncomeAsBalancedEntries()
    {
        var expense = Transaction(-42m, expenseAccountId);
        var income = Transaction(500m, incomeAccountId);
        var postingRepository = new InMemoryPostingRepository([expense, income]);
        var service = CreateService(postingRepository);

        var result = await service.PostAsync(
            organizationId,
            checkingAccountId,
            [expense.Id, income.Id]);

        Assert.Equal(2, result.PostedCount);
        Assert.Equal(2, postingRepository.Entries.Count);
        Assert.Equal(expenseAccountId, postingRepository.ExpectedCategoryAccountIds[expense.Id]);
        Assert.Equal(incomeAccountId, postingRepository.ExpectedCategoryAccountIds[income.Id]);
        Assert.All(postingRepository.Entries, entry => Assert.True(entry.IsBalanced));
        Assert.Contains(
            postingRepository.Entries.Single(entry =>
                entry.SourceImportedTransactionId == expense.Id).Lines,
            line => line.AccountId == expenseAccountId && line.Debit == 42m);
        Assert.Contains(
            postingRepository.Entries.Single(entry =>
                entry.SourceImportedTransactionId == income.Id).Lines,
            line => line.AccountId == incomeAccountId && line.Credit == 500m);
    }

    [Fact]
    public async Task PostAsync_HandlesExpenseRefund()
    {
        var refund = Transaction(15m, expenseAccountId);
        var postingRepository = new InMemoryPostingRepository([refund]);
        var service = CreateService(postingRepository);

        await service.PostAsync(
            organizationId,
            checkingAccountId,
            [refund.Id]);

        var entry = Assert.Single(postingRepository.Entries);
        Assert.Contains(entry.Lines, line =>
            line.AccountId == checkingAccountId && line.Debit == 15m);
        Assert.Contains(entry.Lines, line =>
            line.AccountId == expenseAccountId && line.Credit == 15m);
    }

    [Fact]
    public async Task PostAsync_RejectsPendingTransaction()
    {
        var pending = Transaction(-42m, expenseAccountId) with
        {
            Status = ImportedTransactionStatus.Pending
        };
        var postingRepository = new InMemoryPostingRepository([pending]);
        var service = CreateService(postingRepository);

        await Assert.ThrowsAsync<ImportPostingException>(() =>
            service.PostAsync(organizationId, checkingAccountId, [pending.Id]));

        Assert.Empty(postingRepository.Entries);
    }

    [Fact]
    public async Task PostAsync_PostsPayPalGrossFeeAndNetSplit()
    {
        var sale = Transaction(96.51m, incomeAccountId) with
        {
            Kind = ImportedTransactionKind.Payment,
            GrossAmount = 100m,
            FeeAmount = 3.49m,
            NetAmount = 96.51m
        };
        var postingRepository = new InMemoryPostingRepository([sale]);
        var service = CreateService(postingRepository);

        await service.PostAsync(
            organizationId,
            checkingAccountId,
            [sale.Id],
            merchantFeeAccountId);

        var entry = Assert.Single(postingRepository.Entries);
        Assert.Contains(entry.Lines, line =>
            line.AccountId == checkingAccountId && line.Debit == 96.51m);
        Assert.Contains(entry.Lines, line =>
            line.AccountId == merchantFeeAccountId && line.Debit == 3.49m);
        Assert.Contains(entry.Lines, line =>
            line.AccountId == incomeAccountId && line.Credit == 100m);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("inactive")]
    [InlineData("wrong type")]
    [InlineData("ambiguous")]
    public async Task AutomaticFeesRequireOneActiveExpenseInThisCompany(string scenario)
    {
        var expense = Transaction(-8, expenseAccountId);
        var sale = Transaction(97, incomeAccountId) with
        {
            Kind = ImportedTransactionKind.Payment, GrossAmount = 100, FeeAmount = 3, NetAmount = 97
        };
        var repository = new InMemoryPostingRepository([expense, sale]);
        var fee = Account(merchantFeeAccountId, "Merchant Fees", AccountType.Expense);
        var accounts = new InMemoryAccountRepository(
            Account(checkingAccountId, "Checking", AccountType.Asset),
            Account(incomeAccountId, "Sales", AccountType.Income),
            Account(expenseAccountId, "Supplies", AccountType.Expense),
            fee with { OrganizationId = Guid.NewGuid(), Id = Guid.NewGuid() });
        if (scenario != "missing")
        {
            await accounts.AddAsync(fee with
            {
                IsActive = scenario != "inactive",
                AccountType = scenario == "wrong type" ? AccountType.Asset : AccountType.Expense
            });
        }
        if (scenario == "ambiguous")
        {
            await accounts.AddAsync(fee with { Id = Guid.NewGuid(), Name = "merchant fees" });
        }

        var service = new ImportPostingService(accounts, repository);
        var error = await Assert.ThrowsAsync<ImportPostingException>(() =>
            service.PostAsync(organizationId, checkingAccountId, [expense.Id, sale.Id]));
        Assert.Contains("Merchant Fees", error.Message);
        Assert.Equal(0, repository.Writes);
        await service.PostAsync(organizationId, checkingAccountId, [expense.Id]);
        Assert.Single(repository.Entries);
    }

    [Fact]
    public async Task AtmFeeIsAnExpenseAndOnlyCashReceivedIsTransferred()
    {
        var withdrawal = Transaction(-43, cashAccountId) with
        {
            Kind = ImportedTransactionKind.Transfer, SourceType = "PayPal Debit Card Withdrawal to ATM",
            GrossAmount = -40, FeeAmount = 3, NetAmount = -43
        };
        var repository = new InMemoryPostingRepository([withdrawal]);
        var service = CreateService(repository);
        await service.PostAsync(organizationId, checkingAccountId, [withdrawal.Id]);
        var entry = Assert.Single(repository.Entries);
        Assert.True(entry.IsBalanced);
        Assert.Contains(entry.Lines, l => l.AccountId == cashAccountId && l.Debit == 40);
        Assert.Contains(entry.Lines, l => l.AccountId == merchantFeeAccountId && l.Debit == 3);
        Assert.Contains(entry.Lines, l => l.AccountId == checkingAccountId && l.Credit == 43);
    }

    [Fact]
    public async Task PendingBankFundingCannotPostAsIncome()
    {
        var funding = Transaction(25, incomeAccountId) with
        {
            Kind = ImportedTransactionKind.Transfer, SourceStatus = "Pending"
        };
        var repository = new InMemoryPostingRepository([funding]);
        await Assert.ThrowsAsync<ImportPostingException>(() =>
            CreateService(repository).PostAsync(organizationId, checkingAccountId, [funding.Id]));
        Assert.Empty(repository.Entries);
    }

    private ImportPostingService CreateService(InMemoryPostingRepository postingRepository)
    {
        var accounts = new InMemoryAccountRepository(
        [
            Account(cashAccountId, "Cash", AccountType.Asset),
            Account(checkingAccountId, "Checking", AccountType.Asset),
            Account(expenseAccountId, "Office Supplies", AccountType.Expense),
            Account(incomeAccountId, "Consulting Income", AccountType.Income),
            Account(merchantFeeAccountId, "Merchant Fees", AccountType.Expense)
        ]);
        return new ImportPostingService(accounts, postingRepository);
    }

    private ImportedTransaction Transaction(decimal amount, Guid categoryAccountId)
    {
        return new ImportedTransaction
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Source = "Generic CSV",
            PostedDate = new DateOnly(2026, 6, 20),
            Description = "Fake transaction",
            Amount = amount,
            Status = ImportedTransactionStatus.Categorized,
            CategoryAccountId = categoryAccountId,
            Fingerprint = Guid.NewGuid().ToString("N")
        };
    }

    private Account Account(Guid id, string name, AccountType accountType)
    {
        return new Account
        {
            Id = id,
            OrganizationId = organizationId,
            Name = name,
            AccountType = accountType
        };
    }

    private sealed class InMemoryPostingRepository(
        IReadOnlyList<ImportedTransaction> transactions) : IImportPostingRepository
    {
        public int Writes { get; private set; }

        public List<JournalEntry> Entries { get; } = [];

        public IReadOnlyDictionary<Guid, Guid> ExpectedCategoryAccountIds { get; private set; }
            = new Dictionary<Guid, Guid>();

        public Task<IReadOnlyList<ImportedTransaction>> ListForPostingAsync(
            Guid organizationId,
            IReadOnlyCollection<Guid> transactionIds,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ImportedTransaction>>(
                transactions
                    .Where(transaction =>
                        transaction.OrganizationId == organizationId
                        && transactionIds.Contains(transaction.Id))
                    .ToList());
        }

        public Task PostAsync(
            Guid organizationId,
            IReadOnlyCollection<JournalEntry> journalEntries,
            IReadOnlyDictionary<Guid, Guid> expectedCategoryAccountIds,
            CancellationToken cancellationToken = default)
        {
            Writes++;
            Entries.AddRange(journalEntries);
            ExpectedCategoryAccountIds = expectedCategoryAccountIds;
            return Task.CompletedTask;
        }
    }
}
