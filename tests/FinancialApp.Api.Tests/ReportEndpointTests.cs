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

public sealed class ReportEndpointTests
{
    [Fact]
    public async Task ProfitAndLoss_ReturnsPostedIncomeExpensesAndNetIncome()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset", "Checking");
        var consulting = await CreateAccountAsync(client, organizationId, "Consulting Income", "Income");
        var supplies = await CreateAccountAsync(client, organizationId, "Office Supplies", "Expense");
        await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/income",
            new PostIncomeRequest(new DateOnly(2026, 6, 10), checking.Id, consulting.Id, 500m, "Client payment"));
        await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/expenses",
            new PostExpenseRequest(new DateOnly(2026, 6, 11), checking.Id, supplies.Id, 75m, "Paper"));

        var response = await client.GetAsync(
            $"/organizations/{organizationId}/reports/profit-and-loss"
            + "?startDate=2026-06-01&endDate=2026-06-30");
        var report = await response.Content.ReadFromJsonAsync<FinancialApp.Api.Reporting.ProfitAndLossReportResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(report);
        Assert.Equal(500m, report.TotalIncome);
        Assert.Equal(75m, report.TotalExpenses);
        Assert.Equal(425m, report.NetIncome);
    }

    [Fact]
    public async Task ExpenseReportCsv_ReturnsCsvContent()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset", "Checking");
        var supplies = await CreateAccountAsync(client, organizationId, "Office Supplies", "Expense");
        await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/expenses",
            new PostExpenseRequest(new DateOnly(2026, 6, 11), checking.Id, supplies.Id, 75m, "Paper"));

        var response = await client.GetAsync(
            $"/organizations/{organizationId}/reports/expenses-by-category/csv"
            + "?startDate=2026-06-01&endDate=2026-06-30");
        var csv = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Expenses by Category,Office Supplies,75.00", csv);
    }

    [Fact]
    public async Task ProfitAndLoss_RejectsInvertedDateRange()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);

        var response = await client.GetAsync(
            $"/organizations/{organizationId}/reports/profit-and-loss"
            + "?startDate=2026-07-01&endDate=2026-06-30");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
