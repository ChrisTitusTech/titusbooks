using FinancialApp.Core.Accounting;
using FinancialApp.Core.Categorization;
using FinancialApp.Core.Imports;
using FinancialApp.Core.Organizations;
using FinancialApp.Core.Reconciliation;
using FinancialApp.Importers;
using FinancialApp.Reports;

namespace FinancialApp.Api.Tests;

internal sealed class InMemoryRepositories :
    IOrganizationRepository,
    IAccountRepository,
    IJournalEntryRepository,
    ILedgerRepository,
    IImportRepository,
    IImportPostingRepository,
    ICategorizationRuleRepository,
    IFinancialReportRepository,
    IReconciliationRepository
{
    private readonly List<Account> accounts = [];
    private readonly List<JournalEntry> journalEntries = [];
    private readonly List<ImportedTransaction> importedTransactions = [];
    private readonly List<CategorizationRule> categorizationRules = [];
    private readonly Dictionary<Guid, Guid> reconciliationIdsByJournalLine = [];

    public List<Organization> Organizations { get; } = [];

    public Task AddAsync(Organization organization, CancellationToken cancellationToken = default)
    {
        Organizations.Add(organization);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Organization>> ListAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<Organization>>(Organizations.ToList());
    }

    public Task<Organization?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var organization = Organizations.SingleOrDefault(organization => organization.Id == id);
        return Task.FromResult(organization);
    }

    public Task<Account?> FindByNameAsync(Guid organizationId, string name, CancellationToken cancellationToken = default)
    {
        var account = accounts.SingleOrDefault(account =>
            account.OrganizationId == organizationId
            && string.Equals(account.Name, name, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(account);
    }

    public Task<Account?> GetByIdAsync(Guid organizationId, Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = accounts.SingleOrDefault(account =>
            account.OrganizationId == organizationId
            && account.Id == accountId);

        return Task.FromResult(account);
    }

    public Task AddAsync(Account account, CancellationToken cancellationToken = default)
    {
        accounts.Add(account);
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Account account, CancellationToken cancellationToken = default)
    {
        var index = accounts.FindIndex(existingAccount =>
            existingAccount.OrganizationId == account.OrganizationId
            && existingAccount.Id == account.Id);

        if (index >= 0)
        {
            accounts[index] = account;
        }

        return Task.CompletedTask;
    }

    public Task DeactivateAsync(Guid organizationId, Guid accountId, CancellationToken cancellationToken = default)
    {
        var index = accounts.FindIndex(account =>
            account.OrganizationId == organizationId
            && account.Id == accountId);

        if (index >= 0)
        {
            accounts[index] = accounts[index] with { IsActive = false };
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Account>> ListByOrganizationAsync(Guid organizationId, CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<Account>>(
            accounts.Where(account => account.OrganizationId == organizationId).ToList());
    }

    public Task<IReadOnlyList<LedgerLine>> ReadAsync(
        Guid organizationId, DateOnly? startDate, DateOnly? endDate, Guid? accountId, Guid? entryId, CancellationToken token)
    {
        var lines = from entry in journalEntries
                    where entry.OrganizationId == organizationId && (entryId == null || entry.Id == entryId)
                        && (startDate == null || entry.EntryDate >= startDate) && (endDate == null || entry.EntryDate <= endDate)
                    from line in entry.Lines
                    where accountId == null || line.AccountId == accountId
                    join account in accounts on line.AccountId equals account.Id
                    select new LedgerLine(entry.Id, entry.EntryDate, entry.Memo, account.Id, account.Name,
                        account.AccountType.ToString(), line.Debit, line.Credit, entry.IsAdjustment,
                        entry.SourceImportedTransactionId, entry.ReversesId,
                        journalEntries.SingleOrDefault(other => other.ReversesId == entry.Id)?.Id);
        return Task.FromResult<IReadOnlyList<LedgerLine>>(lines.ToList());
    }

    public Task AddAsync(JournalEntry journalEntry, CancellationToken cancellationToken = default)
    {
        journalEntries.Add(journalEntry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AccountRegisterEntry>> ListRegisterAsync(
        Guid organizationId,
        Guid accountId,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default)
    {
        var registerEntries = journalEntries
            .Where(entry => entry.OrganizationId == organizationId)
            .Where(entry => startDate is null || entry.EntryDate >= startDate)
            .Where(entry => endDate is null || entry.EntryDate <= endDate)
            .SelectMany(entry => entry.Lines
                .Where(line => line.AccountId == accountId)
                .Select(line => new AccountRegisterEntry(
                    entry.Id,
                    entry.EntryDate,
                    entry.Memo,
                    line.Debit,
                    line.Credit,
                    string.Join(", ", entry.Lines
                        .Where(otherLine => otherLine.AccountId != accountId)
                        .Select(otherLine => accounts.Single(account => account.Id == otherLine.AccountId).Name)))))
            .ToList();

        return Task.FromResult<IReadOnlyList<AccountRegisterEntry>>(registerEntries);
    }

    public Task<IReadOnlyList<ReconciliationTransaction>> ListTransactionsAsync(
        Guid organizationId,
        Guid accountId,
        DateOnly statementEndDate,
        CancellationToken cancellationToken = default)
    {
        var transactions = journalEntries
            .Where(entry =>
                entry.OrganizationId == organizationId
                && !entry.IsVoid
                && entry.EntryDate <= statementEndDate)
            .SelectMany(entry => entry.Lines
                .Where(line => line.AccountId == accountId)
                .Select(line => new ReconciliationTransaction(
                    line.Id,
                    entry.Id,
                    entry.EntryDate,
                    entry.Memo,
                    line.Debit,
                    line.Credit,
                    string.Join(", ", entry.Lines
                        .Where(otherLine => otherLine.Id != line.Id)
                        .Select(otherLine => accounts.Single(
                            account => account.Id == otherLine.AccountId).Name)),
                    reconciliationIdsByJournalLine.TryGetValue(
                        line.Id,
                        out var reconciliationId)
                            ? reconciliationId
                            : null)))
            .OrderBy(transaction => transaction.EntryDate)
            .ToList();

        return Task.FromResult<IReadOnlyList<ReconciliationTransaction>>(transactions);
    }

    public Task CompleteAsync(
        FinancialApp.Core.Reconciliation.Reconciliation reconciliation,
        IReadOnlyCollection<Guid> journalLineIds,
        CancellationToken cancellationToken = default)
    {
        foreach (var journalLineId in journalLineIds)
        {
            if (reconciliationIdsByJournalLine.ContainsKey(journalLineId))
            {
                throw new ReconciliationException(
                    "One or more selected transactions changed before reconciliation completed.");
            }

            reconciliationIdsByJournalLine[journalLineId] = reconciliation.Id;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AccountReportTotal>> ListAccountTotalsAsync(
        Guid organizationId,
        AccountType accountType,
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken cancellationToken = default)
    {
        var totals = journalEntries
            .Where(entry => entry.OrganizationId == organizationId && !entry.IsVoid)
            .Where(entry => entry.EntryDate >= startDate && entry.EntryDate <= endDate)
            .SelectMany(entry => entry.Lines)
            .Join(
                accounts.Where(account =>
                    account.OrganizationId == organizationId
                    && account.AccountType == accountType),
                line => line.AccountId,
                account => account.Id,
                (line, account) => new { Line = line, Account = account })
            .GroupBy(item => item.Account)
            .Select(group => new AccountReportTotal(
                group.Key.Id,
                group.Key.Name,
                accountType == AccountType.Income
                    ? group.Sum(item => item.Line.Credit - item.Line.Debit)
                    : group.Sum(item => item.Line.Debit - item.Line.Credit)))
            .Where(total => total.Amount != 0)
            .OrderBy(total => total.AccountName)
            .ToList();

        return Task.FromResult<IReadOnlyList<AccountReportTotal>>(totals);
    }

    public Task<IReadOnlySet<string>> FindExistingFingerprintsAsync(
        Guid organizationId,
        Guid? sourceAccountId,
        IReadOnlyCollection<string> fingerprints,
        CancellationToken cancellationToken = default)
    {
        IReadOnlySet<string> existing = importedTransactions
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
        importedTransactions.AddRange(transactions);
        return Task.FromResult<IReadOnlyList<ImportedTransaction>>(transactions.ToList());
    }

    public Task<IReadOnlyList<ImportedTransaction>> ListTransactionsAsync(
        Guid organizationId,
        ImportedTransactionStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<ImportedTransaction>>(
            importedTransactions
                .Where(transaction => transaction.OrganizationId == organizationId)
                .Where(transaction => status is null || transaction.Status == status)
                .ToList());
    }

    public Task<bool> UpdateAsync(CategorizationRule original, CategorizationRule updated, CancellationToken token)
    {
        var index = categorizationRules.IndexOf(original);
        if (index >= 0) categorizationRules[index] = updated;
        return Task.FromResult(index >= 0);
    }

    public Task<bool> DeleteAsync(Guid organizationId, Guid ruleId, CancellationToken token) =>
        Task.FromResult(!importedTransactions.Any(t => t.MatchedRuleId == ruleId) &&
            categorizationRules.RemoveAll(r => r.OrganizationId == organizationId && r.Id == ruleId) == 1);

    public Task<int> ApplyRuleAsync(CategorizationRule rule, Guid[] ids, CancellationToken token)
    {
        var engine = new CategorizationRuleEngine();
        var currency = accounts.Single(a => a.Id == rule.TargetAccountId).Currency;
        var matches = importedTransactions.Where(t => engine.MatchesPending(t, rule, currency)).ToList();
        if (!matches.Select(t => t.Id).ToHashSet().SetEquals(ids)) return Task.FromResult(0);
        foreach (var row in matches)
        {
            importedTransactions[importedTransactions.IndexOf(row)] = row with
            {
                Status = ImportedTransactionStatus.Categorized, MatchedRuleId = rule.Id, CategoryAccountId = rule.TargetAccountId
            };
        }
        return Task.FromResult(matches.Count);
    }

    public Task<int> CreateAndApplyRuleAsync(Guid organizationId, Guid transactionId, Guid categoryAccountId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<int> CategorizeTransactionsAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> transactionIds,
        Guid categoryAccountId,
        CancellationToken cancellationToken = default)
    {
        var distinctIds = transactionIds.Distinct().ToHashSet();
        var extra = SimilarTransactions.PendingMatches(importedTransactions, distinctIds);
        distinctIds.UnionWith(extra);
        var matches = importedTransactions
            .Where(transaction =>
                transaction.OrganizationId == organizationId
                && distinctIds.Contains(transaction.Id)
                && transaction.SourceAccountId != categoryAccountId
                && transaction.Status is ImportedTransactionStatus.Pending
                    or ImportedTransactionStatus.Categorized)
            .ToList();
        if (matches.Count != distinctIds.Count)
        {
            return Task.FromResult(0);
        }

        foreach (var match in matches)
        {
            var index = importedTransactions.IndexOf(match);
            importedTransactions[index] = match with
            {
                CategoryAccountId = categoryAccountId,
                MatchedRuleId = null,
                Status = ImportedTransactionStatus.Categorized
            };
        }

        return Task.FromResult(matches.Count);
    }

    public Task<IReadOnlyList<ImportedTransaction>> ListForPostingAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> transactionIds,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<ImportedTransaction>>(
            importedTransactions
                .Where(transaction =>
                    transaction.OrganizationId == organizationId
                    && transactionIds.Contains(transaction.Id))
                .ToList());
    }

    public Task PostAsync(
        Guid organizationId,
        IReadOnlyCollection<JournalEntry> entries,
        IReadOnlyDictionary<Guid, Guid> expectedCategoryAccountIds,
        CancellationToken cancellationToken = default)
    {
        var transactionIds = entries
            .Select(entry => entry.SourceImportedTransactionId)
            .OfType<Guid>()
            .ToHashSet();
        var matches = importedTransactions
            .Where(transaction =>
                transaction.OrganizationId == organizationId
                && transactionIds.Contains(transaction.Id)
                && transaction.Status == ImportedTransactionStatus.Categorized)
            .ToList();
        if (matches.Count != transactionIds.Count)
        {
            throw new ImportPostingException(
                "One or more imported transactions changed before posting completed.");
        }
        if (matches.Any(transaction =>
                transaction.CategoryAccountId is null
                || !expectedCategoryAccountIds.TryGetValue(
                    transaction.Id,
                    out var expectedCategoryAccountId)
                || transaction.CategoryAccountId.Value != expectedCategoryAccountId))
        {
            throw new ImportPostingException(
                "One or more imported transactions changed before posting completed.");
        }

        journalEntries.AddRange(entries);
        foreach (var match in matches)
        {
            var index = importedTransactions.IndexOf(match);
            importedTransactions[index] = match with
            {
                Status = ImportedTransactionStatus.Posted
            };
        }

        return Task.CompletedTask;
    }

    public Task AddAsync(
        CategorizationRule rule,
        CancellationToken cancellationToken = default)
    {
        categorizationRules.Add(rule);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<CategorizationRule>> ListAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<CategorizationRule>>(
            categorizationRules
                .Where(rule => rule.OrganizationId == organizationId)
                .OrderBy(rule => rule.Priority)
                .ToList());
    }

    public Task<IReadOnlyList<CategorizationRule>> ListActiveAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<CategorizationRule>>(
            categorizationRules
                .Where(rule => rule.OrganizationId == organizationId && rule.IsActive)
                .OrderBy(rule => rule.Priority)
                .ToList());
    }
}
