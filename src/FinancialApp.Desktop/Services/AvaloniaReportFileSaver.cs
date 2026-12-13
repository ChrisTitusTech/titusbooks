using System.Text;
using Avalonia.Platform.Storage;

namespace FinancialApp.Desktop.Services;

public sealed class AvaloniaReportFileSaver : IReportFileSaver
{
    private readonly Func<IStorageProvider?> storageProviderAccessor;

    public AvaloniaReportFileSaver(Func<IStorageProvider?> storageProviderAccessor)
    {
        this.storageProviderAccessor = storageProviderAccessor;
    }

    public Task<bool> SaveAsync(
        string suggestedFileName,
        string content,
        CancellationToken cancellationToken = default) =>
        SaveFileAsync(suggestedFileName, Encoding.UTF8.GetBytes(content), "csv", "text/csv", cancellationToken);

    public Task<bool> SavePdfAsync(string suggestedFileName, byte[] content, CancellationToken cancellationToken = default) =>
        SaveFileAsync(suggestedFileName, content, "pdf", "application/pdf", cancellationToken);

    private async Task<bool> SaveFileAsync(string suggestedFileName, byte[] content, string extension,
        string mimeType, CancellationToken cancellationToken)
    {
        var storageProvider = storageProviderAccessor();
        if (storageProvider is null)
        {
            return false;
        }

        var file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export report",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = extension,
            FileTypeChoices =
            [
                new FilePickerFileType($"{extension.ToUpperInvariant()} file")
                {
                    Patterns = [$"*.{extension}"],
                    MimeTypes = [mimeType]
                }
            ]
        });

        if (file is null)
        {
            return false;
        }

        await using var stream = await file.OpenWriteAsync();
        if (stream.CanSeek)
        {
            stream.SetLength(0);
        }

        await stream.WriteAsync(content, cancellationToken);
        return true;
    }
}
