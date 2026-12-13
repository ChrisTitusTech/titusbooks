using System.Net.Http.Json;

namespace FinancialApp.Core.Api;

public sealed record ShopifyRequest(DateOnly Start, DateOnly End, string? Csv = null, string? PreviewKey = null,
    bool WebTaxConfirmed = false);
public sealed record ShopifySummary(bool Configured, bool Ready, decimal Payable, decimal Paid,
    decimal Transfers, int TransferCount, string[] Regions);
public sealed record ShopifyPreview(string? Key, int Count, int Duplicates, decimal Sales, decimal Refunds,
    decimal Fees, decimal Tax, decimal ChannelTax, decimal Net, string[] Details, string[] Warnings);

public sealed partial class TitusBooksApiClient
{
    private async Task<T> ShopifyAsync<T>(Guid company, string operation, ShopifyRequest request)
    {
        using var response = await httpClient.PostAsJsonAsync($"/organizations/{company}/shopify/{operation}", request);
        await EnsureSuccessAsync(response, default);
        return await ReadRequiredJsonAsync<T>(response, "Missing Shopify response.", default);
    }

    public Task<ShopifySummary> ShopifySummaryAsync(Guid company, ShopifyRequest request, bool setup = false) =>
        ShopifyAsync<ShopifySummary>(company, setup ? "setup" : "summary", request);

    public Task<ShopifyPreview> ShopifyPayoutsAsync(Guid company, ShopifyRequest request) =>
        ShopifyAsync<ShopifyPreview>(company, "payouts", request);

    public Task<string[]> ShopifyOrdersAsync(Guid company, ShopifyRequest request) =>
        ShopifyAsync<string[]>(company, "orders", request);

    public Task<string[]> ShopifyStatementAsync(Guid company, ShopifyRequest request) =>
        ShopifyAsync<string[]>(company, "statement", request);
}
