using System.Text.Json;
using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Imports;

// Sales and refunds exclude tax. Refunds and returned tax carry a negative sign.
// Channel tax is informational: it never enters the merchant's payable or payout.
public sealed record ShopifyComponent(string Reference, string Region, decimal Sales, decimal Tax,
    decimal ChannelTax, decimal Fees, string? Order = null);

public sealed record ShopifyPayout(string Id, DateOnly Date, decimal Net, ShopifyComponent[] Items)
{
    public const string Source = "Shopify Payments";
    public const string Balance = "Shopify Balance";
    public const string Payable = "Sales Tax Payable";
    public const string Income = "Sales Income";

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 40 || !Id.All(char.IsAsciiDigit) ||
            Date == default || Net == 0 || !Money.FitsLedger(Net) || Items is not { Length: > 0 } ||
            Items.Any(i => i == null || string.IsNullOrWhiteSpace(i.Reference) ||
                string.IsNullOrWhiteSpace(i.Region) || i.Region.Length > 32 ||
                !Money.FitsLedger(i.Sales) || !Money.FitsLedger(i.Fees) ||
                !Money.FitsLedger(i.Tax) || !Money.FitsLedger(i.ChannelTax)) ||
            Items.DistinctBy(i => i.Reference).Count() != Items.Length ||
            Items.Sum(i => i.Sales + i.Tax - i.Fees) != Net)
            throw new ImportPostingException($"Check Shopify payout {Id}. Verify unique references, tax, fees and net to the cent.");
    }

    public static ShopifyPayout Read(ImportedTransaction row)
    {
        try
        {
            var payout = JsonSerializer.Deserialize<ShopifyPayout>(row.RawPayloadJson ?? "null");
            if (payout != null && payout.Net == row.Amount && payout.Date == row.PostedDate &&
                payout.Id == row.SourceTransactionId && row.Currency == "USD")
            {
                payout.Validate();
                return payout;
            }
        }
        catch (JsonException) { }
        throw new ImportPostingException("Shopify settlement details are missing or inconsistent. Review the payout.");
    }

    public static Account Require(IEnumerable<Account> accounts, string name, AccountType type)
    {
        var matches = accounts.Where(a => a.IsActive && a.AccountType == type && a.Currency == "USD" &&
            string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0] :
            throw new ImportPostingException($"Set up one active USD {type} account named {name}.");
    }

    public JournalEntry Entry(ImportedTransaction row, IReadOnlyList<Account> accounts)
    {
        var balance = Require(accounts, Balance, AccountType.Asset);
        var sales = Require(accounts, Income, AccountType.Income);
        var fees = Require(accounts, DefaultChartOfAccounts.MerchantFees, AccountType.Expense);
        var tax = Require(accounts, Payable, AccountType.Liability);
        if (balance.Id != row.SourceAccountId || row.CategoryAccountId != sales.Id)
            throw new ImportPostingException("Use Shopify Balance and Sales Income for Shopify payouts.");

        var lines = new List<JournalLineDraft>();
        void Add(Account account, decimal signedDebit, string memo)
        {
            if (signedDebit != 0)
                lines.Add(new JournalLineDraft { AccountId = account.Id, Memo = memo,
                    Debit = Math.Max(0, signedDebit), Credit = Math.Max(0, -signedDebit) });
        }
        Add(balance, Net, row.Description);
        Add(sales, -Items.Sum(i => Math.Max(0, i.Sales)), "Shopify sales");
        Add(sales, -Items.Sum(i => Math.Min(0, i.Sales)), "Shopify refunds");
        Add(fees, Items.Sum(i => i.Fees), "Shopify processing fees");
        foreach (var region in Items.GroupBy(i => i.Region))
            Add(tax, -region.Sum(i => i.Tax), $"Shopify sales tax {region.Key}");

        var entry = new JournalEntryDraft { OrganizationId = row.OrganizationId, EntryDate = Date,
            Memo = row.Description, SourceImportedTransactionId = row.Id, Lines = lines }.ToJournalEntry();
        entry.EnsureBalanced();
        return entry;
    }
}
