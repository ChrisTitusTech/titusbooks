namespace FinancialApp.Importers;

public sealed record CsvImportRequest(
    Guid OrganizationId,
    string Source,
    string? FileName,
    string CsvContent,
    CsvColumnMapping Mapping,
    Guid? SourceAccountId = null,
    string? AccountCurrency = null);
