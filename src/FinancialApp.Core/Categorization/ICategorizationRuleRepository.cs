namespace FinancialApp.Core.Categorization;

public interface ICategorizationRuleRepository
{
    Task<bool> UpdateAsync(CategorizationRule original, CategorizationRule updated, CancellationToken token);
    Task<bool> DeleteAsync(Guid organizationId, Guid ruleId, CancellationToken token);

    Task AddAsync(
        CategorizationRule rule,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CategorizationRule>> ListAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CategorizationRule>> ListActiveAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default);
}
