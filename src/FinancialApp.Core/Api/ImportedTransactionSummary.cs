using FinancialApp.Core.Imports;

namespace FinancialApp.Core.Api;

public sealed record ImportedTransactionSummary(
    Guid Id,
    Guid? ImportBatchId,
    string Source,
    string? SourceType,
    string? SourceStatus,
    string Kind,
    DateOnly PostedDate,
    string Description,
    decimal Amount,
    decimal? Balance,
    decimal? GrossAmount,
    decimal? FeeAmount,
    decimal? NetAmount,
    string Currency,
    string Status,
    Guid? CategoryAccountId,
    Guid? MatchedRuleId,
    Guid? SourceAccountId = null,
    TransferReview? Transfer = null);

public sealed record BankTransferCommand(Guid TransactionId, Guid? OtherAccountId, Guid? PeerId);

public sealed record ChangeTransferCommand(Guid FirstId, Guid SecondId, bool Undo);
