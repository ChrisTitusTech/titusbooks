using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;

namespace FinancialApp.Desktop.ViewModels;

public sealed record ChartRow(string Name, AccountSummary? Account, int Count = 0)
{
    public bool IsAccount => Account != null;
    public string? Subtype => Account?.AccountSubtype;
    public bool Active => Account?.IsActive == true;
}

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    private string newAccountName = string.Empty;

    [ObservableProperty]
    private string selectedAccountType = "Expense";

    [ObservableProperty]
    private string accountSubtype = string.Empty;

    [ObservableProperty]
    private ChartRow? selectedChartRow;

    public AccountSummary? SelectedAccount => SelectedChartRow?.Account;

    [ObservableProperty]
    private string chartSearch = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChartEmpty))]
    private IReadOnlyList<ChartRow> chartRows = [];

    public bool ChartEmpty => ChartRows.Count == 0;

    partial void OnChartSearchChanged(string value) => RebuildChart(SelectedAccount?.Id);

    private void RebuildChart(Guid? selectedId)
    {
        ChartRows = GroupAccounts(Accounts, ChartSearch?.Trim() ?? "");
        SelectedChartRow = ChartRows.FirstOrDefault(r => r.Account != null && r.Account.Id == selectedId);
    }

    private List<ChartRow> GroupAccounts(IEnumerable<AccountSummary> accounts, string term = "")
    {
        var rows = new List<ChartRow>();
        foreach (var type in AccountTypes)
        {
            var label = type switch
            {
                "Asset" => "Assets",
                "Liability" => "Liabilities",
                "Expense" => "Expenses",
                _ => type
            };
            var group = accounts.Where(a => a.AccountType == type &&
                    (type.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || label.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || a.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || a.AccountSubtype?.Contains(term, StringComparison.OrdinalIgnoreCase) == true))
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(a => a.Id).ToList();
            if (group.Count == 0) continue;

            rows.Add(new ChartRow(label, null, group.Count));
            rows.AddRange(group.Select(a => new ChartRow(a.Name, a)));
        }

        return rows;
    }

    private int accountLoadVersion;

    public ObservableCollection<AccountSummary> Accounts { get; } = [];

    public IReadOnlyList<string> AccountTypes { get; } =
    [
        "Asset",
        "Liability",
        "Equity",
        "Income",
        "Expense"
    ];

    [RelayCommand]
    public async Task LoadAccountsAsync()
    {
        var organization = SelectedOrganization;
        if (organization is null)
        {
            ClearAccountState();
            return;
        }

        await LoadAccountsForOrganizationAsync(organization);
    }

    private async Task LoadAccountsForOrganizationAsync(OrganizationSummary organization)
    {
        if (apiClient is null)
        {
            WorkspaceMessage = "API client is not configured.";
            return;
        }

        var loadVersion = Interlocked.Increment(ref accountLoadVersion);

        try
        {
            var accounts = await apiClient.ListAccountsAsync(organization.Id);
            if (loadVersion != accountLoadVersion)
            {
                return;
            }

            ReplaceAccounts(accounts);
            RebuildChart(SelectedAccount?.Id);
            SelectedRegisterAccount = Accounts.FirstOrDefault(account => account.Id == SelectedRegisterAccount?.Id)
                ?? Accounts.FirstOrDefault(account => account.IsActive && account.AccountType == "Asset")
                ?? Accounts.FirstOrDefault();
            RefreshAccountOptions();
            WorkspaceMessage = "Accounts loaded.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            if (loadVersion == accountLoadVersion)
            {
                ShowError(exception);
            }
        }
    }

    [RelayCommand]
    public async Task SeedDefaultAccountsAsync()
    {
        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select an organization first.";
            return;
        }

        try
        {
            var result = await apiClient.SeedDefaultAccountsAsync(SelectedOrganization.Id);
            WorkspaceMessage = result.CreatedCount == 0
                ? "Default accounts were already present."
                : $"Created {result.CreatedCount} default accounts.";
            await LoadAccountsAsync();
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    [RelayCommand]
    public async Task CreateAccountAsync()
    {
        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select an organization first.";
            return;
        }

        if (string.IsNullOrWhiteSpace(NewAccountName))
        {
            WorkspaceMessage = "Account name is required.";
            return;
        }

        try
        {
            var account = await apiClient.CreateAccountAsync(
                SelectedOrganization.Id,
                new CreateAccountCommand(
                    NewAccountName.Trim(),
                    SelectedAccountType,
                    string.IsNullOrWhiteSpace(AccountSubtype) ? null : AccountSubtype.Trim(),
                    SelectedOrganization.BaseCurrency));
            if (account.OrganizationId != SelectedOrganization?.Id)
            {
                return;
            }

            Accounts.Add(account);
            ChartSearch = "";
            RebuildChart(account.Id);
            SelectedRegisterAccount ??= account;
            RefreshAccountOptions();
            NewAccountName = string.Empty;
            AccountSubtype = string.Empty;
            WorkspaceMessage = "Account created.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    [RelayCommand]
    public async Task RenameSelectedAccountAsync()
    {
        if (apiClient is null || SelectedOrganization is null || SelectedAccount is null)
        {
            WorkspaceMessage = "Select an account first.";
            return;
        }

        if (string.IsNullOrWhiteSpace(NewAccountName))
        {
            WorkspaceMessage = "Enter the new account name.";
            return;
        }

        try
        {
            var updatedAccount = await apiClient.UpdateAccountAsync(
                SelectedOrganization.Id,
                SelectedAccount.Id,
                new UpdateAccountCommand(
                    NewAccountName.Trim(),
                    string.IsNullOrWhiteSpace(AccountSubtype) ? SelectedAccount.AccountSubtype : AccountSubtype.Trim()));

            if (updatedAccount.OrganizationId != SelectedOrganization?.Id)
            {
                return;
            }

            ReplaceAccount(updatedAccount);
            ChartSearch = "";
            RebuildChart(updatedAccount.Id);
            NewAccountName = string.Empty;
            AccountSubtype = string.Empty;
            WorkspaceMessage = "Account updated.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    [RelayCommand]
    public async Task DeactivateSelectedAccountAsync()
    {
        if (apiClient is null || SelectedOrganization is null || SelectedAccount is null)
        {
            WorkspaceMessage = "Select an account first.";
            return;
        }

        try
        {
            var deactivatedAccount = await apiClient.DeactivateAccountAsync(SelectedOrganization.Id, SelectedAccount.Id);
            if (deactivatedAccount.OrganizationId != SelectedOrganization?.Id)
            {
                return;
            }

            ReplaceAccount(deactivatedAccount);
            RebuildChart(deactivatedAccount.Id);
            WorkspaceMessage = "Account deactivated.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            ShowError(exception);
        }
    }

    private void ReplaceAccount(AccountSummary account)
    {
        var existingIndex = Accounts
            .Select((existingAccount, index) => new { existingAccount, index })
            .FirstOrDefault(item => item.existingAccount.Id == account.Id)
            ?.index;

        if (existingIndex is null)
        {
            Accounts.Add(account);
            RefreshAccountOptions();
            return;
        }

        Accounts[existingIndex.Value] = account;
        RefreshAccountOptions();
    }

    private void ReplaceAccounts(IEnumerable<AccountSummary> accounts)
    {
        Accounts.Clear();
        foreach (var account in accounts)
        {
            Accounts.Add(account);
        }
    }

    private void RefreshAccountOptions()
    {
        OnPropertyChanged(nameof(ActiveAccounts));
        RefreshImportCategories();
        foreach (var row in ImportedTransactions)
        {
            SetImportAccountNames(row);
        }

        RefreshTransactionAccountOptions();
        RefreshImportPostingAccountOptions();
        UpdateInboxSelection();
        RefreshReconciliationAccountOptions();
    }

    public IEnumerable<AccountSummary> ActiveAccounts => Accounts.Where(account => account.IsActive);
}
