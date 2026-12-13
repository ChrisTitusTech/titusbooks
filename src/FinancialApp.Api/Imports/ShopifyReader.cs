using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FinancialApp.Core.Imports;
using FinancialApp.Importers;

namespace FinancialApp.Api.Imports;

// One client per request. Credentials and the destination host come only from server configuration.
public sealed class ShopifyReader(HttpClient http, IConfiguration configuration) : IShopifyReader
{
    private string? domain;
    private string? accessToken;

    public bool Configured(Guid company)
    {
        var config = configuration.GetSection($"Shopify:{company}");
        domain = config["Domain"]?.Trim().ToLowerInvariant();
        return Regex.IsMatch(domain ?? "", @"\A[a-z0-9][a-z0-9-]{0,62}\.myshopify\.com\z") &&
            (!string.IsNullOrWhiteSpace(config["AccessToken"]) ||
            (!string.IsNullOrWhiteSpace(config["ClientId"]) && !string.IsNullOrWhiteSpace(config["ClientSecret"])));
    }

    private async Task Connect(Guid company, CancellationToken token)
    {
        if (!Configured(company))
            throw new ImportPostingException("Configure this company's Shopify app on the API host or use settlement CSV.");
        var config = configuration.GetSection($"Shopify:{company}");
        accessToken = config["AccessToken"];
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = config["ClientId"]!, ["client_secret"] = config["ClientSecret"]!,
                ["grant_type"] = "client_credentials"
            });
            using var auth = await http.PostAsync($"https://{domain}/admin/oauth/access_token", content, token);
            if (!auth.IsSuccessStatusCode)
                throw new ImportPostingException("Shopify sign-in failed. Check the installed app and credentials on the API host.");
            accessToken = (await auth.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("access_token").GetString();
        }

        if (string.IsNullOrWhiteSpace(accessToken))
            throw new ImportPostingException("No Shopify access token returned.");
    }

    public async Task<ShopifyFeed> FetchAsync(Guid company, DateOnly start, DateOnly end, bool webTaxConfirmed, CancellationToken token)
    {
        await Connect(company, token);
        var payouts = new List<ShopifyPayout>();
        var warnings = new List<string>();
        var filter = FormattableString.Invariant($"issued_at:>='{start:yyyy-MM-dd}T00:00:00Z' issued_at:<'{end.AddDays(1):yyyy-MM-dd}T00:00:00Z'");
        var list = await Pages("payouts", "legacyResourceId status issuedAt net { amount currencyCode }", filter, token);
        foreach (var node in list)
        {
            var id = node.GetProperty("legacyResourceId").ToString();
            var date = DateOnly.FromDateTime(node.GetProperty("issuedAt").GetDateTimeOffset().UtcDateTime);
            if (date < start || date > end) continue;
            if (node.GetProperty("status").GetString() != "PAID")
            {
                warnings.Add($"Payout {id} is not paid. Skipped.");
                continue;
            }
            try
            {
                var payout = await ReadPayout(id, date, Usd(node.GetProperty("net")), webTaxConfirmed, token);
                payout.Validate();
                payouts.Add(payout);
            }
            catch (ImportPostingException ex)
            {
                warnings.Add($"Payout {id} held for review. {ex.Message}");
            }
        }
        return new(payouts, warnings);
    }

    private async Task<ShopifyPayout> ReadPayout(string id, DateOnly date, decimal net, bool webTaxConfirmed, CancellationToken token)
    {
        var transactions = await Pages("balanceTransactions", """
            id type test amount { amount currencyCode } fee { amount currencyCode } net { amount currencyCode }
            associatedPayout { id } associatedOrder { id name }
            """, $"payments_transfer_id:{id}", token);
        if (transactions.Count == 0 || transactions.Any(t => t.GetProperty("test").GetBoolean() ||
            t.GetProperty("associatedPayout").GetProperty("id").GetString()?.Split('/').Last() != id ||
            t.GetProperty("associatedOrder").ValueKind != JsonValueKind.Object))
            throw new ImportPostingException("Check adjustments, disputes or missing orders against the payout report.");

        var orders = new Dictionary<string, JsonElement>();
        var orderIds = transactions.Select(t => t.GetProperty("associatedOrder").GetProperty("id").GetString()!).Distinct();
        foreach (var ids in orderIds.Chunk(30))
        {
            var data = await Query("""
                query Orders($ids: [ID!]!) {
                  nodes(ids: $ids) {
                    ... on Order {
                      id sourceName originalTotalPriceSet { shopMoney { amount currencyCode } }
                      totalTaxSet { shopMoney { amount currencyCode } }
                      taxLines { channelLiable priceSet { shopMoney { amount currencyCode } } }
                      shippingAddress { countryCodeV2 provinceCode }
                      billingAddress { countryCodeV2 provinceCode }
                    }
                  }
                }
                """, new { ids }, token);
            foreach (var item in data.GetProperty("nodes").EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var key))
                    orders[key.GetString()!] = item;
        }
        var items = new List<ShopifyComponent>();
        foreach (var t in transactions)
        {
            var associated = t.GetProperty("associatedOrder");
            if (!orders.TryGetValue(associated.GetProperty("id").GetString()!, out var order))
                throw new ImportPostingException("Order unavailable. Check historical order access.");
            var amount = Usd(t.GetProperty("amount"));
            var fee = Usd(t.GetProperty("fee"));
            var type = t.GetProperty("type").GetString();
            if (Usd(t.GetProperty("net")) != amount - fee)
                throw new ImportPostingException("Unexpected payment fee.");
            var reference = t.GetProperty("id").GetString()!;
            var region = Region(order);
            var name = associated.GetProperty("name").GetString();
            switch (type)
            {
                case "CHARGEBACK_HOLD" when amount < 0:
                case "DISPUTE_WITHDRAWAL" when amount < 0:
                case "CHARGEBACK_HOLD_RELEASE" when amount > 0:
                case "DISPUTE_REVERSAL" when amount > 0:
                    items.Add(new(reference, region, 0, 0, 0, fee, name, Disputes: amount, Movement: type));
                    continue;
                case "CHARGEBACK_FEE" when amount < 0:
                case "CHARGEBACK_FEE_REFUND" when amount > 0:
                    items.Add(new(reference, region, 0, 0, 0, fee - amount, name, Movement: type));
                    continue;
                case "SHOP_CASH_CREDIT" when amount > 0:
                    items.Add(new(reference, region, amount, 0, 0, fee, name, Movement: type));
                    continue;
                case "CHARGE" when amount > 0:
                case "REFUND" when amount < 0:
                case "TAX_ADJUSTMENT_DEBIT" when amount < 0:
                    break;
                default:
                    throw new ImportPostingException("Unsupported Shopify movement or sign. Check the settlement report.");
            }
            var sign = type == "REFUND" ? -1 : 1;
            var tax = 0m;
            var channel = 0m;
            foreach (var line in order.GetProperty("taxLines").EnumerateArray())
            {
                var value = ShopMoney(line, "priceSet");
                if (value == 0) continue;
                switch (line.GetProperty("channelLiable").ValueKind)
                {
                    case JsonValueKind.True: channel += value; break;
                    case JsonValueKind.Null when webTaxConfirmed && order.GetProperty("sourceName").GetString() is "web" or "88312":
                    case JsonValueKind.False: tax += value; break;
                    default: throw new ImportPostingException("Confirm who remitted this tax in Shopify.");
                }
            }
            if (tax + channel != ShopMoney(order, "totalTaxSet"))
                throw new ImportPostingException("Order tax differs from the tax lines.");
            if (type == "TAX_ADJUSTMENT_DEBIT")
            {
                if (channel != -amount || tax != 0)
                    throw new ImportPostingException("Verify the channel withholding against the order.");
                items.Add(new(reference, region, 0, 0, 0, fee, name, Marketplace: amount, Movement: type));
                continue;
            }
            // Channel withholding may settle separately, even in another payout.
            var total = ShopMoney(order, "originalTotalPriceSet");
            if ((tax != 0 || channel != 0) && amount * sign != total)
                throw new ImportPostingException("Verify partial payments, refunds or marketplace withholding with settlement CSV.");
            items.Add(new(reference, region, amount - (tax + channel) * sign, tax * sign,
                channel * sign, fee, name, Marketplace: channel * sign, Movement: type));
        }
        return new(id, date, net, items.OrderBy(i => i.Reference, StringComparer.Ordinal).ToArray());
    }

    private static string Region(JsonElement order)
    {
        var address = order.GetProperty("shippingAddress");
        if (address.ValueKind == JsonValueKind.Null) address = order.GetProperty("billingAddress");
        return address.ValueKind == JsonValueKind.Object && address.GetProperty("provinceCode").GetString() is { } province
            ? $"{address.GetProperty("countryCodeV2")}-{province}" : "Unallocated";
    }

    // This is an order-date cross-check, never an additional source of ledger entries.
    public async Task<string[]> OrdersAsync(Guid company, DateOnly start, DateOnly end, CancellationToken token)
    {
        await Connect(company, token);
        var filter = FormattableString.Invariant($"created_at:>='{start:yyyy-MM-dd}T00:00:00Z' created_at:<'{end.AddDays(1):yyyy-MM-dd}T00:00:00Z'");
        var lines = new List<(string Region, decimal Amount, JsonValueKind Liability)>();
        var warnings = new List<string>();
        string? after = null;
        var pages = new HashSet<string>();
        int paid = 0, skipped = 0;
        do
        {
            var data = await Query("""
                query TaxReview($filter:String!, $after:String) {
                  currentAppInstallation { accessScopes { handle } }
                  orders(first:50, query:$filter, after:$after, sortKey:CREATED_AT) {
                    nodes {
                      test cancelledAt displayFinancialStatus createdAt
                      currentTotalTaxSet { shopMoney { amount currencyCode } }
                      currentTaxLines { channelLiable priceSet { shopMoney { amount currencyCode } } }
                      shippingAddress { countryCodeV2 provinceCode }
                      billingAddress { countryCodeV2 provinceCode }
                    }
                    pageInfo { hasNextPage endCursor }
                  }
                }
                """, new { filter, after }, token);
            if (after == null && !data.GetProperty("currentAppInstallation").GetProperty("accessScopes")
                    .EnumerateArray().Any(s => s.GetProperty("handle").GetString() == "read_all_orders"))
                warnings.Add("Limited access: only the last 60 days of orders are available.");
            var orders = data.GetProperty("orders");
            foreach (var order in orders.GetProperty("nodes").EnumerateArray())
            {
                var date = DateOnly.FromDateTime(order.GetProperty("createdAt").GetDateTimeOffset().UtcDateTime);
                if (date < start || date > end || order.GetProperty("test").GetBoolean() ||
                    order.GetProperty("cancelledAt").ValueKind != JsonValueKind.Null ||
                    order.GetProperty("displayFinancialStatus").GetString() is not ("PAID" or "PARTIALLY_REFUNDED"))
                {
                    skipped++;
                    continue;
                }
                var taxes = order.GetProperty("currentTaxLines").EnumerateArray().ToArray();
                if (taxes.Sum(l => ShopMoney(l, "priceSet")) != ShopMoney(order, "currentTotalTaxSet"))
                {
                    skipped++;
                    warnings.Add("Inconsistent order tax totals. Compare the Shopify tax report.");
                    continue;
                }
                paid++;
                foreach (var line in taxes)
                    lines.Add((Region(order), ShopMoney(line, "priceSet"), line.GetProperty("channelLiable").ValueKind));
            }
            var page = orders.GetProperty("pageInfo");
            if (!page.GetProperty("hasNextPage").GetBoolean()) break;
            after = page.GetProperty("endCursor").GetString();
            if (string.IsNullOrEmpty(after) || !pages.Add(after) || pages.Count > 200)
                throw new ImportPostingException("Incomplete order pages. Retry a shorter range.");
        } while (true);
        var result = warnings.Distinct().ToList();
        result.Add($"{paid} paid or partially refunded orders · {skipped} skipped · current tax {lines.Sum(l => l.Amount):N2} USD");
        foreach (var group in lines.Where(l => l.Amount != 0).GroupBy(l => l.Region).OrderBy(g => g.Key))
            result.Add($"{group.Key}   merchant {group.Where(l => l.Liability == JsonValueKind.False).Sum(l => l.Amount):N2}" +
                $"   channel {group.Where(l => l.Liability == JsonValueKind.True).Sum(l => l.Amount):N2}" +
                $"   unknown {group.Where(l => l.Liability == JsonValueKind.Null).Sum(l => l.Amount):N2}");
        return result.ToArray();
    }

    private static decimal ShopMoney(JsonElement parent, string field) =>
        parent.GetProperty(field).ValueKind == JsonValueKind.Object
            ? Usd(parent.GetProperty(field).GetProperty("shopMoney"))
            : throw new ImportPostingException("Missing order totals.");

    private static decimal Usd(JsonElement value) =>
        value.GetProperty("currencyCode").GetString() == "USD" &&
        decimal.TryParse(value.GetProperty("amount").ToString(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var amount) ? amount :
            throw new ImportPostingException("Only USD settlements with USD orders are supported.");

    private async Task<List<JsonElement>> Pages(string field, string fields, string filter, CancellationToken token)
    {
        var result = new List<JsonElement>();
        var cursors = new HashSet<string>();
        string? after = null;
        var extra = field == "balanceTransactions" ? ", hideTransfers:true" : "";
        var query = "query Page($filter:String!, $after:String) { shopifyPaymentsAccount { " +
            field + "(first:100, after:$after, query:$filter" + extra + ") { nodes { " + fields +
            " } pageInfo { hasNextPage endCursor } } } }";
        do
        {
            var data = await Query(query, new { filter, after }, token);
            var connection = data.GetProperty("shopifyPaymentsAccount").GetProperty(field);
            result.AddRange(connection.GetProperty("nodes").EnumerateArray());
            var page = connection.GetProperty("pageInfo");
            if (!page.GetProperty("hasNextPage").GetBoolean()) break;
            after = page.GetProperty("endCursor").GetString();
            if (string.IsNullOrEmpty(after) || !cursors.Add(after) || cursors.Count > 100)
                throw new ImportPostingException("Incomplete Shopify pages. Retry a shorter range.");
        } while (true);
        return result;
    }

    private async Task<JsonElement> Query(string query, object variables, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{domain}/admin/api/2026-04/graphql.json")
        {
            Content = JsonContent.Create(new { query, variables })
        };
        request.Headers.Add("X-Shopify-Access-Token", accessToken);
        using var response = await http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode)
            throw new ImportPostingException($"Shopify returned HTTP {(int)response.StatusCode}. Check access and retry.");
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        if (json.TryGetProperty("errors", out var errors) &&
            errors.EnumerateArray().Any(e => e.TryGetProperty("extensions", out var ext) &&
                ext.TryGetProperty("code", out var code) && code.GetString() == "ACCESS_DENIED"))
            throw new ImportPostingException("Access denied. Approve Shopify Payments account, payout and order read scopes in Shopify Admin.");
        if (json.TryGetProperty("errors", out _) || !json.TryGetProperty("data", out var data))
            throw new ImportPostingException("Shopify query failed. Check payout and order permissions or retry a shorter range.");
        return data;
    }
}
