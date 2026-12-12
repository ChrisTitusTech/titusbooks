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

public sealed class ReconciliationEndpointTests
{
    [Fact]
    public async Task ReconciliationPreview_CalculatesSelectedClearedBalance()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset");
        var income = await CreateAccountAsync(client, organizationId, "Consulting", "Income");
        var postResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/income",
            new PostIncomeRequest(
                new DateOnly(2026, 6, 15),
                checking.Id,
                income.Id,
                100m,
                "Client payment"));
        var entry = await postResponse.Content.ReadFromJsonAsync<JournalEntryResponse>();
        var checkingLineId = entry!.Lines.Single(line => line.AccountId == checking.Id).Id;

        var response = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/accounts/{checking.Id}/reconciliation/preview",
            new
            {
                StatementEndDate = new DateOnly(2026, 6, 30),
                StatementEndBalance = 100m,
                ClearedJournalLineIds = new[] { checkingLineId }
            });
        var preview = await response.Content.ReadFromJsonAsync<
            FinancialApp.Api.Reconciliation.ReconciliationPreviewResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(preview);
        Assert.Equal(100m, preview.ClearedBalance);
        Assert.Equal(0m, preview.Difference);
    }

    [Fact]
    public async Task CompleteReconciliation_RejectsDifferenceThenProtectsCompletedSelection()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset");
        var income = await CreateAccountAsync(client, organizationId, "Consulting", "Income");
        var postResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/transactions/income",
            new PostIncomeRequest(
                new DateOnly(2026, 6, 15),
                checking.Id,
                income.Id,
                100m,
                "Client payment"));
        var entry = await postResponse.Content.ReadFromJsonAsync<JournalEntryResponse>();
        var checkingLineId = entry!.Lines.Single(line => line.AccountId == checking.Id).Id;
        var path =
            $"/organizations/{organizationId}/accounts/{checking.Id}/reconciliation/complete";

        var rejected = await client.PostAsJsonAsync(path, new
        {
            StatementEndDate = new DateOnly(2026, 6, 30),
            StatementEndBalance = 99m,
            ClearedJournalLineIds = new[] { checkingLineId }
        });
        var completed = await client.PostAsJsonAsync(path, new
        {
            StatementEndDate = new DateOnly(2026, 6, 30),
            StatementEndBalance = 100m,
            ClearedJournalLineIds = new[] { checkingLineId }
        });
        var completedPreview = await completed.Content.ReadFromJsonAsync<
            FinancialApp.Api.Reconciliation.ReconciliationPreviewResponse>();
        var previewResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/accounts/{checking.Id}/reconciliation/preview",
            new
            {
                StatementEndDate = new DateOnly(2026, 6, 30),
                StatementEndBalance = 100m,
                ClearedJournalLineIds = Array.Empty<Guid>()
            });
        var preview = await previewResponse.Content.ReadFromJsonAsync<
            FinancialApp.Api.Reconciliation.ReconciliationPreviewResponse>();

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.NotNull(completedPreview);
        Assert.True(completedPreview.Transactions.Single().IsReconciled);
        Assert.NotNull(preview);
        Assert.True(preview.Transactions.Single().IsReconciled);
        Assert.Equal(0m, preview.Difference);
    }
}
