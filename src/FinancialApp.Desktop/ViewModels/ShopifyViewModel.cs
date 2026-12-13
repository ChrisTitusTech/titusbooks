using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;
using FinancialApp.Desktop.Services;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class ShopifyViewModel(Guid company, TitusBooksApiClient api, IImportFilePicker? picker,
    Func<Task> refreshWorkspace) : ViewModelBase
{
    [ObservableProperty] private DateTime? start = DateTime.Today.AddDays(-6);
    [ObservableProperty] private DateTime? end = DateTime.Today;
    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool needsSetup;
    [ObservableProperty] private bool canStage;
    [ObservableProperty] private string connection = "";
    [ObservableProperty] private string balances = "";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private string[] details = [];
    [ObservableProperty] private bool webTaxConfirmed;
    private ShopifyRequest? preview;
    partial void OnWebTaxConfirmedChanged(bool value) => Reset();

    partial void OnStartChanged(DateTime? value) => ResetRange();
    partial void OnEndChanged(DateTime? value) => ResetRange();

    private void ResetRange()
    {
        WebTaxConfirmed = false;
        Reset();
    }

    private void Reset()
    {
        preview = null;
        CanStage = false;
        Details = [];
        Message = "";
        Balances = "";
    }

    private async Task Run(Func<ShopifyRequest, Task> action)
    {
        if (Busy) return;
        Busy = true;
        try
        {
            if (Start is not DateTime startDate || End is not DateTime endDate || startDate > endDate)
                throw new InvalidOperationException("Choose a valid date range.");
            Message = "Loading Shopify activity...";
            await action(new(DateOnly.FromDateTime(startDate), DateOnly.FromDateTime(endDate)));
        }
        catch (Exception ex)
        {
            CanStage = false;
            Details = [];
            Message = ex is InvalidOperationException ? ex.Message :
                "Could not confirm completion. Refresh the inbox and retry a smaller date range.";
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    public Task RefreshAsync() => Summary(false);

    [RelayCommand]
    private Task SetupAsync() => Summary(true);

    private Task Summary(bool setup) => Run(async request =>
    {
        Reset();
        var summary = await api.ShopifySummaryAsync(company, request, setup);
        NeedsSetup = !summary.Ready;
        Connection = summary.Configured ? "API configured" : "CSV only";
        Balances = $"Posted tax payable at end   {summary.Payable:N2} USD     /     Imported tax payments   {summary.Paid:N2}     /     " +
            $"Checking transfers (incl. staged)   {summary.TransferCount} · {summary.Transfers:N2}";
        Message = NeedsSetup ? "Set up the missing USD accounts for Shopify Balance, Sales Income, Merchant Fees and Sales Tax Payable." :
            "Tax by payout date · channel tax is excluded from your liability. Match to Shopify tax reports before filing.";
        Details = summary.Regions;
        if (setup) await refreshWorkspace();
    });

    [RelayCommand]
    private Task SyncAsync() => Run(request => Preview(request with { WebTaxConfirmed = WebTaxConfirmed }));

    [RelayCommand]
    private Task OrdersAsync() => Run(async request =>
    {
        CanStage = false;
        Details = await api.ShopifyOrdersAsync(company, request);
        Message = "Order dates (UTC) · current tax after refunds by address region. For comparison only. No entries created.";
    });

    [RelayCommand]
    private Task SettlementsAsync() => File(false);

    [RelayCommand]
    private Task StatementAsync() => File(true);

    private Task File(bool statement) => Run(async request =>
    {
        CanStage = false;
        Details = [];
        if (picker == null || await picker.PickCsvAsync() is not { } file)
        {
            Message = "No file selected.";
            return;
        }
        if (!statement)
        {
            await Preview(request with { Csv = file.Content });
            return;
        }
        Details = await api.ShopifyStatementAsync(company, request with { Csv = file.Content });
        Message = $"{file.FileName} · all posted rows · suggested matches only. No entries created.";
    });

    [RelayCommand]
    private Task StageAsync() => Run(async _ =>
    {
        if (preview == null || !CanStage) return;
        CanStage = false;
        await Preview(preview);
        await refreshWorkspace();
    });

    private async Task Preview(ShopifyRequest request)
    {
        CanStage = false;
        var result = await api.ShopifyPayoutsAsync(company, request);
        preview = result.Key == null ? null : request with { PreviewKey = result.Key };
        CanStage = preview != null;
        var label = request.PreviewKey == null ? "new" : "staged in Ready to post";
        Message = $"{result.Count} {label} · {result.Duplicates} already imported · {result.Warnings.Length} held\n" +
            $"Sales {result.Sales:N2}    Refunds {result.Refunds:N2}    Fees {result.Fees:N2}    Tax {result.Tax:N2}    " +
            $"Channel tax {result.ChannelTax:N2}    Net {result.Net:N2} USD";
        Details = [.. result.Warnings, .. result.Details];
    }
}
