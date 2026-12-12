using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;
using FinancialApp.Desktop.Services;
using FinancialApp.Importers;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const string UnmappedColumn = "(Not mapped)";

    [ObservableProperty]
    private int importTab;

    [ObservableProperty]
    private RulesViewModel? rules;

    partial void OnImportTabChanged(int value)
    {
        if (value == 2 && apiClient != null && SelectedOrganization is { } organization)
        {
            Rules = new RulesViewModel(organization.Id, apiClient, () =>
                SelectedOrganization?.Id == organization.Id ? LoadImportedTransactionsAsync() : Task.CompletedTask);
            _ = Rules.RefreshAsync();
        }
    }

    [ObservableProperty]
    private string importSource = "Generic CSV";

    [ObservableProperty]
    private string? importFileName;

    [ObservableProperty]
    private string? selectedDateColumn;

    [ObservableProperty]
    private string? selectedDescriptionColumn;

    [ObservableProperty]
    private string? selectedAmountColumn;

    [ObservableProperty]
    private string? selectedDebitColumn;

    [ObservableProperty]
    private string? selectedCreditColumn;

    [ObservableProperty]
    private string? selectedSourceIdColumn;

    [ObservableProperty]
    private string? selectedCurrencyColumn;

    [ObservableProperty]
    private string? selectedBalanceColumn;

    [ObservableProperty]
    private string defaultImportCurrency = "USD";

    [ObservableProperty]
    private int importValidCount;

    [ObservableProperty]
    private int importErrorCount;

    [ObservableProperty]
    private int importSkippedCount;

    [ObservableProperty]
    private string selectedImportStatusFilter = "Pending";

    [ObservableProperty]
    private AccountSummary? selectedImportCategory;

    [ObservableProperty]
    private AccountSummary? selectedImportPostingAccount;

    [ObservableProperty]
    private AccountSummary? legacyPostingAccount;

    [ObservableProperty]
    private string inboxPostingAccounts = "Select transactions";

    [ObservableProperty]
    private bool needsLegacyAccount;

    private readonly IImportFilePicker? importFilePicker;

    private string? importCsvContent;
    private int previewVersion;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCsvCommand))]
    private bool canImportCsv;
    private bool skipBalanceOnlyImportRows;

    private int importLoadVersion;

    public ObservableCollection<string> CsvHeaders { get; } = [];

    public IReadOnlyList<string> ImportProfiles { get; } =
        CsvImportProfiles.All.Select(profile => profile.Name).ToList();

    public ObservableCollection<CsvImportPreviewRowSummary> ImportPreviewRows { get; } = [];

    public ObservableCollection<ImportInboxItemViewModel> ImportedTransactions { get; } = [];

    public ObservableCollection<AccountSummary> ImportPostingAccountOptions { get; } = [];

    public IReadOnlyList<string> ImportStatusFilters { get; } =
    [
        "All",
        "Pending",
        "Categorized",
        "Matched Transfers",
        "Possible Transfers",
        "Refunds and Reversals",
        "Posted",
        "Ignored",
        "Duplicate"
    ];

    [RelayCommand]
    public async Task ChooseImportFileAsync()
    {
        if (apiClient is null || importFilePicker is null)
        {
            WorkspaceMessage = "CSV file selection is not available.";
            return;
        }

        try
        {
            var organization = SelectedOrganization;
            var file = await importFilePicker.PickCsvAsync();
            if (file is null)
            {
                WorkspaceMessage = "CSV selection canceled.";
                return;
            }

            if (organization != SelectedOrganization)
            {
                return;
            }

            ResetImportPreview();
            importCsvContent = null;
            ImportFileName = null;
            CsvHeaders.Clear();
            var headers = await apiClient.ReadCsvHeadersAsync(file.Content);
            if (organization != SelectedOrganization)
            {
                return;
            }

            importCsvContent = file.Content;
            ImportFileName = file.FileName;
            ReplaceCsvHeaders(headers);
            ApplySuggestedMappings(headers);
            WorkspaceMessage = $"Loaded {file.FileName}. Map the columns, then preview.";
        }
        catch (Exception exception) when (IsApiError(exception) || exception is IOException)
        {
            ShowError(exception);
        }
    }

    [RelayCommand]
    public async Task PreviewImportAsync()
    {
        if (!TryCreateImportCommand(out var organizationId, out var command))
        {
            return;
        }

        ResetImportPreview();
        var version = previewVersion;
        try
        {
            var preview = await apiClient!.PreviewCsvImportAsync(organizationId, command);
            if (version != previewVersion || organizationId != SelectedOrganization?.Id)
            {
                return;
            }

            if (preview.SourceAccountId != command.SourceAccountId)
            {
                WorkspaceMessage = "The API did not confirm the source account. Update the API before importing.";
                return;
            }

            ImportPreviewRows.Clear();
            foreach (var row in preview.Rows)
            {
                ImportPreviewRows.Add(row);
            }

            CanImportCsv = preview.ValidCount > 0;
            ImportValidCount = preview.ValidCount;
            ImportErrorCount = preview.ErrorCount;
            ImportSkippedCount = preview.SkippedCount;
            WorkspaceMessage =
                $"Preview ready: {preview.ValidCount} valid, {preview.SkippedCount} skipped, {preview.ErrorCount} errors.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    private void ResetImportPreview()
    {
        previewVersion++;
        CanImportCsv = false;
        ImportPreviewRows.Clear();
        ImportValidCount = ImportErrorCount = ImportSkippedCount = 0;
    }

    partial void OnSelectedImportPostingAccountChanged(AccountSummary? value)
    {
        ResetImportPreview();
        if (value is not null)
        {
            DefaultImportCurrency = value.Currency;
        }
    }

    partial void OnSelectedDateColumnChanged(string? value) => ResetImportPreview();
    partial void OnSelectedDescriptionColumnChanged(string? value) => ResetImportPreview();
    partial void OnSelectedAmountColumnChanged(string? value) => ResetImportPreview();
    partial void OnSelectedDebitColumnChanged(string? value) => ResetImportPreview();
    partial void OnSelectedCreditColumnChanged(string? value) => ResetImportPreview();
    partial void OnSelectedSourceIdColumnChanged(string? value) => ResetImportPreview();
    partial void OnSelectedCurrencyColumnChanged(string? value) => ResetImportPreview();
    partial void OnSelectedBalanceColumnChanged(string? value) => ResetImportPreview();
    partial void OnDefaultImportCurrencyChanged(string value) => ResetImportPreview();

    [RelayCommand(CanExecute = nameof(CanImportCsv))]
    public async Task ImportCsvAsync()
    {
        if (!TryCreateImportCommand(out var organizationId, out var command))
        {
            return;
        }

        if (!CanImportCsv)
        {
            WorkspaceMessage = "Preview the current file and mapping before importing.";
            return;
        }

        CanImportCsv = false;
        try
        {
            var result = await apiClient!.ImportCsvAsync(organizationId, command);
            if (organizationId != SelectedOrganization?.Id)
            {
                return;
            }

            ImportTab = 1;
            WorkspaceMessage =
                $"Import complete: {result.MatchedTransferCount} transfers matched, {result.PendingCount} pending, {result.CategorizedCount} categorized, {result.DuplicateCount} duplicates, {result.SkippedCount} skipped, {result.ErrorCount} errors.";
            if (SelectedImportStatusFilter != "All" && CurrentPage == NavigationPage.Imports)
            {
                SelectedImportStatusFilter = "All";
            }
            else
            {
                await LoadImportedTransactionsAsync();
            }
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    [RelayCommand]
    public async Task LoadImportedTransactionsAsync()
    {
        var organization = SelectedOrganization;
        var loadVersion = Interlocked.Increment(ref importLoadVersion);
        ClearInbox();
        if (apiClient is null || organization is null)
        {
            return;
        }

        try
        {
            var status = string.Equals(
                SelectedImportStatusFilter,
                "All",
                StringComparison.OrdinalIgnoreCase)
                ? null
                : SelectedImportStatusFilter;
            var transactions = await apiClient.ListImportedTransactionsAsync(
                organization.Id,
                status);
            if (loadVersion != importLoadVersion)
            {
                return;
            }

            foreach (var transaction in transactions)
            {
                var row = new ImportInboxItemViewModel(transaction);
                SetImportAccountNames(row);
                row.PropertyChanged += OnInboxRowChanged;
                ImportedTransactions.Add(row);
            }
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            if (loadVersion == importLoadVersion)
            {
                ShowError(exception);
            }
        }
    }

    [RelayCommand]
    public async Task CategorizeSelectedImportsAsync()
    {
        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select an organization first.";
            return;
        }

        if (SelectedImportCategory is null)
        {
            WorkspaceMessage = "Select a category first.";
            return;
        }

        var selectedIds = ImportedTransactions
            .Where(transaction => transaction.IsSelected)
            .Select(transaction => transaction.Id)
            .ToList();
        if (selectedIds.Count == 0)
        {
            WorkspaceMessage = "Select at least one imported transaction.";
            return;
        }

        try
        {
            var category = SelectedImportCategory;
            var result = await apiClient.CategorizeImportedTransactionsAsync(
                SelectedOrganization.Id,
                new CategorizeImportedTransactionsCommand(
                    selectedIds,
                    SelectedImportCategory.Id));
            var similar = result.CategorizedCount - selectedIds.Count;
            WorkspaceMessage = similar > 0
                ? $"Categorized {selectedIds.Count} selected and {similar} similar transactions as {category.Name}."
                : $"Categorized {selectedIds.Count} selected as {category.Name}.";
            await LoadImportedTransactionsAsync();
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    [ObservableProperty]
    private ImportInboxItemViewModel? highlightedImport;

    [RelayCommand]
    public async Task CreateRuleFromSelectedImportAsync()
    {
        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select an organization first.";
            return;
        }

        if (SelectedImportCategory is null)
        {
            WorkspaceMessage = "Select a category for the rule.";
            return;
        }

        var selected = ImportedTransactions
            .Where(transaction => transaction.IsSelected)
            .ToList();
        if (selected.Count == 0 && HighlightedImport is { } highlighted && ImportedTransactions.Contains(highlighted))
        {
            selected.Add(highlighted);
        }
        if (selected.Count != 1)
        {
            WorkspaceMessage = "Select exactly one imported transaction to create a rule.";
            return;
        }

        try
        {
            var organizationId = SelectedOrganization.Id;
            var category = SelectedImportCategory;
            var result = await apiClient.CreateAndApplyRuleAsync(
                organizationId, selected[0].Id, new CreateImportRuleCommand(category.Id));
            if (SelectedOrganization?.Id != organizationId)
            {
                return;
            }

            WorkspaceMessage = result.CategorizedCount == 0
                ? $"Rule saved for {category.Name}. No pending matches."
                : $"Rule saved. Categorized {result.CategorizedCount} as {category.Name}. See Categorized.";
            await LoadImportedTransactionsAsync();
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    private void ClearInbox()
    {
        HighlightedImport = null;
        foreach (var row in ImportedTransactions)
        {
            row.PropertyChanged -= OnInboxRowChanged;
        }

        ImportedTransactions.Clear();
        UpdateInboxSelection();
    }

    private void OnInboxRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ImportInboxItemViewModel.IsSelected))
        {
            UpdateInboxSelection();
        }
    }

    private void UpdateInboxSelection()
    {
        var selected = ImportedTransactions.Where(row => row.IsSelected).ToList();
        var sources = selected.DistinctBy(row => row.Transaction.SourceAccountId).ToList();
        OnPropertyChanged(nameof(ShowMatchTransfer));
        OnPropertyChanged(nameof(ShowUndoTransfer));
        NeedsLegacyAccount = sources.Count == 1 && sources[0].Transaction.SourceAccountId is null;
        if (!NeedsLegacyAccount)
        {
            LegacyPostingAccount = null;
        }

        InboxPostingAccounts = sources.Count == 0 ? "Select transactions"
            : sources.Any(row => row.Transaction.SourceAccountId is null) ? "Select unassigned rows separately"
            : string.Join(", ", sources.Select(row => row.SourceAccountName));
    }

    public bool ShowMatchTransfer => SelectedImportStatusFilter == "Possible Transfers"
        || ImportedTransactions.Any(row => row.IsSelected && row.Transaction.Transfer?.State == "possible");

    public bool ShowUndoTransfer =>
        ImportedTransactions.Any(row => row.IsSelected && row.Transaction.Transfer?.State == "matched");

    [RelayCommand]
    private Task MatchTransferAsync() => ChangeTransferAsync(false);

    [RelayCommand]
    private Task UndoTransferAsync() => ChangeTransferAsync(true);

    private async Task ChangeTransferAsync(bool undo)
    {
        if (apiClient is null || SelectedOrganization is not { } company)
        {
            return;
        }

        var selected = ImportedTransactions.Where(row => row.IsSelected).ToList();
        if (selected.Count == 0)
        {
            WorkspaceMessage = "Check both rows of a possible transfer.";
            return;
        }
        var first = selected[0];
        var peer = first.Transaction.Transfer?.PeerId;
        if (undo)
        {
            if (first.Transaction.Transfer?.State != "matched" || peer is null || selected.Count > 2
                || (selected.Count == 2 && selected[1].Id != peer))
            {
                WorkspaceMessage = "Check one unposted match to undo it. Posted transfers are read-only.";
                return;
            }
        }
        else
        {
            if (selected.Count != 2 || selected.Any(row => row.Transaction.Transfer?.State != "possible"))
            {
                WorkspaceMessage = "Check one possible PayPal transfer and its matching checking row.";
                return;
            }

            peer = selected[1].Id;
        }

        try
        {
            await apiClient.ChangeTransferAsync(company.Id, new ChangeTransferCommand(first.Id, peer.Value, undo));
            if (SelectedOrganization?.Id != company.Id)
            {
                return;
            }
            await LoadImportedTransactionsAsync();
            WorkspaceMessage = undo ? "Match undone. Both rows are pending."
                : "Transfer categorized. Checking duplicate excluded. Review the PayPal row before posting.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    [RelayCommand]
    public async Task PostSelectedImportsAsync()
    {
        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select an organization first.";
            return;
        }

        var selected = ImportedTransactions.Where(row => row.IsSelected).ToList();
        if (selected.Count == 0 || selected.Any(row => row.Status != "categorized"))
        {
            WorkspaceMessage = "Select only categorized transactions to post.";
            return;
        }

        if (selected.Any(row => row.Transaction.SourceAccountId is null) && !NeedsLegacyAccount)
        {
            WorkspaceMessage = "Post unassigned rows separately and choose their posting account.";
            return;
        }

        if (NeedsLegacyAccount && LegacyPostingAccount is null)
        {
            WorkspaceMessage = "Choose a posting account for these unassigned rows.";
            return;
        }

        try
        {
            var result = await apiClient.PostImportedTransactionsAsync(
                SelectedOrganization.Id,
                new PostImportedTransactionsCommand(
                    selected.Select(row => row.Id).ToList(),
                    NeedsLegacyAccount ? LegacyPostingAccount?.Id : null));
            ClearReport();
            ClearLedger();
            await LoadRegisterAsync();
            WorkspaceMessage = $"{result.PostedCount} imported transaction(s) posted.";
            await LoadImportedTransactionsAsync();
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    partial void OnSelectedImportStatusFilterChanged(string value)
    {
        if (CurrentPage == NavigationPage.Imports)
        {
            _ = LoadImportedTransactionsAsync();
        }
    }

    partial void OnImportSourceChanged(string value)
    {
        ResetImportPreview();
        if (CsvHeaders.Count > 1)
        {
            try
            {
                ApplySuggestedMappings(CsvHeaders.Skip(1).ToList());
                WorkspaceMessage = $"{value} profile applied.";
            }
            catch (InvalidOperationException exception)
            {
                SelectedDateColumn = SelectedDescriptionColumn = UnmappedColumn;
                SelectedAmountColumn = SelectedDebitColumn = SelectedCreditColumn = UnmappedColumn;
                SelectedSourceIdColumn = SelectedCurrencyColumn = SelectedBalanceColumn = UnmappedColumn;
                skipBalanceOnlyImportRows = false;
                ShowError(exception);
            }
        }
    }

    private void RefreshImportPostingAccountOptions()
    {
        var selectedId = SelectedImportPostingAccount?.Id;
        ImportPostingAccountOptions.Clear();
        foreach (var account in Accounts.Where(account =>
                     account.IsActive
                     && account.AccountType is "Asset" or "Liability" or "Equity"))
        {
            ImportPostingAccountOptions.Add(account);
        }

        SelectedImportPostingAccount = ImportPostingAccountOptions
            .FirstOrDefault(account => account.Id == selectedId);
    }

    private bool TryCreateImportCommand(
        out Guid organizationId,
        out CsvImportCommand command)
    {
        organizationId = SelectedOrganization?.Id ?? Guid.Empty;
        command = null!;

        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select a company first.";
            return false;
        }

        if (SelectedImportPostingAccount is null)
        {
            WorkspaceMessage = "Select the source account for this CSV.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(importCsvContent) || string.IsNullOrWhiteSpace(ImportFileName))
        {
            WorkspaceMessage = "Choose a CSV file first.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(ImportSource))
        {
            WorkspaceMessage = "Enter an import source name.";
            return false;
        }

        var defaultCurrency = DefaultImportCurrency.Trim().ToUpperInvariant();
        if (defaultCurrency.Length != 3 || defaultCurrency.Any(character => !char.IsAsciiLetter(character)))
        {
            WorkspaceMessage = "Default currency must use a three-letter code.";
            return false;
        }

        var dateColumn = NormalizeOptionalColumn(SelectedDateColumn);
        var descriptionColumn = NormalizeOptionalColumn(SelectedDescriptionColumn);
        if (dateColumn is null || descriptionColumn is null)
        {
            WorkspaceMessage = "Map the date and description columns.";
            return false;
        }

        var amountColumn = NormalizeOptionalColumn(SelectedAmountColumn);
        var debitColumn = NormalizeOptionalColumn(SelectedDebitColumn);
        var creditColumn = NormalizeOptionalColumn(SelectedCreditColumn);
        if (amountColumn is null && debitColumn is null && creditColumn is null)
        {
            WorkspaceMessage = "Map an amount column or debit/credit columns.";
            return false;
        }

        if (amountColumn is not null && (debitColumn is not null || creditColumn is not null))
        {
            WorkspaceMessage = "Use either one amount column or debit/credit columns.";
            return false;
        }

        command = new CsvImportCommand(
            ImportSource.Trim(),
            ImportFileName,
            importCsvContent,
            new CsvColumnMappingCommand(
                dateColumn,
                descriptionColumn,
                amountColumn,
                debitColumn,
                creditColumn,
                NormalizeOptionalColumn(SelectedSourceIdColumn),
                NormalizeOptionalColumn(SelectedCurrencyColumn),
                defaultCurrency,
                NormalizeOptionalColumn(SelectedBalanceColumn),
                skipBalanceOnlyImportRows),
            SelectedImportPostingAccount.Id);
        return true;
    }

    private void ReplaceCsvHeaders(IEnumerable<string> headers)
    {
        CsvHeaders.Clear();
        CsvHeaders.Add(UnmappedColumn);
        foreach (var header in headers)
        {
            CsvHeaders.Add(header);
        }
    }

    private void ApplySuggestedMappings(IReadOnlyList<string> headers)
    {
        var mapping = CsvImportProfiles.Get(ImportSource).CreateMapping(headers);
        SelectedDateColumn = ToSelectedColumn(mapping.DateColumn);
        SelectedDescriptionColumn = ToSelectedColumn(mapping.DescriptionColumn);
        SelectedAmountColumn = mapping.AmountColumn ?? UnmappedColumn;
        SelectedDebitColumn = mapping.DebitColumn ?? UnmappedColumn;
        SelectedCreditColumn = mapping.CreditColumn ?? UnmappedColumn;
        SelectedSourceIdColumn = mapping.SourceTransactionIdColumn ?? UnmappedColumn;
        SelectedCurrencyColumn = mapping.CurrencyColumn ?? UnmappedColumn;
        SelectedBalanceColumn = mapping.BalanceColumn ?? UnmappedColumn;
        skipBalanceOnlyImportRows = mapping.SkipBalanceOnlyRows;
    }

    private static string ToSelectedColumn(string? column)
    {
        return string.IsNullOrWhiteSpace(column) ? UnmappedColumn : column;
    }

    private static string? NormalizeOptionalColumn(string? column)
    {
        return string.IsNullOrWhiteSpace(column) || column == UnmappedColumn ? null : column;
    }

    private void SetImportAccountNames(ImportInboxItemViewModel row)
    {
        row.CategoryName = Accounts.FirstOrDefault(account => account.Id == row.CategoryAccountId)?.Name;
        row.SourceAccountName = row.Transaction.SourceAccountId is Guid id
            ? Accounts.FirstOrDefault(account => account.Id == id)?.Name ?? "Unavailable"
            : "Unassigned";
    }
}
