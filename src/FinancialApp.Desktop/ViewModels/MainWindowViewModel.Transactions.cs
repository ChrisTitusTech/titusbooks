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
    private string selectedTransactionType = "Expense";

    [ObservableProperty]
    private string transactionDate = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [ObservableProperty]
    private string transactionAmount = string.Empty;

    [ObservableProperty]
    private string transactionMemo = string.Empty;

    [ObservableProperty]
    private AccountSummary? selectedFromAccount;

    [ObservableProperty]
    private AccountSummary? selectedToAccount;

    [ObservableProperty]
    private AccountSummary? selectedRegisterAccount;

    private int registerLoadVersion;

    public IReadOnlyList<string> TransactionTypes { get; } =
    [
        "Expense",
        "Income",
        "Transfer"
    ];

    public ObservableCollection<AccountSummary> FromAccountOptions { get; } = [];

    public ObservableCollection<AccountSummary> ToAccountOptions { get; } = [];

    public ObservableCollection<AccountRegisterEntrySummary> RegisterEntries { get; } = [];

    public string FromAccountLabel => SelectedTransactionType switch
    {
        "Income" => "Deposited to",
        "Transfer" => "From account",
        _ => "Paid from"
    };

    public string ToAccountLabel => SelectedTransactionType switch
    {
        "Income" => "Income source",
        "Transfer" => "To account",
        _ => "Expense category"
    };

    public string PostTransactionButtonText => SelectedTransactionType switch
    {
        "Income" => "Record income",
        "Transfer" => "Record transfer",
        _ => "Record expense"
    };

    [RelayCommand]
    public async Task PostManualTransactionAsync()
    {
        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select an organization first.";
            return;
        }

        if (SelectedFromAccount is null || SelectedToAccount is null)
        {
            WorkspaceMessage = "Select both accounts for the transaction.";
            return;
        }

        if (!DateOnly.TryParseExact(TransactionDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var entryDate))
        {
            WorkspaceMessage = "Enter the date as YYYY-MM-DD.";
            return;
        }

        if (!decimal.TryParse(
            TransactionAmount,
            NumberStyles.Currency,
            CultureInfo.CurrentCulture,
            out var amount)
            || amount <= 0)
        {
            WorkspaceMessage = "Enter an amount greater than zero.";
            return;
        }

        try
        {
            var memo = string.IsNullOrWhiteSpace(TransactionMemo) ? null : TransactionMemo.Trim();
            var organizationId = SelectedOrganization.Id;
            var entry = SelectedTransactionType switch
            {
                "Income" => await apiClient.PostIncomeAsync(
                    SelectedOrganization.Id,
                    new PostIncomeCommand(entryDate, SelectedFromAccount.Id, SelectedToAccount.Id, amount, memo)),
                "Transfer" => await apiClient.PostTransferAsync(
                    SelectedOrganization.Id,
                    new PostTransferCommand(entryDate, SelectedFromAccount.Id, SelectedToAccount.Id, amount, memo)),
                _ => await apiClient.PostExpenseAsync(
                    SelectedOrganization.Id,
                    new PostExpenseCommand(entryDate, SelectedFromAccount.Id, SelectedToAccount.Id, amount, memo))
            };

            if (organizationId != SelectedOrganization?.Id)
            {
                return;
            }

            ClearReport();
            ClearLedger();
            TransactionAmount = string.Empty;
            TransactionMemo = string.Empty;
            WorkspaceMessage = $"Transaction posted. Journal entry {entry.Id}.";
            await LoadRegisterAsync();
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    [RelayCommand]
    public async Task LoadRegisterAsync()
    {
        var loadVersion = Interlocked.Increment(ref registerLoadVersion);
        if (apiClient is null || SelectedOrganization is null || SelectedRegisterAccount is null)
        {
            RegisterEntries.Clear();
            OnPropertyChanged(nameof(RecentEntries));
            return;
        }

        try
        {
            RegisterEntries.Clear();
            OnPropertyChanged(nameof(RecentEntries));
            var entries = await apiClient.ListRegisterAsync(SelectedOrganization.Id, SelectedRegisterAccount.Id);

            if (loadVersion != registerLoadVersion)
            {
                return;
            }

            foreach (var entry in entries)
            {
                RegisterEntries.Add(entry);
            }

            OnPropertyChanged(nameof(RecentEntries));
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            if (loadVersion == registerLoadVersion)
            {
                ShowError(exception);
            }
        }
    }

    partial void OnSelectedTransactionTypeChanged(string value)
    {
        OnPropertyChanged(nameof(FromAccountLabel));
        OnPropertyChanged(nameof(ToAccountLabel));
        OnPropertyChanged(nameof(PostTransactionButtonText));
        RefreshTransactionAccountOptions();
    }

    partial void OnSelectedRegisterAccountChanged(AccountSummary? value)
    {
        _ = LoadRegisterAsync();
    }

    private void RefreshTransactionAccountOptions()
    {
        FromAccountOptions.Clear();
        ToAccountOptions.Clear();

        var fromAccounts = Accounts.Where(IsFromAccountOption).ToList();
        var toAccounts = Accounts.Where(IsToAccountOption).ToList();

        foreach (var account in fromAccounts)
        {
            FromAccountOptions.Add(account);
        }

        foreach (var account in toAccounts)
        {
            ToAccountOptions.Add(account);
        }

        if (SelectedFromAccount is null || !fromAccounts.Any(account => account.Id == SelectedFromAccount.Id))
        {
            SelectedFromAccount = fromAccounts.FirstOrDefault();
        }

        if (SelectedToAccount is null || SelectedToAccount.Id == SelectedFromAccount?.Id
            || !toAccounts.Any(account => account.Id == SelectedToAccount.Id))
        {
            SelectedToAccount = toAccounts.FirstOrDefault(account => account.Id != SelectedFromAccount?.Id);
        }
    }

    private bool IsFromAccountOption(AccountSummary account)
    {
        return account.IsActive && SelectedTransactionType switch
        {
            "Income" => account.AccountType == "Asset",
            "Transfer" => IsBalanceSheetAccount(account),
            _ => account.AccountType is "Asset" or "Liability"
        };
    }

    private bool IsToAccountOption(AccountSummary account)
    {
        return account.IsActive && SelectedTransactionType switch
        {
            "Income" => account.AccountType == "Income",
            "Transfer" => IsBalanceSheetAccount(account),
            _ => account.AccountType == "Expense"
        };
    }

    private static bool IsBalanceSheetAccount(AccountSummary account)
    {
        return account.AccountType is "Asset" or "Liability" or "Equity";
    }
}
