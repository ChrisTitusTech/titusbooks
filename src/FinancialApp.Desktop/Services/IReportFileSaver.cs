namespace FinancialApp.Desktop.Services;

public interface IReportFileSaver
{
    Task<bool> SavePdfAsync(string suggestedFileName, byte[] content, CancellationToken cancellationToken = default);

    Task<bool> SaveAsync(
        string suggestedFileName,
        string content,
        CancellationToken cancellationToken = default);
}
