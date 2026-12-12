using CommunityToolkit.Mvvm.ComponentModel;
using FinancialApp.Core.Api;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class ImportInboxItemViewModel : ObservableObject
{
    public ImportInboxItemViewModel(ImportedTransactionSummary transaction)
    {
        Transaction = transaction;
    }

    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    private string? categoryName;

    [ObservableProperty]
    private string? sourceAccountName;

    public ImportedTransactionSummary Transaction { get; }

    public Guid Id => Transaction.Id;

    public DateOnly PostedDate => Transaction.PostedDate;

    public string Description => Transaction.Description;

    public string? TransferDetail => Transaction.Transfer?.Detail;

    public bool HasTransferDetail => Transaction.Transfer != null;

    public bool IsPendingFunding => !HasTransferDetail && Status == "pending" && Transaction.Kind == "transfer"
        && string.Equals(Transaction.SourceStatus, "Pending", StringComparison.OrdinalIgnoreCase);

    public decimal Amount => Transaction.Amount;

    public string Status => Transaction.Status;

    public bool IsReady => Status == "categorized" && CategoryAccountId != null;

    public bool CanSelect => Status is "pending" or "categorized"
        || (Status == "duplicate" && Transaction.Transfer?.State == "matched");

    public string StatusLabel => IsReady ? "Ready" : Status;

    public Guid? CategoryAccountId => Transaction.CategoryAccountId;
}
