using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Imports;

public sealed class ImportPostingService
{
    private static readonly AccountType[] BalanceSheetAccountTypes =
    [
        AccountType.Asset,
        AccountType.Liability,
        AccountType.Equity
    ];

    private readonly IAccountRepository accountRepository;
    private readonly IImportPostingRepository postingRepository;

    public ImportPostingService(
        IAccountRepository accountRepository,
        IImportPostingRepository postingRepository)
    {
        this.accountRepository = accountRepository;
        this.postingRepository = postingRepository;
    }

    public async Task<ImportPostingResult> PostAsync(
        Guid organizationId,
        Guid? sourceAccountId,
        IReadOnlyCollection<Guid> transactionIds,
        Guid? merchantFeeAccountId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transactionIds);

        var distinctIds = transactionIds.Distinct().ToList();
        if (distinctIds.Count == 0)
        {
            throw new ImportPostingException("Select at least one imported transaction.");
        }

        var transactions = await postingRepository.ListForPostingAsync(
            organizationId,
            distinctIds,
            cancellationToken);
        if (transactions.Count != distinctIds.Count)
        {
            throw new ImportPostingException(
                "Every selected transaction must exist and be categorized.");
        }

        // Resolve each source once and validate every group before the single repository write.
        var sources = new Dictionary<Guid, Account>();
        var entries = new List<JournalEntry>(transactions.Count);
        Account? merchantFeeAccount = null;
        Account? bankFeeAccount = null;
        IReadOnlyList<Account>? shopifyAccounts = null;
        foreach (var transaction in transactions)
        {
            if (sourceAccountId.HasValue && transaction.SourceAccountId is Guid savedId && sourceAccountId != savedId)
            {
                throw new ImportPostingException("The posting account must match the imported account.");
            }

            var id = transaction.SourceAccountId ?? sourceAccountId
                ?? throw new ImportPostingException("Select a posting account for imports without a saved account.");
            if (!sources.TryGetValue(id, out var sourceAccount))
            {
                sourceAccount = await GetRequiredAccountAsync(organizationId, id, cancellationToken);
                EnsureActive(sourceAccount);
                if (!BalanceSheetAccountTypes.Contains(sourceAccount.AccountType))
                {
                    throw new ImportPostingException(
                        "Posting account must be an asset, liability, or equity account.");
                }

                sources.Add(id, sourceAccount);
            }

            if (transaction.Status != ImportedTransactionStatus.Categorized
                || transaction.CategoryAccountId is null)
            {
                throw new ImportPostingException(
                    "Every selected transaction must be categorized before posting.");
            }

            if (transaction.Amount == 0)
            {
                throw new ImportPostingException("Zero-amount transactions cannot be posted.");
            }

            var categoryAccount = await GetRequiredAccountAsync(
                organizationId,
                transaction.CategoryAccountId.Value,
                cancellationToken);
            EnsureActive(categoryAccount);
            EnsureCurrency(transaction, sourceAccount);
            EnsureCurrency(transaction, categoryAccount);
            if (transaction.Source == ShopifyPayout.Source)
            {
                shopifyAccounts ??= await accountRepository.ListByOrganizationAsync(organizationId, cancellationToken);
                entries.Add(ShopifyPayout.Read(transaction).Entry(transaction, shopifyAccounts));
                continue;
            }
            Account? feeAccount = null;
            if (IsAtmWithdrawalWithFee(transaction) && IsCash(categoryAccount))
            {
                bankFeeAccount ??= await ResolveFeeAccountAsync(organizationId, DefaultChartOfAccounts.BankFees, cancellationToken);
                feeAccount = bankFeeAccount;
            }
            else if (IsPayPalSaleWithFee(transaction))
            {
                merchantFeeAccount ??= merchantFeeAccountId is Guid feeId
                    ? await GetRequiredAccountAsync(organizationId, feeId, cancellationToken)
                    : await ResolveFeeAccountAsync(organizationId, DefaultChartOfAccounts.MerchantFees, cancellationToken);
                feeAccount = merchantFeeAccount;
            }
            if (feeAccount != null)
            {
                EnsureActive(feeAccount);
                EnsureCurrency(transaction, feeAccount);
                if (feeAccount.AccountType != AccountType.Expense)
                {
                    throw new ImportPostingException("Fee account must be an expense account.");
                }
            }

            entries.Add(CreateEntry(
                transaction,
                sourceAccount,
                categoryAccount,
                feeAccount));
        }

        var expectedCategoryAccountIds = transactions.ToDictionary(
            transaction => transaction.Id,
            transaction => transaction.CategoryAccountId!.Value);
        await postingRepository.PostAsync(
            organizationId,
            entries,
            expectedCategoryAccountIds,
            cancellationToken);
        return new ImportPostingResult(
            entries.Count,
            entries.Select(entry => entry.Id).ToList());
    }

    private static JournalEntry CreateEntry(
        ImportedTransaction transaction,
        Account sourceAccount,
        Account categoryAccount,
        Account? feeAccount)
    {
        if (sourceAccount.Id == categoryAccount.Id)
        {
            throw new ImportPostingException(
                "Posting account and category account must be different.");
        }

        var amount = Math.Abs(transaction.Amount);
        var memo = string.IsNullOrWhiteSpace(transaction.Description)
            ? null
            : transaction.Description.Trim();
        IReadOnlyList<JournalLineDraft> lines;
        if (transaction.Kind == ImportedTransactionKind.Transfer
            && string.Equals(transaction.SourceStatus, "Pending", StringComparison.OrdinalIgnoreCase)
            && !BalanceSheetAccountTypes.Contains(categoryAccount.AccountType))
        {
            throw new ImportPostingException("Pending bank funding must be reviewed as a transfer between accounts.");
        }

        if (IsAtmWithdrawalWithFee(transaction))
        {
            if (sourceAccount.AccountType != AccountType.Asset || transaction.GrossAmount is not decimal gross
                || gross >= 0 || transaction.NetAmount != transaction.Amount || gross - transaction.FeeAmount != transaction.Amount)
            {
                throw new ImportPostingException("ATM withdrawals require an asset source and a valid cash and fee split.");
            }

            if (categoryAccount.AccountType == AccountType.Equity && HasRole(categoryAccount, "Owner's Draw"))
            {
                // The entire personal withdrawal, including its fee, reduces equity.
                lines = Lines(categoryAccount.Id, sourceAccount.Id, amount, memo);
            }
            else if (IsCash(categoryAccount) && feeAccount != null)
            {
                lines =
                [
                    new JournalLineDraft { AccountId = categoryAccount.Id, Debit = -gross, Memo = memo },
                    new JournalLineDraft { AccountId = feeAccount.Id, Debit = transaction.FeeAmount!.Value, Memo = memo },
                    new JournalLineDraft { AccountId = sourceAccount.Id, Credit = amount, Memo = memo }
                ];
            }
            else
            {
                throw new ImportPostingException("Choose Cash for business ATM withdrawals or Owner's Draw for personal withdrawals.");
            }
        }
        else if (IsPayPalSaleWithFee(transaction))
        {
            if (sourceAccount.AccountType != AccountType.Asset
                || categoryAccount.AccountType != AccountType.Income
                || feeAccount is null)
            {
                throw new ImportPostingException(
                    "PayPal sales require an asset posting account, income category, and merchant fee expense account.");
            }

            var gross = transaction.GrossAmount!.Value;
            var fee = transaction.FeeAmount!.Value;
            var net = transaction.NetAmount!.Value;
            if (net != transaction.Amount || gross != net + fee)
            {
                throw new ImportPostingException(
                    "PayPal gross amount must equal net amount plus fee.");
            }

            lines =
            [
                new JournalLineDraft
                {
                    AccountId = sourceAccount.Id,
                    Debit = net,
                    Memo = memo
                },
                new JournalLineDraft
                {
                    AccountId = feeAccount.Id,
                    Debit = fee,
                    Memo = memo
                },
                new JournalLineDraft
                {
                    AccountId = categoryAccount.Id,
                    Credit = gross,
                    Memo = memo
                }
            ];
        }
        else
        {
            lines = categoryAccount.AccountType switch
            {
                AccountType.Expense => transaction.Amount < 0
                    ? Lines(categoryAccount.Id, sourceAccount.Id, amount, memo)
                    : Lines(sourceAccount.Id, categoryAccount.Id, amount, memo),
                AccountType.Income => transaction.Amount > 0
                    ? Lines(sourceAccount.Id, categoryAccount.Id, amount, memo)
                    : Lines(categoryAccount.Id, sourceAccount.Id, amount, memo),
                AccountType.Asset or AccountType.Liability or AccountType.Equity =>
                    transaction.Amount > 0
                        ? Lines(sourceAccount.Id, categoryAccount.Id, amount, memo)
                        : Lines(categoryAccount.Id, sourceAccount.Id, amount, memo),
                _ => throw new ImportPostingException("Category account type is not supported.")
            };
        }
        var entry = new JournalEntryDraft
        {
            OrganizationId = transaction.OrganizationId,
            EntryDate = transaction.PostedDate,
            Memo = memo,
            SourceImportedTransactionId = transaction.Id,
            Lines = lines
        }.ToJournalEntry();
        entry.EnsureBalanced();
        return entry;
    }

    private static bool IsAtmWithdrawalWithFee(ImportedTransaction transaction) =>
        transaction.Kind == ImportedTransactionKind.Transfer && transaction.FeeAmount > 0
        && string.Equals(transaction.SourceType, "PayPal Debit Card Withdrawal to ATM", StringComparison.OrdinalIgnoreCase);

    private static bool HasRole(Account account, string role) =>
        string.Equals(account.AccountSubtype, role, StringComparison.OrdinalIgnoreCase)
        || string.Equals(account.Name, role, StringComparison.OrdinalIgnoreCase);

    private static bool IsCash(Account account) =>
        account.AccountType == AccountType.Asset && HasRole(account, "Cash");

    private static bool IsPayPalSaleWithFee(ImportedTransaction transaction)
    {
        return transaction.Kind == ImportedTransactionKind.Payment
            && transaction.GrossAmount > 0
            && transaction.FeeAmount > 0
            && transaction.NetAmount > 0;
    }

    private static IReadOnlyList<JournalLineDraft> Lines(
        Guid debitAccountId,
        Guid creditAccountId,
        decimal amount,
        string? memo)
    {
        return
        [
            new JournalLineDraft
            {
                AccountId = debitAccountId,
                Debit = amount,
                Memo = memo
            },
            new JournalLineDraft
            {
                AccountId = creditAccountId,
                Credit = amount,
                Memo = memo
            }
        ];
    }

    private async Task<Account> ResolveFeeAccountAsync(Guid organizationId, string name, CancellationToken cancellationToken)
    {
        var accounts = await accountRepository.ListByOrganizationAsync(organizationId, cancellationToken);
        var matches = accounts.Where(account => account.IsActive && account.AccountType == AccountType.Expense
            && string.Equals(account.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count != 1)
        {
            throw new ImportPostingException(
                $"In Accounts, make sure this company has exactly one active expense account named {name}, then retry.");
        }

        return matches[0];
    }

    private async Task<Account> GetRequiredAccountAsync(
        Guid organizationId,
        Guid accountId,
        CancellationToken cancellationToken)
    {
        return await accountRepository.GetByIdAsync(
            organizationId,
            accountId,
            cancellationToken)
            ?? throw new ImportPostingException(
                "Account was not found for this organization.");
    }

    private static void EnsureCurrency(ImportedTransaction transaction, Account account)
    {
        if (!string.Equals(transaction.Currency, account.Currency, StringComparison.OrdinalIgnoreCase))
        {
            throw new ImportPostingException("Imported currency must match every posting account.");
        }
    }

    private static void EnsureActive(Account account)
    {
        if (!account.IsActive)
        {
            throw new ImportPostingException("Account must be active.");
        }
    }
}
