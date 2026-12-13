using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;
using FinancialApp.Desktop.Services;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class ShopifyViewModel(Guid company, TitusBooksApiClient api, IImportFilePicker? picker,
    Func<Task> refreshWorkspace, Func<Task> openInbox) : ViewModelBase
{
    [ObservableProperty] private DateTime? start = DateTime.Today.AddDays(-6);
    [ObservableProperty] private DateTime? end = DateTime.Today;
    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool webTaxConfirmed;
    [ObservableProperty] private string message = "";
    [ObservableProperty] private string[] details = [];
    [ObservableProperty] private string[] warnings = [];
    [ObservableProperty] private bool canStage;
    [ObservableProperty] private bool staged;
    [ObservableProperty] private string resultTitle = "";
    [ObservableProperty] private bool showingResults;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsSetup), nameof(Ready), nameof(Configured), nameof(Connection))]
    private ShopifySummary? summary;

    public bool NeedsSetup => Summary is { Ready: false };
    public bool Ready => Summary is { Ready: true };
    public bool Configured => Summary?.Configured == true;
    public string Connection => Summary == null ? "" : Configured ? "Store configured" : "CSV import only";
    public string ServerSettings => $"Shopify__{company}__Domain=your-store.myshopify.com\n" +
        $"Shopify__{company}__ClientId=<client ID>\nShopify__{company}__ClientSecret=<client secret>";

    private ShopifyRequest? preview;
    partial void OnWebTaxConfirmedChanged(bool value) => Reset();
    partial void OnStartChanged(DateTime? value) => ResetRange();
    partial void OnEndChanged(DateTime? value) => ResetRange();

    private void ResetRange()
    {
        WebTaxConfirmed = false;
        Reset();
    }

    [RelayCommand]
    private void Reset()
    {
        preview = null;
        CanStage = Staged = ShowingResults = false;
        Details = [];
        Warnings = [];
        Message = ResultTitle = "";
    }

    private async Task Run(Func<ShopifyRequest, Task> action)
    {
        if (Busy) return;
        Busy = true;
        try
        {
            if (Start is not DateTime startDate || End is not DateTime endDate || startDate > endDate)
                throw new InvalidOperationException("Choose both dates. The start date must be on or before the end date.");
            Message = "Loading Shopify activity...";
            await action(new(DateOnly.FromDateTime(startDate), DateOnly.FromDateTime(endDate)));
        }
        catch (Exception ex)
        {
            Reset();
            Message = ex is InvalidOperationException ? ex.Message :
                "Could not confirm completion. Check the review inbox before trying again.";
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    public Task RefreshAsync() => LoadSummary();

    [RelayCommand]
    private Task SetupAsync() => LoadSummary(setup: true);

    [RelayCommand]
    private Task TaxesAsync() => LoadSummary(showTaxes: true);

    private Task LoadSummary(bool setup = false, bool showTaxes = false) => Run(async request =>
    {
        ResetRange();
        Summary = null;
        Message = setup ? "Creating missing accounts..." : "Checking your Shopify setup...";
        Summary = await api.ShopifySummaryAsync(company, request, setup);
        Message = "";
        if (setup) await refreshWorkspace();
        if (!showTaxes) return;

        ResultTitle = "Sales tax by payout date";
        Message = $"Posted tax payable through {request.End:yyyy-MM-dd}: {Summary.Payable:N2} USD\n" +
            $"Imported tax payments: {Summary.Paid:N2} USD   |   Checking transfers including staged: {Summary.TransferCount} ({Summary.Transfers:N2} USD)\n" +
            "Channel tax is excluded from your liability. Compare with Shopify tax reports before filing.";
        Details = Summary.Regions;
        ShowingResults = true;
    });

    [RelayCommand]
    private Task SyncAsync() => Run(request => Preview(request with { WebTaxConfirmed = WebTaxConfirmed }, "Shopify"));

    [RelayCommand]
    private Task OrdersAsync() => Run(async request =>
    {
        Details = await api.ShopifyOrdersAsync(company, request);
        ResultTitle = "Order taxes by region";
        Message = "Based on UTC order dates and current tax after refunds. No entries created.";
        ShowingResults = true;
    });

    [RelayCommand]
    private Task SettlementsAsync() => File(false);

    [RelayCommand]
    private Task StatementAsync() => File(true);

    private Task File(bool statement) => Run(async request =>
    {
        if (picker == null || await picker.PickCsvAsync() is not { } file)
        {
            Message = "No file selected.";
            return;
        }
        if (!statement)
        {
            await Preview(request with { Csv = file.Content }, file.FileName);
            return;
        }
        Details = await api.ShopifyStatementAsync(company, request with { Csv = file.Content });
        ResultTitle = "Shopify Balance matches";
        Message = $"{file.FileName} - all posted rows in the file. Suggested matches only. No entries created.";
        ShowingResults = true;
    });

    [RelayCommand]
    private Task StageAsync() => preview is { } request && CanStage ? Run(async _ =>
    {
        CanStage = false;
        await Preview(request, "");
        await refreshWorkspace();
    }) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenInboxAsync() => openInbox();

    private async Task Preview(ShopifyRequest request, string source)
    {
        var result = await api.ShopifyPayoutsAsync(company, request);
        Staged = request.PreviewKey != null;
        preview = !Staged && result.Key != null && result.Count > 0 ? request with { PreviewKey = result.Key } : null;
        CanStage = preview != null;
        ResultTitle = Staged ? "Payouts added to the review inbox" :
            CanStage ? "Review payouts before importing" : "No new payouts to import";
        var next = Staged ? "Check the Shopify rows in Ready to post, then choose Post selected." :
            CanStage ? "Only new payouts go to the inbox. Nothing posts to your books yet." :
            "Check the dates and any warnings below.";
        var period = Staged ? "" : $"{source}   |   {request.Start:yyyy-MM-dd} to {request.End:yyyy-MM-dd}\n";
        Message = period + $"{result.Count} {(Staged ? "added" : "new")}   |   {result.Duplicates} already imported   |   Net {result.Net:N2} USD\n" +
            $"Sales {result.Sales:N2}    Refunds {result.Refunds:N2}    Fees {result.Fees:N2}    Tax {result.Tax:N2}    " +
            $"Channel tax {result.ChannelTax:N2}\n{next}";
        Warnings = result.Warnings;
        Details = result.Details;
        ShowingResults = true;
    }
}
