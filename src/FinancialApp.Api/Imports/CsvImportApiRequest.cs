using FinancialApp.Core.Accounting;
using FinancialApp.Importers;

namespace FinancialApp.Api.Imports;

public sealed record CsvImportApiRequest(
    string Source,
    string? FileName,
    string CsvContent,
    CsvColumnMappingRequest Mapping,
    Guid SourceAccountId)
{
    public async Task<CsvImportRequest> ToImportRequestAsync(
        Guid organizationId, IAccountRepository accounts, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Source) || string.Equals(Source.Trim(), Core.Imports.ShopifyPayout.Source, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use the Shopify tab to import payouts.");
        var account = await accounts.GetByIdAsync(organizationId, SourceAccountId, cancellationToken);
        if (account is not { IsActive: true, AccountType: AccountType.Asset or AccountType.Liability or AccountType.Equity })
        {
            throw new InvalidOperationException("Select an active source account in this company before importing.");
        }

        return new CsvImportRequest(
            organizationId,
            Source,
            FileName,
            CsvContent,
            Mapping.ToMapping(),
            account.Id,
            account.Currency);
    }
}
