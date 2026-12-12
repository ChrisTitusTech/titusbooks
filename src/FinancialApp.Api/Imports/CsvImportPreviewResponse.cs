using FinancialApp.Importers;

namespace FinancialApp.Api.Imports;

public sealed record CsvImportPreviewResponse(
    IReadOnlyList<string> Headers,
    IReadOnlyList<CsvImportRowResponse> Rows,
    int ValidCount,
    int ErrorCount,
    int SkippedCount,
    Guid SourceAccountId)
{
    public static CsvImportPreviewResponse FromPreview(CsvImportPreview preview, Guid sourceAccountId)
    {
        return new CsvImportPreviewResponse(
            preview.Headers,
            preview.Rows.Select(CsvImportRowResponse.FromRow).ToList(),
            preview.ValidCount,
            preview.ErrorCount,
            preview.SkippedCount,
            sourceAccountId);
    }
}
