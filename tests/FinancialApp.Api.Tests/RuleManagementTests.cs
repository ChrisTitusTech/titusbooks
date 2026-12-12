using System.Net.Http.Json;
using FinancialApp.Api.Imports;
using FinancialApp.Core.Api;
using static FinancialApp.Api.Tests.EndpointTestSupport;

namespace FinancialApp.Api.Tests;

public sealed class RuleManagementTests
{
    [Fact]
    public async Task PreviewIsReadOnlyAndApplyRequiresTheCurrentActiveRuleAndExactMatches()
    {
        await using var factory = CreateFactory(new InMemoryRepositories());
        using var client = factory.CreateClient();
        var company = await CreateOrganizationAsync(client);
        var other = await CreateOrganizationAsync(client);
        var bank = await CreateAccountAsync(client, company, "Checking", "Asset");
        var expense = await CreateAccountAsync(client, company, "Office", "Expense");
        var api = new TitusBooksApiClient(client);
        var import = await client.PostAsJsonAsync($"/organizations/{company}/imports/csv",
            new CsvImportApiRequest("Generic CSV", "sample.csv",
                "Date,Description,Amount\n2026-01-01,Example Shop,-25\n2026-01-02,Other,-10",
                new CsvColumnMappingRequest("Date", "Description", "Amount"), bank.Id));
        import.EnsureSuccessStatusCode();
        var draft = new CreateCategorizationRuleCommand("Shop", "description", "contains", "shop", expense.Id);
        var row = Assert.Single(await api.PreviewRuleAsync(company, null, draft));
        Assert.Empty(await api.ListRulesAsync(company));
        var rule = await api.CreateCategorizationRuleAsync(company, draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.UpdateRuleAsync(other, rule.Id, draft));
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.UpdateRuleAsync(company, rule.Id,
            draft with { MatchField = "amount", MatchOperator = "amount_between", MatchValue = "10..invalid" }));
        var disabled = await api.UpdateRuleAsync(company, rule.Id, draft with { IsActive = false });
        Assert.False(disabled.IsActive);
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.ApplySavedRuleAsync(rule, [row.Id]));
        var updated = await api.UpdateRuleAsync(company, rule.Id, draft with { Priority = 5, Name = "New name" });
        Assert.Equal(updated, Assert.Single(await api.ListRulesAsync(company)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.ApplySavedRuleAsync(rule, [row.Id]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.ApplySavedRuleAsync(updated, [Guid.NewGuid()]));
        Assert.Equal(2, (await api.ListImportedTransactionsAsync(company, "Pending")).Count);
        Assert.Equal(1, await api.ApplySavedRuleAsync(updated, [row.Id]));
        Assert.Empty(await api.PreviewRuleAsync(company, rule.Id, draft));
        await Assert.ThrowsAsync<InvalidOperationException>(() => api.DeleteRuleAsync(company, rule.Id));
        var unused = await api.CreateCategorizationRuleAsync(company, draft);
        await api.DeleteRuleAsync(company, unused.Id);
        Assert.Equal(updated, Assert.Single(await api.ListRulesAsync(company)));
    }
}
