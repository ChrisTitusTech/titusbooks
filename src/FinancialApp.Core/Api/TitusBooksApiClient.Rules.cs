using System.Net.Http.Json;

namespace FinancialApp.Core.Api;

public sealed record ApplySavedRuleCommand(CategorizationRuleSummary Rule, Guid[] TransactionIds);

public sealed partial class TitusBooksApiClient
{
    private static string RulesPath(Guid company) => $"/organizations/{company}/categorization-rules";

    public async Task<IReadOnlyList<CategorizationRuleSummary>> ListRulesAsync(Guid company) =>
        await httpClient.GetFromJsonAsync<List<CategorizationRuleSummary>>(RulesPath(company)) ?? [];

    public async Task<CategorizationRuleSummary> UpdateRuleAsync(Guid company, Guid id, CreateCategorizationRuleCommand draft)
    {
        using var response = await httpClient.PutAsJsonAsync($"{RulesPath(company)}/{id}", draft);
        await EnsureSuccessAsync(response, default);
        return await ReadRequiredJsonAsync<CategorizationRuleSummary>(response, "Missing saved rule.", default);
    }

    public async Task<IReadOnlyList<ImportedTransactionSummary>> PreviewRuleAsync(Guid company, Guid? id,
        CreateCategorizationRuleCommand draft)
    {
        var path = RulesPath(company) + (id == null ? "" : $"/{id}") + "/preview";
        using var response = await httpClient.PostAsJsonAsync(path, draft);
        await EnsureSuccessAsync(response, default);
        return await ReadRequiredJsonAsync<List<ImportedTransactionSummary>>(response, "Missing preview.", default);
    }

    public async Task<int> ApplySavedRuleAsync(CategorizationRuleSummary rule, Guid[] ids)
    {
        using var response = await httpClient.PostAsJsonAsync($"{RulesPath(rule.OrganizationId)}/{rule.Id}/apply",
            new ApplySavedRuleCommand(rule, ids));
        await EnsureSuccessAsync(response, default);
        return (await ReadRequiredJsonAsync<CategorizeImportedTransactionsResult>(response, "Missing count.", default)).CategorizedCount;
    }

    public async Task DeleteRuleAsync(Guid company, Guid id)
    {
        using var response = await httpClient.DeleteAsync($"{RulesPath(company)}/{id}");
        await EnsureSuccessAsync(response, default);
    }
}
