using FinancialApp.Core.Imports;

namespace FinancialApp.Importers;

public sealed record ShopifyFeed(IReadOnlyList<ShopifyPayout> Payouts, IReadOnlyList<string> Warnings);

public interface IShopifyReader
{
    bool Configured(Guid company);
    Task<string[]> OrdersAsync(Guid company, DateOnly start, DateOnly end, CancellationToken token);
    Task<ShopifyFeed> FetchAsync(Guid company, DateOnly start, DateOnly end, bool webTaxConfirmed, CancellationToken token);
}
