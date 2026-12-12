using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMoreFilters), nameof(IsPostedView))]
    private int inboxTab;

    [ObservableProperty]
    private string moreFilter = "Matched Transfers";

    public bool ShowMoreFilters => InboxTab == 3;
    public bool IsPostedView => InboxTab == 2;
    public string SelectedImportStatusFilter => InboxTab switch
    {
        1 => "Categorized",
        2 => "Posted",
        3 => MoreFilter,
        _ => "Pending"
    };

    public IReadOnlyList<string> MoreFilters { get; } =
        ["Matched Transfers", "Possible Transfers", "Refunds and Reversals", "Ignored", "Duplicate", "All"];

    partial void OnInboxTabChanged(int value) => ChangeInboxView();

    partial void OnMoreFilterChanged(string value)
    {
        if (ShowMoreFilters) ChangeInboxView();
    }

    private void ChangeInboxView()
    {
        ResetInboxNotice();
        if (CurrentPage == NavigationPage.Imports && SelectedOrganization != null)
            _ = LoadImportedTransactionsAsync();
    }

    [ObservableProperty] private bool? allChecked = false;
    [ObservableProperty] private bool canSelectAll;
    [ObservableProperty] private bool canPostSelected;
    [ObservableProperty] private string postLabel = "Post selected (0)";
    [ObservableProperty] private bool inboxError;
    [ObservableProperty] private bool inboxSuccess;
    [ObservableProperty] private bool postingImports;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasInboxNotice))]
    private string inboxNotice = "";
    public bool HasInboxNotice => InboxNotice.Length > 0;
    [ObservableProperty] private string selectionHint = "";
    [ObservableProperty] private string emptyInboxMessage = "";
    private bool selectingAll;

    private void ResetInboxNotice()
    {
        InboxError = InboxSuccess = false;
        InboxNotice = "";
    }

    private void NotifyInbox(string message, bool error = false)
    {
        InboxError = error;
        InboxSuccess = !error;
        InboxNotice = WorkspaceMessage = message;
    }

    private void ShowInboxError(Exception exception)
    {
        ShowError(exception);
        NotifyInbox(WorkspaceMessage, true);
    }

    [RelayCommand]
    private void ToggleAllImports()
    {
        var check = AllChecked != true;
        selectingAll = true;
        try
        {
            foreach (var row in ImportedTransactions.Where(row => row.CanSelect)) row.IsSelected = check;
        }
        finally
        {
            selectingAll = false;
            ResetInboxNotice();
            UpdateInboxSelection();
        }
    }

    partial void OnLegacyPostingAccountChanged(AccountSummary? value)
    {
        if (NeedsLegacyAccount)
        {
            ResetInboxNotice();
            UpdateInboxSelection();
        }
    }

    private void UpdatePostingSelection(int checkedCount, List<ImportInboxItemViewModel> ready)
    {
        var selectable = ImportedTransactions.Count(row => row.CanSelect);
        CanSelectAll = selectable > 0;
        AllChecked = checkedCount == 0 ? false : checkedCount == selectable ? true : null;
        var unassigned = ready.Count(row => row.Transaction.SourceAccountId == null);
        var mixed = unassigned > 0 && unassigned < ready.Count;
        CanPostSelected = ready.Count > 0 && !mixed && (unassigned == 0 || LegacyPostingAccount != null);
        PostLabel = $"Post selected ({(CanPostSelected ? ready.Count : 0)})";
        SelectionHint = checkedCount switch
        {
            0 => InboxTab switch
            {
                0 => "Check rows, choose a category, then review them in Ready to post.",
                1 => "Check the boxes beside the transactions you want to post.",
                2 => "Posted transactions are read-only.",
                _ => "Check rows to review. Only categorized rows can be posted."
            },
            _ when mixed => "Post unassigned rows separately from rows with a saved posting account.",
            _ when unassigned > 0 && LegacyPostingAccount == null => "Choose a posting account for unassigned rows.",
            _ when ready.Count == 0 => $"{checkedCount} checked. Categorize pending rows before posting.",
            _ when ready.Count < checkedCount => $"{ready.Count} ready. Posting will skip {checkedCount - ready.Count}.",
            _ => $"{ready.Count} checked and ready to post."
        };
    }

    [RelayCommand]
    public async Task PostSelectedImportsAsync()
    {
        if (PostingImports || apiClient is null || SelectedOrganization is not { } company) return;
        if (!CanPostSelected)
        {
            NotifyInbox(SelectionHint, true);
            return;
        }

        var checkedRows = ImportedTransactions.Where(row => row.IsSelected).ToList();
        var ids = checkedRows.Where(row => row.IsReady).Select(row => row.Id).ToList();
        var skipped = checkedRows.Count - ids.Count;
        PostingImports = true;
        ResetInboxNotice();
        InboxNotice = $"Posting {ids.Count}...";
        try
        {
            var result = await apiClient.PostImportedTransactionsAsync(company.Id,
                new PostImportedTransactionsCommand(ids, NeedsLegacyAccount ? LegacyPostingAccount?.Id : null));
            if (SelectedOrganization?.Id != company.Id) return;

            ClearReport();
            ClearLedger();
            var message = result.PostedCount == 1 ? "Posted 1 transaction." : $"Posted {result.PostedCount} transactions.";
            if (skipped > 0) message += $" Skipped {skipped}.";
            NotifyInbox(message + " View them in Posted.");
            await ReloadInboxAsync();
            if (SelectedOrganization?.Id != company.Id) return;
            if (InboxError) NotifyInbox(message + " Inbox refresh failed. Refresh before retrying.", true);
            await LoadRegisterAsync();
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            if (SelectedOrganization?.Id != company.Id) return;
            ShowError(exception);
            NotifyInbox($"Posting could not be confirmed. {WorkspaceMessage} Check Posted before retrying.", true);
        }
        finally
        {
            PostingImports = false;
        }
    }
}
