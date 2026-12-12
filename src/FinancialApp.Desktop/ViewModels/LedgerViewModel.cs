using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Api;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class AdjustmentRow : ViewModelBase
{
    public AdjustmentRow(IEnumerable<AccountSummary> accounts) => Accounts = accounts;

    public IEnumerable<AccountSummary> Accounts { get; }
    [ObservableProperty] private AccountSummary? account;
    [ObservableProperty] private string debit = "";
    [ObservableProperty] private string credit = "";

    public JournalLineDraft ToDraft() => new()
    {
        AccountId = Account?.Id ?? throw new InvalidOperationException("Choose an account on each line."),
        Debit = Parse(Debit),
        Credit = Parse(Credit)
    };

    private static decimal Parse(string value) => string.IsNullOrWhiteSpace(value) ? 0 :
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? amount : throw new InvalidOperationException("Use positive amounts with a decimal point.");
}

public sealed partial class MainWindowViewModel
{
    private int ledgerVersion;
    private int detailVersion;

    public bool IsLedgerPage => CurrentPage == NavigationPage.Ledger;
    public IReadOnlyList<string> LedgerTypes { get; } = ["General Ledger", "Trial Balance", "Balance Sheet"];
    public ObservableCollection<AdjustmentRow> AdjustmentRows { get; } = [];
    [ObservableProperty] private string ledgerType = "General Ledger";
    [ObservableProperty] private string ledgerStart = "";
    [ObservableProperty] private string ledgerEnd = Today();
    [ObservableProperty] private AccountSummary? ledgerAccount;
    [ObservableProperty] private string ledgerEntryId = "";
    [ObservableProperty] private LedgerReport? ledger;
    [ObservableProperty] private LedgerLine? selectedLine;
    [ObservableProperty] private IReadOnlyList<LedgerLine>? journalDetail;
    [ObservableProperty] private string postingDate = Today();
    [ObservableProperty] private string postingReason = "";
    [ObservableProperty] private string reversalDate = Today();
    [ObservableProperty] private string reversalReason = "";
    [ObservableProperty] private int ledgerTab;
    [ObservableProperty] private bool postingJournal;

    public bool IsGeneralLedger => LedgerType == "General Ledger";
    public string DebitTitle => LedgerType == "Balance Sheet" ? "Assets" : "Debit";
    public string CreditTitle => LedgerType == "Balance Sheet" ? "Liabilities + equity" : "Credit";
    public LedgerLine? Detail => JournalDetail?.FirstOrDefault();
    public bool CanReverse => Detail is { IsAdjustment: true, ReversesId: null, ReversedById: null };
    public Guid? RelatedEntry => Detail?.ReversesId ?? Detail?.ReversedById;
    public bool HasSource => Detail?.SourceImportId != null;
    public bool HasRelatedEntry => RelatedEntry.HasValue;
    public bool HasDetail => Detail != null;

    private static string Today() => DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly LedgerDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : throw new InvalidOperationException("Enter dates as YYYY-MM-DD.");

    private void ResetLedger()
    {
        ClearLedger();
        LedgerAccount = null;
        LedgerEntryId = "";
        LedgerTab = 0;
        PostingReason = "";
        PostingDate = Today();
        AdjustmentRows.Clear();
        AddLine();
        AddLine();
    }

    private void ClearLedger()
    {
        ledgerVersion++;
        detailVersion++;
        Ledger = null;
        SelectedLine = null;
        JournalDetail = null;
    }

    partial void OnLedgerTypeChanged(string value)
    {
        ClearLedger();
        OnPropertyChanged(nameof(IsGeneralLedger));
        OnPropertyChanged(nameof(DebitTitle));
        OnPropertyChanged(nameof(CreditTitle));
    }

    partial void OnLedgerAccountChanged(AccountSummary? value) => ClearLedger();
    partial void OnLedgerEntryIdChanged(string value) => ClearLedger();
    partial void OnLedgerStartChanged(string value) => ClearLedger();
    partial void OnLedgerEndChanged(string value) => ClearLedger();

    partial void OnJournalDetailChanged(IReadOnlyList<LedgerLine>? value)
    {
        ReversalReason = "";
        ReversalDate = Today();
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(CanReverse));
        OnPropertyChanged(nameof(RelatedEntry));
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(HasRelatedEntry));
        OnPropertyChanged(nameof(HasDetail));
    }

    partial void OnSelectedLineChanged(LedgerLine? value)
    {
        if (value != null)
        {
            _ = OpenEntryAsync(value.EntryId);
        }
    }

    private LedgerQuery Query()
    {
        var company = SelectedOrganization?.Id ?? throw new InvalidOperationException("Select a company first.");
        var end = LedgerDate(LedgerEnd);
        if (!IsGeneralLedger)
        {
            return new(company, LedgerType, end);
        }

        Guid? entry = null;
        if (!string.IsNullOrWhiteSpace(LedgerEntryId))
        {
            entry = Guid.TryParse(LedgerEntryId, out var id) ? id : throw new InvalidOperationException("Enter a valid entry ID.");
        }

        return new(company, LedgerType, end, string.IsNullOrWhiteSpace(LedgerStart) ? null : LedgerDate(LedgerStart),
            LedgerAccount?.Id, entry);
    }

    [RelayCommand]
    public async Task RunLedgerAsync()
    {
        ClearLedger();
        var version = ledgerVersion;
        try
        {
            if (apiClient is null) return;
            var report = await apiClient.GetLedgerAsync(Query());
            if (version != ledgerVersion) return;
            Ledger = report;
            WorkspaceMessage = IsGeneralLedger ? "Select a line to view the full entry." : $"{LedgerType} as of {LedgerEnd}.";
        }
        catch (Exception e) when (IsApiError(e))
        {
            if (version == ledgerVersion) ShowError(e);
        }
    }

    [RelayCommand]
    private void ClearFilters()
    {
        LedgerEntryId = "";
        LedgerAccount = null;
        LedgerStart = "";
        LedgerEnd = Today();
    }

    [RelayCommand]
    private async Task ExportLedgerAsync()
    {
        try
        {
            if (apiClient is null || reportFileSaver is null) return;
            var query = Query();
            var version = ledgerVersion;
            var csv = await apiClient.ExportLedgerAsync(query);
            if (version != ledgerVersion) return;
            var saved = await reportFileSaver.SaveAsync($"{LedgerType}-{LedgerEnd}.csv", csv);
            WorkspaceMessage = saved ? "Report exported." : "Export canceled.";
        }
        catch (Exception e) when (IsApiError(e) || e is IOException or UnauthorizedAccessException)
        {
            ShowError(e);
        }
    }

    [RelayCommand]
    private async Task RelatedAsync()
    {
        if (RelatedEntry is Guid id) await OpenEntryAsync(id);
    }

    private async Task OpenEntryAsync(Guid id)
    {
        if (SelectedOrganization is null || apiClient is null) return;
        var version = ++detailVersion;
        JournalDetail = null;
        try
        {
            var detail = await apiClient.GetJournalAsync(SelectedOrganization.Id, id);
            if (version == detailVersion) JournalDetail = detail;
        }
        catch (Exception e) when (IsApiError(e))
        {
            if (version == detailVersion) ShowError(e);
        }
    }

    [RelayCommand]
    private async Task SourceImportAsync()
    {
        if (Detail?.SourceImportId is not Guid id || SelectedOrganization is null || apiClient is null) return;
        var version = detailVersion;
        try
        {
            var rows = await apiClient.ListImportedTransactionsAsync(SelectedOrganization.Id, "Posted");
            if (version != detailVersion) return;
            var source = rows.SingleOrDefault(row => row.Id == id);
            WorkspaceMessage = source == null ? "Import unavailable."
                : $"{source.Source} / {source.PostedDate:yyyy-MM-dd} / {source.Description} / {source.Amount:N2} {source.Currency} / {source.Id}";
        }
        catch (Exception e) when (IsApiError(e))
        {
            ShowError(e);
        }
    }

    [RelayCommand]
    private void AddLine() => AdjustmentRows.Add(new AdjustmentRow(ActiveAccounts));

    [RelayCommand]
    private void RemoveLine()
    {
        if (AdjustmentRows.Count > 2) AdjustmentRows.RemoveAt(AdjustmentRows.Count - 1);
    }

    [RelayCommand]
    private async Task PostJournalAsync(string action)
    {
        if (apiClient is null || SelectedOrganization is null || PostingJournal) return;
        var company = SelectedOrganization.Id;
        try
        {
            PostingJournal = true;
            var date = LedgerDate(action == "reverse" ? ReversalDate : PostingDate);
            var posted = action switch
            {
                "adjust" => await apiClient.AdjustAsync(company,
                    new Adjustment(date, PostingReason, AdjustmentRows.Select(row => row.ToDraft()).ToArray())),
                "reverse" when CanReverse => await apiClient.ReverseAsync(company, Detail!.EntryId, new Reversal(date, ReversalReason)),
                _ => throw new InvalidOperationException("Select an unreversed adjustment.")
            };
            if (company != SelectedOrganization?.Id) return;
            if (action == "adjust")
            {
                ResetLedger();
            }

            ClearReport();
            ClearFilters();
            LedgerType = "General Ledger";
            LedgerEnd = date.ToString("O", CultureInfo.InvariantCulture);
            LedgerEntryId = posted.Id.ToString();
            await RunLedgerAsync();
            await LoadRegisterAsync();
            if (company == SelectedOrganization?.Id)
            {
                WorkspaceMessage = Ledger == null
                    ? $"Posted entry {posted.Id}. Refresh to see updates."
                    : $"Posted journal entry {posted.Id}.";
            }
        }
        catch (Exception e) when (IsApiError(e))
        {
            ShowError(e);
        }
        finally
        {
            PostingJournal = false;
        }
    }
}
