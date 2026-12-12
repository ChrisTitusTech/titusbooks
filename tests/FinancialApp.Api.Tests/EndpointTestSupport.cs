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

namespace FinancialApp.Api.Tests;

internal static class EndpointTestSupport
{
    internal static async Task<Guid> CreateOrganizationAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync(
            "/organizations",
            new CreateOrganizationRequest($"Test Organization {Guid.NewGuid():N}", "USD", 1));
        var organization = await response.Content.ReadFromJsonAsync<OrganizationResponse>();
        return organization!.Id;
    }

    internal static async Task<AccountResponse> CreateAccountAsync(
        HttpClient client,
        Guid organizationId,
        string name,
        string accountType,
        string? accountSubtype = null)
    {
        var response = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/accounts",
            new CreateAccountRequest(name, accountType, accountSubtype));
        var account = await response.Content.ReadFromJsonAsync<AccountResponse>();
        return account!;
    }

    internal static WebApplicationFactory<Program> CreateFactory(InMemoryRepositories repositories)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<IOrganizationRepository>();
                    services.RemoveAll<IAccountRepository>();
                    services.RemoveAll<IJournalEntryRepository>();
                    services.RemoveAll<DefaultChartOfAccountsSeeder>();
                    services.RemoveAll<AccountingService>();
                    services.RemoveAll<IFinancialReportRepository>();
                    services.RemoveAll<FinancialReportService>();
                    services.RemoveAll<IImportRepository>();
                    services.RemoveAll<IImportPostingRepository>();
                    services.RemoveAll<ImportPostingService>();
                    services.RemoveAll<ICategorizationRuleRepository>();
                    services.RemoveAll<CategorizationRuleEngine>();
                    services.RemoveAll<IReconciliationRepository>();
                    services.RemoveAll<ReconciliationService>();
                    services.RemoveAll<GenericCsvParser>();
                    services.RemoveAll<PayPalCsvParser>();
                    services.RemoveAll<CsvImportService>();
                    services.AddSingleton<IOrganizationRepository>(repositories);
                    services.AddSingleton<IAccountRepository>(repositories);
                    services.AddSingleton<IJournalEntryRepository>(repositories);
                    services.AddSingleton<DefaultChartOfAccountsSeeder>();
                    services.AddSingleton<AccountingService>();
                    services.AddSingleton<ILedgerRepository>(repositories);
                    services.AddSingleton<AdjustmentService>();
                    services.AddSingleton<IFinancialReportRepository>(repositories);
                    services.AddSingleton<FinancialReportService>();
                    services.AddSingleton<IImportRepository>(repositories);
                    services.AddSingleton<IImportPostingRepository>(repositories);
                    services.AddSingleton<ImportPostingService>();
                    services.AddSingleton<ICategorizationRuleRepository>(repositories);
                    services.AddSingleton<CategorizationRuleEngine>();
                    services.AddSingleton<IReconciliationRepository>(repositories);
                    services.AddSingleton<ReconciliationService>();
                    services.AddSingleton<GenericCsvParser>();
                    services.AddSingleton<PayPalCsvParser>();
                    services.AddSingleton<CsvImportService>();
                });
            });
    }
}
