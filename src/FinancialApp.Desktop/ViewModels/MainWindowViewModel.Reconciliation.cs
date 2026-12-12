using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;
using FinancialApp.Desktop.Services;
using FinancialApp.Importers;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    private AccountSummary? selectedReconciliationAccount;

    [ObservableProperty]
    private string reconciliationStatementEndDate = DateOnly.FromDateTime(DateTime.Today)
        .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [ObservableProperty]
    private string reconciliationStatementEndBalance = string.Empty;

    [ObservableProperty]
    private decimal reconciliationClearedBalance;

    [ObservableProperty]
    private decimal reconciliationDifference;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCompleteReconciliation))]
    private bool hasReconciliationPreview;

    public bool CanCompleteReconciliation => HasReconciliationPreview && ReconciliationDifference == 0;

    private int reconciliationLoadVersion;

    public ObservableCollection<AccountSummary> ReconciliationAccountOptions { get; } = [];

    public ObservableCollection<ReconciliationTransactionItemViewModel> ReconciliationTransactions { get; } = [];

    [RelayCommand]
    public async Task LoadReconciliationAsync()
    {
        InvalidateReconciliation();
        var loadVersion = reconciliationLoadVersion;
        if (!TryCreateReconciliationCommand(out var organizationId, out var accountId, out var command))
        {
            return;
        }

        try
        {
            var preview = await apiClient!.PreviewReconciliationAsync(
                organizationId,
                accountId,
                command);
            if (loadVersion != reconciliationLoadVersion)
            {
                return;
            }

            DisplayReconciliation(preview);
            WorkspaceMessage = preview.Difference == 0
                ? "Reconciliation is balanced and ready to complete."
                : $"Reconciliation difference: {preview.Difference:N2} {SelectedReconciliationAccount?.Currency}.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            if (loadVersion == reconciliationLoadVersion)
            {
                ShowError(exception);
            }
        }
    }

    [RelayCommand]
    public async Task CompleteReconciliationAsync()
    {
        if (!CanCompleteReconciliation
            || !TryCreateReconciliationCommand(out var organizationId, out var accountId, out var command))
        {
            return;
        }

        try
        {
            var version = reconciliationLoadVersion;
            var completed = await apiClient!.CompleteReconciliationAsync(
                organizationId,
                accountId,
                command);
            if (version != reconciliationLoadVersion)
            {
                return;
            }

            DisplayReconciliation(completed);
            HasReconciliationPreview = false;
            WorkspaceMessage = "Reconciliation completed.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    partial void OnSelectedReconciliationAccountChanged(AccountSummary? value)
    {
        ResetReconciliation();
        if (CurrentPage == NavigationPage.Reconciliation && value is not null
            && !string.IsNullOrWhiteSpace(ReconciliationStatementEndBalance))
        {
            _ = LoadReconciliationAsync();
        }
    }

    private bool TryCreateReconciliationCommand(
        out Guid organizationId,
        out Guid accountId,
        out ReconciliationCommand command)
    {
        organizationId = SelectedOrganization?.Id ?? Guid.Empty;
        accountId = SelectedReconciliationAccount?.Id ?? Guid.Empty;
        command = null!;

        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select an organization first.";
            return false;
        }

        if (SelectedReconciliationAccount is null)
        {
            WorkspaceMessage = "Select an account to reconcile.";
            return false;
        }

        if (!DateOnly.TryParseExact(
            ReconciliationStatementEndDate,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var statementEndDate))
        {
            WorkspaceMessage = "Enter the statement ending date as YYYY-MM-DD.";
            return false;
        }

        if (!decimal.TryParse(
            ReconciliationStatementEndBalance,
            NumberStyles.Currency,
            CultureInfo.CurrentCulture,
            out var statementEndBalance))
        {
            WorkspaceMessage = "Enter a valid statement ending balance.";
            return false;
        }

        command = new ReconciliationCommand(
            statementEndDate,
            statementEndBalance,
            ReconciliationTransactions
                .Where(transaction => transaction.CanChange && transaction.IsCleared)
                .Select(transaction => transaction.JournalLineId)
                .ToList());
        return true;
    }

    partial void OnReconciliationStatementEndDateChanged(string value) => ResetReconciliation();

    partial void OnReconciliationStatementEndBalanceChanged(string value) => InvalidateReconciliation();

    private void ResetReconciliation()
    {
        ReconciliationTransactions.Clear();
        InvalidateReconciliation();
    }

    private void InvalidateReconciliation()
    {
        Interlocked.Increment(ref reconciliationLoadVersion);
        HasReconciliationPreview = false;
        ReconciliationClearedBalance = 0;
        ReconciliationDifference = 0;
    }

    private void DisplayReconciliation(ReconciliationPreviewSummary preview)
    {
        var selectedIds = ReconciliationTransactions
            .Where(transaction => transaction.CanChange && transaction.IsCleared)
            .Select(transaction => transaction.JournalLineId)
            .ToHashSet();

        ReconciliationTransactions.Clear();
        foreach (var transaction in preview.Transactions)
        {
            var item = new ReconciliationTransactionItemViewModel(transaction);
            if (item.CanChange && selectedIds.Contains(item.JournalLineId))
            {
                item.IsCleared = true;
            }

            item.PropertyChanged += (_, _) =>
            {
                InvalidateReconciliation();
                WorkspaceMessage = "Selection changed. Calculate to update the difference.";
            };
            ReconciliationTransactions.Add(item);
        }

        ReconciliationClearedBalance = preview.ClearedBalance;
        ReconciliationDifference = preview.Difference;
        HasReconciliationPreview = true;
    }

    private void RefreshReconciliationAccountOptions()
    {
        var selectedId = SelectedReconciliationAccount?.Id;
        ReconciliationAccountOptions.Clear();
        foreach (var account in Accounts.Where(account =>
                     account.IsActive
                     && account.AccountType is "Asset" or "Liability" or "Equity"))
        {
            ReconciliationAccountOptions.Add(account);
        }

        SelectedReconciliationAccount = ReconciliationAccountOptions
            .FirstOrDefault(account => account.Id == selectedId)
            ?? ReconciliationAccountOptions.FirstOrDefault();
    }
}
