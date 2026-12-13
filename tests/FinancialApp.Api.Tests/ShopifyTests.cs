using System.Net;
using System.Net.Http.Json;
using FinancialApp.Api.Imports;
using FinancialApp.Core.Api;
using FinancialApp.Core.Imports;
using FinancialApp.Importers;
using Microsoft.Extensions.Configuration;
using static FinancialApp.Api.Tests.EndpointTestSupport;

namespace FinancialApp.Api.Tests;

public sealed class ShopifyTests
{
    private const string Csv = """
        Payout ID,Date,Currency,Status,Net,Reference,Region,Sales,Tax,Channel Tax,Fees
        890,2026-03-02,USD,Paid,92.20,A,US-CA,100,8,0,3
        890,2026-03-02,USD,Paid,92.20,B,US-CA,-10,-0.80,0,0
        890,2026-03-02,USD,Paid,92.20,C,US-FL,-2,0,-0.10,0
        """;
    private static readonly ShopifyRequest Range = new(new(2026, 3, 1), new(2026, 3, 31));

    [Fact]
    public async Task Settlement_PreviewsDeduplicatesAndPostsOnlyTheMerchantTax()
    {
        var repo = new InMemoryRepositories();
        await using var factory = CreateFactory(repo);
        using var http = factory.CreateClient();
        var id = await CreateOrganizationAsync(http);
        var api = new TitusBooksApiClient(http);
        Assert.False((await api.ShopifySummaryAsync(id, Range)).Ready);
        Assert.True((await api.ShopifySummaryAsync(id, Range, true)).Ready);
        var request = Range with { Csv = Csv };
        var preview = await api.ShopifyPayoutsAsync(id, request);
        Assert.NotNull(preview.Key);
        Assert.Equal(7.20m, preview.Tax);
        Assert.Equal(-0.10m, preview.ChannelTax);
        Assert.Equal(-12, preview.Refunds);
        Assert.Empty(await repo.ListTransactionsAsync(id));
        var stage = request with { PreviewKey = preview.Key };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            api.ShopifyPayoutsAsync(id, stage with { Csv = Csv.Replace("US-CA", "US-NY") }));
        Assert.Equal(1, (await api.ShopifyPayoutsAsync(id, stage)).Count);
        Assert.Equal(1, (await api.ShopifyPayoutsAsync(id, request)).Duplicates);
        Assert.Empty(await repo.ReadAsync(id, null, null, null, null, default));
        var row = Assert.Single(await repo.ListTransactionsAsync(id));
        Assert.Equal(ImportedTransactionStatus.Categorized, row.Status);
        var response = await http.PostAsJsonAsync($"/organizations/{id}/imports/transactions/post",
            new PostImportedTransactionsRequest([row.Id], null));
        response.EnsureSuccessStatusCode();
        var lines = await repo.ReadAsync(id, null, null, null, null, default);
        Assert.Equal(0, lines.Sum(l => l.Debit - l.Credit));
        Assert.Equal(92.20m, lines.Single(l => l.AccountName == "Shopify Balance").Debit);
        Assert.Equal(3, lines.Single(l => l.AccountName == "Merchant Fees").Debit);
        Assert.Equal(88, lines.Where(l => l.AccountName == "Sales Income").Sum(l => l.Credit - l.Debit));
        var summary = await api.ShopifySummaryAsync(id, Range);
        Assert.Equal(7.20m, summary.Payable);
        Assert.Equal(0, summary.Paid);
        Assert.Equal(2, summary.Regions.Length);
        Assert.Contains(summary.Regions, line => line.Contains("US-CA"));
    }

    [Theory]
    [InlineData("92.20", "92.21")]
    [InlineData("USD", "EUR")]
    [InlineData("Paid", "Pending")]
    [InlineData(",B,", ",A,")]
    [InlineData("100,8", "100.001,7.999")]
    public void Settlement_RejectsUnsafeRows(string oldValue, string replacement) =>
        Assert.Throws<ImportPostingException>(() => ShopifyCsv.Settlements(Csv.Replace(oldValue, replacement)));

    [Fact]
    public void Statement_DoesNotMatchTwoWithdrawalsToOneBankDeposit()
    {
        var balance = Guid.NewGuid();
        var checking = Guid.NewGuid();
        var deposit = new ImportedTransaction
        {
            Id = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), SourceAccountId = checking,
            CategoryAccountId = balance, Source = "Bank of America", PostedDate = new(2026, 3, 3),
            Amount = 40, Description = "Example transfer", Fingerprint = "example",
            Status = ImportedTransactionStatus.Categorized
        };
        const string csv = "Date,Amount\n2026-03-02,-40";
        Assert.Contains("Checking transfer", Assert.Single(ShopifyCsv.MatchStatement(csv, [deposit], balance, checking)));
        var ambiguous = ShopifyCsv.MatchStatement(csv + "\n2026-03-04,-40", [deposit], balance, checking);
        Assert.All(ambiguous, label => Assert.Contains("Ambiguous", label));
    }

    [Fact]
    public async Task GraphQl_RequiresExplicitWebTaxConfirmationAndIsCompanyScoped()
    {
        var company = Guid.NewGuid();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Shopify:{company}:Domain"] = "example.myshopify.com",
            [$"Shopify:{company}:AccessToken"] = "fake"
        }).Build();
        var reader = new ShopifyReader(new HttpClient(new FakeStore()), config);
        Assert.False(reader.Configured(Guid.NewGuid()));
        var blocked = await reader.FetchAsync(company, Range.Start, Range.End, false, default);
        Assert.Empty(blocked.Payouts);
        Assert.Single(blocked.Warnings);
        var feed = await reader.FetchAsync(company, Range.Start, Range.End, true, default);
        var payout = Assert.Single(feed.Payouts);
        Assert.Equal(105, payout.Net);
        Assert.Equal(8, Assert.Single(payout.Items).Tax);
        Assert.Equal("US-NY", payout.Items[0].Region);
    }

    private sealed class FakeStore : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("example.myshopify.com", request.RequestUri!.Host);
            var body = await request.Content!.ReadAsStringAsync(token);
            object Money(string amount) => new { amount, currencyCode = "USD" };
            var pageInfo = new { hasNextPage = false };
            object data = body.Contains("balanceTransactions") ? new { shopifyPaymentsAccount = new {
                balanceTransactions = new { pageInfo, nodes = new[] { new { id = "charge", type = "CHARGE", test = false,
                    amount = Money("108"), net = Money("105"), fee = Money("3"),
                    associatedPayout = new { id = "gid://shopify/ShopifyPaymentsPayout/123" },
                    associatedOrder = new { id = "gid://shopify/Order/1", name = "#1" } } } } } }
                : body.Contains("payouts") ? new { shopifyPaymentsAccount = new { payouts = new { pageInfo,
                    nodes = new[] { new { legacyResourceId = "123", status = "PAID",
                        issuedAt = "2026-03-02T00:00:00Z", net = Money("105") } } } } }
                : new { nodes = new[] { new { id = "gid://shopify/Order/1", sourceName = "web",
                    originalTotalPriceSet = new { shopMoney = Money("108") }, totalTaxSet = new { shopMoney = Money("8") },
                    shippingAddress = new { countryCodeV2 = "US", provinceCode = "NY" },
                    taxLines = new[] { new { channelLiable = (bool?)null, priceSet = new { shopMoney = Money("8") } } } } } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { data }) };
        }
    }
}
