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

public sealed class TransactionEndpointTests
{
    [Fact]
    public async Task AdjustmentsMustBalanceAndCanBeReversedOnlyOnce()
    {
        await using var factory = CreateFactory(new InMemoryRepositories());
        using var client = factory.CreateClient();
        var id = await CreateOrganizationAsync(client);
        var response = await client.PostAsync($"/organizations/{id}/accounts/defaults", null);
        var accounts = (await response.Content.ReadFromJsonAsync<SeedAccountsResponse>())!.CreatedAccounts;
        var path = $"/organizations/{id}/journal-entries";
        var debit = new JournalLineDraft { AccountId = accounts[0].Id, Debit = 35 };
        var credit = new JournalLineDraft { AccountId = accounts[1].Id, Credit = 34 };
        var date = new DateOnly(2026, 1, 1);
        var invalid = await client.PostAsJsonAsync($"{path}/adjustments", new Adjustment(date, "Test", [debit, credit]));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var valid = await client.PostAsJsonAsync($"{path}/adjustments",
            new Adjustment(date, "Test", [debit, credit with { Credit = 35 }]));
        var entry = await valid.Content.ReadFromJsonAsync<JournalEntryResponse>();
        var reverse = $"{path}/{entry!.Id}/reverse";
        var reason = new Reversal(date, "Correct posting");
        var result = await client.PostAsJsonAsync(reverse, reason);
        var correction = await result.Content.ReadFromJsonAsync<JournalEntryResponse>();
        Assert.Contains(correction!.Lines, line => line.AccountId == debit.AccountId && line.Credit == 35);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(reverse, reason)).StatusCode);
        var original = await client.GetFromJsonAsync<LedgerLine[]>($"{path}/{entry.Id}");
        Assert.All(original!, line => Assert.Equal(correction.Id, line.ReversedById));
    }

    [Fact]
    public async Task PostExpense_CreatesBalancedJournalEntry()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset", "Checking");
        var supplies = await CreateAccountAsync(client, organizationId, "Office Supplies", "Expense");

        var response = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/expenses",
            new PostExpenseRequest(
                new DateOnly(2026, 6, 17),
                checking.Id,
                supplies.Id,
                42.00m,
                "Office supplies"));
        var entry = await response.Content.ReadFromJsonAsync<JournalEntryResponse>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(entry);
        Assert.Equal(42.00m, entry.TotalDebits);
        Assert.Equal(42.00m, entry.TotalCredits);
        Assert.Contains(entry.Lines, line => line.AccountId == supplies.Id && line.Debit == 42.00m);
        Assert.Contains(entry.Lines, line => line.AccountId == checking.Id && line.Credit == 42.00m);
    }

    [Fact]
    public async Task PostIncome_CreatesBalancedJournalEntry()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset", "Checking");
        var consulting = await CreateAccountAsync(client, organizationId, "Consulting Income", "Income");

        var response = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/income",
            new PostIncomeRequest(
                new DateOnly(2026, 6, 17),
                checking.Id,
                consulting.Id,
                250.00m,
                "Consulting income"));
        var entry = await response.Content.ReadFromJsonAsync<JournalEntryResponse>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(entry);
        Assert.Equal(250.00m, entry.TotalDebits);
        Assert.Equal(250.00m, entry.TotalCredits);
        Assert.Contains(entry.Lines, line => line.AccountId == checking.Id && line.Debit == 250.00m);
        Assert.Contains(entry.Lines, line => line.AccountId == consulting.Id && line.Credit == 250.00m);
    }

    [Fact]
    public async Task PostTransfer_RejectsSameAccount()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset", "Checking");

        var response = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/transfers",
            new PostTransferRequest(
                new DateOnly(2026, 6, 17),
                checking.Id,
                checking.Id,
                25.00m,
                "Invalid transfer"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ListRegister_ReturnsPostedAccountEntries()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset", "Checking");
        var supplies = await CreateAccountAsync(client, organizationId, "Office Supplies", "Expense");
        await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/expenses",
            new PostExpenseRequest(
                new DateOnly(2026, 6, 17),
                checking.Id,
                supplies.Id,
                42.00m,
                "Office supplies"));

        var response = await client.GetAsync($"/organizations/{organizationId}/accounts/{checking.Id}/register");
        var register = await response.Content.ReadFromJsonAsync<List<AccountRegisterEntryResponse>>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(register);
        var entry = Assert.Single(register);
        Assert.Equal(42.00m, entry.Credit);
        Assert.Equal("Office Supplies", entry.OtherAccounts);
    }
}
