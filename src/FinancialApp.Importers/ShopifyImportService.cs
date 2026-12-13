using System.Security.Cryptography;
using System.Text.Json;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Api;
using FinancialApp.Core.Imports;

namespace FinancialApp.Importers;

public sealed class ShopifyImportService(IShopifyReader reader, IImportRepository imports,
    IAccountRepository accounts, ILedgerRepository ledger)
{
    private static readonly (string Name, AccountType Type)[] Required =
    [
        (ShopifyPayout.DisputeAccount, AccountType.Asset), (ShopifyPayout.MarketplaceAccount, AccountType.Liability),
        (ShopifyPayout.Balance, AccountType.Asset), (ShopifyPayout.Income, AccountType.Income),
        (DefaultChartOfAccounts.MerchantFees, AccountType.Expense), (ShopifyPayout.Payable, AccountType.Liability)
    ];

    public async Task<ShopifySummary> Summary(Guid company, ShopifyRequest request, bool setup, CancellationToken token)
    {
        var chart = await accounts.ListByOrganizationAsync(company, token);
        var missing = Required.Where(pair => !chart.Any(a =>
            a.Name.Equals(pair.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var (name, type) in Required.Except(missing))
            ShopifyPayout.Require(chart, name, type);
        if (setup)
        {
            foreach (var (name, type) in missing)
                await accounts.AddAsync(new Account { Id = Guid.NewGuid(), OrganizationId = company,
                    AccountType = type, Name = name }, token);
            chart = await accounts.ListByOrganizationAsync(company, token);
        }
        var balance = chart.FirstOrDefault(a => a.Name.Equals(ShopifyPayout.Balance, StringComparison.OrdinalIgnoreCase));
        var tax = chart.FirstOrDefault(a => a.Name.Equals(ShopifyPayout.Payable, StringComparison.OrdinalIgnoreCase));
        var lines = tax == null ? [] : await ledger.ReadAsync(company, null, request.End, tax.Id, null, token);
        var rows = (await imports.ListTransactionsAsync(company, null, token)).Where(t =>
            t.PostedDate >= request.Start && t.PostedDate <= request.End &&
            t.Status is ImportedTransactionStatus.Posted or ImportedTransactionStatus.Categorized).ToList();
        var transfers = rows.Where(t => balance != null && t.CategoryAccountId == balance.Id &&
            t.Source == "Bank of America" && t.Amount > 0).ToList();
        var payouts = rows.Where(t => t.Source == ShopifyPayout.Source).ToList();
        var payoutIds = payouts.Select(t => t.Id).ToHashSet();
        var regions = payouts.SelectMany(t => ShopifyPayout.Read(t).Items.Select(i => (t.Status, Item: i)))
            .Where(x => x.Item.Tax != 0 || x.Item.ChannelTax != 0)
            .GroupBy(x => x.Item.Region).OrderBy(group => group.Key)
            .Select(group => $"{group.Key}   posted {group.Where(x => x.Status == ImportedTransactionStatus.Posted).Sum(x => x.Item.Tax):N2}" +
                $"   staged {group.Where(x => x.Status == ImportedTransactionStatus.Categorized).Sum(x => x.Item.Tax):N2}" +
                $"   channel {group.Sum(x => x.Item.ChannelTax):N2}").ToArray();
        return new(reader.Configured(company), setup || missing.Count == 0, lines.Sum(l => l.Credit - l.Debit),
            lines.Where(l => l.EntryDate >= request.Start && l.SourceImportId is Guid id && !payoutIds.Contains(id))
                .Sum(l => l.Debit), transfers.Sum(t => t.Amount), transfers.Count, regions);
    }

    public Task<string[]> Orders(Guid company, ShopifyRequest request, CancellationToken token) =>
        reader.OrdersAsync(company, request.Start, request.End, token);

    public async Task<string[]> Statement(Guid company, string csv, CancellationToken token)
    {
        var chart = await accounts.ListByOrganizationAsync(company, token);
        return ShopifyCsv.MatchStatement(csv, await imports.ListTransactionsAsync(company, null, token),
            ShopifyPayout.Require(chart, ShopifyPayout.Balance, AccountType.Asset).Id,
            ShopifyPayout.Require(chart, "Checking", AccountType.Asset).Id);
    }

    public async Task<ShopifyPreview> Payouts(Guid company, ShopifyRequest request, CancellationToken token)
    {
        var chart = await accounts.ListByOrganizationAsync(company, token);
        var balance = ShopifyPayout.Require(chart, ShopifyPayout.Balance, AccountType.Asset);
        var sales = ShopifyPayout.Require(chart, ShopifyPayout.Income, AccountType.Income);
        var feed = request.Csv == null ? await reader.FetchAsync(company, request.Start, request.End, request.WebTaxConfirmed, token)
            : ShopifyCsv.Settlements(request.Csv);
        var existing = (await imports.ListTransactionsAsync(company, null, token))
            .Where(t => t.Source == ShopifyPayout.Source).ToLookup(t => t.SourceTransactionId);
        var batch = new ImportBatch { Id = Guid.NewGuid(), OrganizationId = company, Source = ShopifyPayout.Source };
        var rows = new List<ImportedTransaction>();
        var warnings = feed.Warnings.ToList();
        var details = new List<string>();
        var payouts = new List<ShopifyPayout>();
        var duplicates = 0;
        var seen = new HashSet<string>();
        foreach (var payout in feed.Payouts.OrderBy(p => p.Date).ThenBy(p => p.Id, StringComparer.Ordinal))
        {
            payout.Validate();
            if (payout.Date < request.Start || payout.Date > request.End || !seen.Add(payout.Id))
                throw new ImportPostingException("Choose a date range covering all payouts and verify unique payout IDs.");
            if (existing.Contains(payout.Id))
            {
                duplicates++;
                var prior = ShopifyPayout.Read(existing[payout.Id].First());
                if (prior.Date != payout.Date || prior.Net != payout.Net || !prior.Items.SequenceEqual(payout.Items))
                    warnings.Add($"Payout {payout.Id} differs from its prior import. Review it manually.");
                continue;
            }
            var row = new ImportedTransaction
            {
                Id = Guid.NewGuid(), OrganizationId = company, ImportBatchId = batch.Id,
                SourceAccountId = balance.Id, CategoryAccountId = sales.Id, Status = ImportedTransactionStatus.Categorized,
                Source = batch.Source, SourceTransactionId = payout.Id, SourceType = "Settlement", SourceStatus = "Paid",
                Kind = ImportedTransactionKind.Payment, PostedDate = payout.Date, Amount = payout.Net,
                Description = $"Shopify payout {payout.Id} · tax {payout.Items.Sum(i => i.Tax):N2} · fees {payout.Items.Sum(i => i.Fees):N2}",
                Fingerprint = ImportFingerprint.Create(batch.Source, payout.Date, payout.Net, "", payout.Id),
                RawPayloadJson = JsonSerializer.Serialize(payout)
            };
            payout.Entry(row, chart);
            payouts.Add(payout);
            rows.Add(row);
            details.Add($"{payout.Date:yyyy-MM-dd}   {row.Description}   net {payout.Net:N2}");
        }
        var items = payouts.SelectMany(p => p.Items).ToList();
        if (items.Any(i => i.Disputes != 0 || i.Marketplace != 0))
            details.Insert(0, $"Net movements in Balance · disputes {items.Sum(i => i.Disputes):N2} · marketplace {items.Sum(i => i.Marketplace):N2}");
        foreach (var region in items.GroupBy(i => i.Region).Where(g => g.Any(i => i.Tax != 0 || i.ChannelTax != 0)))
            details.Add($"{region.Key}   merchant tax {region.Sum(i => i.Tax):N2}   channel tax {region.Sum(i => i.ChannelTax):N2}");
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { company, Balance = balance.Id, Sales = sales.Id, payouts, warnings })));
        if (request.PreviewKey != null)
        {
            if (key != request.PreviewKey || rows.Count == 0)
                throw new ImportPostingException("Payouts changed. Preview again before staging.");
            await imports.AddBatchAsync(batch, rows, token);
        }
        return new(request.PreviewKey == null && rows.Count > 0 ? key : null, rows.Count, duplicates,
            items.Sum(i => Math.Max(0, i.Sales)), items.Sum(i => Math.Min(0, i.Sales)), items.Sum(i => i.Fees),
            items.Sum(i => i.Tax), items.Sum(i => i.ChannelTax), rows.Sum(r => r.Amount), details.ToArray(), warnings.ToArray());
    }
}
