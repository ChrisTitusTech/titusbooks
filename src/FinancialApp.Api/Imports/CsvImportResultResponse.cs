using FinancialApp.Importers;

namespace FinancialApp.Api.Imports;

public sealed record CsvImportResultResponse(
    Guid? ImportBatchId,
    int PendingCount,
    int CategorizedCount,
    int DuplicateCount,
    int ErrorCount,
    int SkippedCount,
    int MatchedTransferCount = 0)
{
    public static CsvImportResultResponse FromResult(CsvImportResult result)
    {
        return new CsvImportResultResponse(
            result.ImportBatchId,
            result.PendingCount,
            result.CategorizedCount,
            result.DuplicateCount,
            result.ErrorCount,
            result.SkippedCount,
            result.MatchedTransferCount);
    }
}
