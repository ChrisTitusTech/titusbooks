using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Tests.Accounting;

public sealed class DefaultChartOfAccountsSeederTests
{
    [Fact]
    public async Task SeedAsync_CreatesDefaultChartOfAccounts()
    {
        var organizationId = Guid.NewGuid();
        var repository = new InMemoryAccountRepository();
        var seeder = new DefaultChartOfAccountsSeeder(repository);

        var createdAccounts = await seeder.SeedAsync(organizationId);

        Assert.Equal(DefaultChartOfAccounts.Templates.Count, createdAccounts.Count);
        Assert.Contains(createdAccounts, account => account.Name == "Checking" && account.AccountType == AccountType.Asset);
        Assert.Contains(createdAccounts, account => account.Name == "Merchant Fees" && account.AccountType == AccountType.Expense);
        Assert.All(createdAccounts, account => Assert.Equal(organizationId, account.OrganizationId));
    }

    [Fact]
    public async Task SeedAsync_DoesNotCreateDuplicateDefaultAccounts()
    {
        var organizationId = Guid.NewGuid();
        var repository = new InMemoryAccountRepository();
        var seeder = new DefaultChartOfAccountsSeeder(repository);

        var firstRun = await seeder.SeedAsync(organizationId);
        var secondRun = await seeder.SeedAsync(organizationId);
        var allAccounts = await repository.ListByOrganizationAsync(organizationId);

        Assert.Equal(DefaultChartOfAccounts.Templates.Count, firstRun.Count);
        Assert.Empty(secondRun);
        Assert.Equal(DefaultChartOfAccounts.Templates.Count, allAccounts.Count);
    }
}
