using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Tests;

internal sealed class InMemoryAccountRepository(params Account[] initial) : IAccountRepository
{
    private readonly List<Account> accounts = [.. initial];

    public Task<Account?> FindByNameAsync(Guid organizationId, string name, CancellationToken cancellationToken = default)
    {
        var account = accounts.SingleOrDefault(account =>
            account.OrganizationId == organizationId
            && string.Equals(account.Name, name, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(account);
    }

    public Task AddAsync(Account account, CancellationToken cancellationToken = default)
    {
        accounts.Add(account);
        return Task.CompletedTask;
    }

    public Task<Account?> GetByIdAsync(Guid organizationId, Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = accounts.SingleOrDefault(account =>
            account.OrganizationId == organizationId
            && account.Id == accountId);

        return Task.FromResult(account);
    }

    public Task UpdateAsync(Account account, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task DeactivateAsync(Guid organizationId, Guid accountId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Account>> ListByOrganizationAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<IReadOnlyList<Account>>(
            accounts.Where(account => account.OrganizationId == organizationId).ToList());
    }
}
