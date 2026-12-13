using CommunityToolkit.Mvvm.ComponentModel;
using FinancialApp.Core.Api;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    // This picker action never becomes an account or a saved categorization rule.
    private static readonly AccountSummary BankTransferChoice =
        new(Guid.Empty, Guid.Empty, "Bank transfer", "Transfer", null, "", true);

    [ObservableProperty] private IReadOnlyList<ChartRow> importCategories = [];

    public ChartRow? SelectedCategoryRow
    {
        get => SelectedImportCategory == null ? null :
            ImportCategories.FirstOrDefault(row => row.Account?.Id == SelectedImportCategory.Id);
        set => SelectedImportCategory = value?.Account;
    }

    private void RefreshImportCategories()
    {
        var selectedId = SelectedImportCategory?.Id;
        var categories = ActiveAccounts.Where(a => a.AccountType != "Asset" ||
            (!IsTransferAccount(a.Name) && !IsTransferAccount(a.AccountSubtype)));
        ImportCategories = [new ChartRow(BankTransferChoice.Name, BankTransferChoice), .. GroupAccounts(categories)];
        SelectedImportCategory = ImportCategories.FirstOrDefault(row => row.Account?.Id == selectedId)?.Account;
    }

    private static bool IsTransferAccount(string? value) =>
        value?.Trim().ToUpperInvariant() is "CHECKING" or "PAYPAL" or "PAYPAL BALANCE" or "SHOPIFY BALANCE";

    public bool IsBankTransfer => SelectedImportCategory == BankTransferChoice;

    [ObservableProperty] private AccountSummary? otherTransferAccount;
    [ObservableProperty] private IReadOnlyList<AccountSummary> transferAccounts = [];
    [ObservableProperty] private bool showOtherAccount;
    [ObservableProperty] private string categorizeLabel = "Categorize + similar";

    partial void OnSelectedImportCategoryChanged(AccountSummary? value)
    {
        OnPropertyChanged(nameof(SelectedCategoryRow));
        OnPropertyChanged(nameof(IsBankTransfer));
        ResetInboxNotice();
        UpdateInboxSelection();
    }

    private void UpdateBankTransferOptions(List<ImportInboxItemViewModel> selected)
    {
        ShowOtherAccount = IsBankTransfer && selected.Count != 2;
        CategorizeLabel = !IsBankTransfer ? "Categorize + similar" : ShowOtherAccount ? "Set transfer" : "Match transfer";
        OtherTransferAccount = null;
        if (!IsBankTransfer) return;
        var row = selected.Count == 1 ? selected[0].Transaction : null;
        TransferAccounts = row == null ? [] : ActiveAccounts.Where(a => a.AccountType == "Asset"
            && a.Id != row.SourceAccountId && a.Currency == row.Currency).ToList();
        SelectionHint = selected.Count switch
        {
            1 => "Choose the other account. If both sides were imported, check both rows instead.",
            2 => "Verify both sides. One transfer will be ready to post and the duplicate will be excluded.",
            _ => "Check one row and choose the other account, or check both sides of one transfer."
        };
    }

    private async Task StageBankTransferAsync(TitusBooksApiClient client, Guid companyId, List<Guid> ids)
    {
        if (ids.Count is < 1 or > 2 || (ids.Count == 1 && OtherTransferAccount == null))
        {
            NotifyInbox("Check one row and choose the other account, or check both sides of one transfer.", true);
            return;
        }
        var command = ids.Count == 2 ? new BankTransferCommand(ids[0], null, ids[1])
            : new BankTransferCommand(ids[0], OtherTransferAccount!.Id, null);
        await client.StageBankTransferAsync(companyId, command);
        if (SelectedOrganization?.Id != companyId) return;
        SelectedImportCategory = null;
        NotifyInbox(ids.Count == 2
            ? "Bank transfer matched. Duplicate excluded. Post once in Ready to post."
            : "Bank transfer categorized. Review in Ready to post. Leave the opposite entry unposted.");
        await ReloadInboxAsync();
    }
}
