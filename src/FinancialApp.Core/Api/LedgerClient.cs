using System.Net.Http.Json;
using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Api;

public sealed record LedgerQuery(Guid OrganizationId, string Report, DateOnly EndDate,
    DateOnly? StartDate = null, Guid? AccountId = null, Guid? EntryId = null)
{
    public string Path(bool csv)
    {
        var name = Report switch
        {
            "General Ledger" => "general-ledger",
            "Trial Balance" => "trial-balance",
            "Balance Sheet" => "balance-sheet",
            _ => throw new ArgumentException("Unknown ledger report.")
        };
        var suffix = csv ? "/csv" : string.Empty;
        var path = $"/organizations/{OrganizationId}/reports/{name}{suffix}?endDate={EndDate:O}";
        if (StartDate.HasValue) path += $"&startDate={StartDate:O}";
        if (AccountId.HasValue) path += $"&accountId={AccountId}";
        if (EntryId.HasValue) path += $"&entryId={EntryId}";
        return path;
    }
}

public sealed partial class TitusBooksApiClient
{
    public Task<LedgerReport> GetLedgerAsync(LedgerQuery query, CancellationToken token = default) =>
        GetRequiredAsync<LedgerReport>(query.Path(false), "The API returned no ledger.", token);

    public Task<List<LedgerLine>> GetJournalAsync(Guid company, Guid entry, CancellationToken token = default) =>
        GetRequiredAsync<List<LedgerLine>>($"/organizations/{company}/journal-entries/{entry}", "Missing entry.", token);

    public async Task<string> ExportLedgerAsync(LedgerQuery query, CancellationToken token = default)
    {
        using var response = await httpClient.GetAsync(query.Path(true), token);
        await EnsureSuccessAsync(response, token);
        return await response.Content.ReadAsStringAsync(token);
    }

    public Task<JournalEntrySummary> AdjustAsync(Guid company, Adjustment request, CancellationToken token = default) =>
        WriteJournalAsync($"/organizations/{company}/journal-entries/adjustments", request, token);

    public Task<JournalEntrySummary> ReverseAsync(Guid company, Guid entry, Reversal request, CancellationToken token = default) =>
        WriteJournalAsync($"/organizations/{company}/journal-entries/{entry}/reverse", request, token);

    private async Task<JournalEntrySummary> WriteJournalAsync<T>(string path, T request, CancellationToken token)
    {
        using var response = await httpClient.PostAsJsonAsync(path, request, token);
        await EnsureSuccessAsync(response, token);
        return await ReadRequiredJsonAsync<JournalEntrySummary>(response, "Missing journal confirmation.", token);
    }
}
