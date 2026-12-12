using System.Net;
using System.Net.Http.Json;
using FinancialApp.Api.Accounting;
using FinancialApp.Api.Categorization;
using FinancialApp.Api.Imports;
using FinancialApp.Api.Organizations;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Categorization;
using FinancialApp.Core.Imports;
using FinancialApp.Core.Organizations;
using FinancialApp.Core.Reconciliation;
using FinancialApp.Importers;
using FinancialApp.Reports;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static FinancialApp.Api.Tests.EndpointTestSupport;

namespace FinancialApp.Api.Tests;

public sealed class AccountEndpointTests
{
    [Fact]
    public async Task SeedDefaultAccounts_UsesCompanyCurrency()
    {
        await using var factory = CreateFactory(new InMemoryRepositories());
        using var client = factory.CreateClient();
        var created = await client.PostAsJsonAsync("/organizations", new CreateOrganizationRequest("Example", "cad", 1));
        var company = await created.Content.ReadFromJsonAsync<OrganizationResponse>();
        var response = await client.PostAsync($"/organizations/{company!.Id}/accounts/defaults", null);
        var result = await response.Content.ReadFromJsonAsync<SeedAccountsResponse>();

        Assert.NotEmpty(result!.CreatedAccounts);
        Assert.All(result.CreatedAccounts, account => Assert.Equal("CAD", account.Currency));
    }

    [Fact]
    public async Task CreateAccount_RejectsUndefinedNumericType()
    {
        await using var factory = CreateFactory(new InMemoryRepositories());
        using var client = factory.CreateClient();
        var id = await CreateOrganizationAsync(client);
        var response = await client.PostAsJsonAsync($"/organizations/{id}/accounts", new CreateAccountRequest("Example", "99"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SeedDefaultAccounts_ListsOneSetOfAccountsAfterRepeatedRequests()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);

        var firstResponse = await client.PostAsync($"/organizations/{organizationId}/accounts/defaults", null);
        var firstBody = await firstResponse.Content.ReadFromJsonAsync<SeedAccountsResponse>();
        var secondResponse = await client.PostAsync($"/organizations/{organizationId}/accounts/defaults", null);
        var secondBody = await secondResponse.Content.ReadFromJsonAsync<SeedAccountsResponse>();

        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.NotNull(firstBody);
        Assert.Equal(DefaultChartOfAccounts.Templates.Count, firstBody.CreatedCount);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.NotNull(secondBody);
        Assert.Equal(0, secondBody.CreatedCount);

        var response = await client.GetAsync($"/organizations/{organizationId}/accounts");
        var accounts = await response.Content.ReadFromJsonAsync<List<AccountResponse>>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(accounts);
        Assert.Equal(DefaultChartOfAccounts.Templates.Count, accounts.Count);
        Assert.Contains(accounts, account => account.Name == "Checking");
        Assert.Contains(accounts, account => account.Name == "Merchant Fees");
    }

    [Fact]
    public async Task CreateAccount_CreatesAccount()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);

        var response = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/accounts",
            new CreateAccountRequest("Bank Savings", "Asset", "Savings"));
        var account = await response.Content.ReadFromJsonAsync<AccountResponse>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(account);
        Assert.Equal("Bank Savings", account.Name);
        Assert.Equal("Asset", account.AccountType);
    }

    [Fact]
    public async Task CreateAccount_ReturnsNotFoundForMissingOrganization()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            $"/organizations/{Guid.NewGuid()}/accounts",
            new CreateAccountRequest("Bank Savings", "Asset", "Savings"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UpdateAccount_RenamesAccount()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var createResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/accounts",
            new CreateAccountRequest("Old Name", "Expense"));
        var createdAccount = await createResponse.Content.ReadFromJsonAsync<AccountResponse>();

        var updateResponse = await client.PutAsJsonAsync(
            $"/organizations/{organizationId}/accounts/{createdAccount!.Id}",
            new UpdateAccountRequest("New Name", "Office"));
        var updatedAccount = await updateResponse.Content.ReadFromJsonAsync<AccountResponse>();

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        Assert.NotNull(updatedAccount);
        Assert.Equal("New Name", updatedAccount.Name);
        Assert.Equal("Office", updatedAccount.AccountSubtype);
    }

    [Fact]
    public async Task UpdateAccount_RejectsDuplicateName()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/accounts",
            new CreateAccountRequest("Meals", "Expense"));
        var createResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/accounts",
            new CreateAccountRequest("Travel", "Expense"));
        var createdAccount = await createResponse.Content.ReadFromJsonAsync<AccountResponse>();

        var updateResponse = await client.PutAsJsonAsync(
            $"/organizations/{organizationId}/accounts/{createdAccount!.Id}",
            new UpdateAccountRequest("Meals"));

        Assert.Equal(HttpStatusCode.Conflict, updateResponse.StatusCode);
    }

    [Fact]
    public async Task DeactivateAccount_MarksAccountInactive()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var createResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/accounts",
            new CreateAccountRequest("Temporary", "Expense"));
        var createdAccount = await createResponse.Content.ReadFromJsonAsync<AccountResponse>();

        var deactivateResponse = await client.PostAsync(
            $"/organizations/{organizationId}/accounts/{createdAccount!.Id}/deactivate",
            null);
        var deactivatedAccount = await deactivateResponse.Content.ReadFromJsonAsync<AccountResponse>();

        Assert.Equal(HttpStatusCode.OK, deactivateResponse.StatusCode);
        Assert.NotNull(deactivatedAccount);
        Assert.False(deactivatedAccount.IsActive);
    }
}
