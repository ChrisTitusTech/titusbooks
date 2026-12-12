namespace FinancialApp.Core.Api;

public sealed record CategorizeImportedTransactionsCommand(
    IReadOnlyList<Guid> TransactionIds,
    Guid CategoryAccountId);

public sealed record CreateImportRuleCommand(Guid CategoryAccountId);

public sealed record CategorizeImportedTransactionsResult(int CategorizedCount);
