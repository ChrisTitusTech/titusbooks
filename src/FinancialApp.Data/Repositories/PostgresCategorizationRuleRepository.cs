using Dapper;
using Npgsql;
using FinancialApp.Core.Categorization;
using FinancialApp.Data.Database;

namespace FinancialApp.Data.Repositories;

public sealed class PostgresCategorizationRuleRepository : ICategorizationRuleRepository
{
    private readonly DatabaseConnectionFactory connectionFactory;

    public PostgresCategorizationRuleRepository(DatabaseConnectionFactory connectionFactory)
    {
        this.connectionFactory = connectionFactory;
    }

    public async Task AddAsync(
        CategorizationRule rule,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            INSERT INTO categorization_rules (
                id,
                organization_id,
                name,
                match_field,
                match_operator,
                match_value,
                target_account_id,
                priority,
                is_active
            )
            VALUES (
                @Id,
                @OrganizationId,
                @Name,
                @MatchField,
                @MatchOperator,
                @MatchValue,
                @TargetAccountId,
                @Priority,
                @IsActive
            )
            """;

        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                rule.Id,
                rule.OrganizationId,
                rule.Name,
                rule.MatchField,
                MatchOperator = CategorizationRuleOperatorNames.ToStorageValue(rule.MatchOperator),
                rule.MatchValue,
                rule.TargetAccountId,
                rule.Priority,
                rule.IsActive
            },
            cancellationToken: cancellationToken));
    }

    public Task<IReadOnlyList<CategorizationRule>> ListAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        return ListAsync(organizationId, activeOnly: false, cancellationToken);
    }

    public Task<IReadOnlyList<CategorizationRule>> ListActiveAsync(
        Guid organizationId,
        CancellationToken cancellationToken = default)
    {
        return ListAsync(organizationId, activeOnly: true, cancellationToken);
    }

    private async Task<IReadOnlyList<CategorizationRule>> ListAsync(
        Guid organizationId,
        bool activeOnly,
        CancellationToken cancellationToken)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        return await ReadAsync(connection, null, organizationId, activeOnly, cancellationToken);
    }

    internal static async Task<IReadOnlyList<CategorizationRule>> ReadAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, Guid organizationId, bool activeOnly, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                id,
                organization_id AS OrganizationId,
                name,
                match_field AS MatchField,
                match_operator AS MatchOperator,
                match_value AS MatchValue,
                target_account_id AS TargetAccountId,
                priority,
                is_active AS IsActive
            FROM categorization_rules
            WHERE organization_id = @OrganizationId
              AND (@ActiveOnly = FALSE OR is_active = TRUE)
            ORDER BY priority, name, id
            """;

        var rows = await connection.QueryAsync<CategorizationRuleRow>(new CommandDefinition(
            sql,
            new { OrganizationId = organizationId, ActiveOnly = activeOnly }, transaction,
            cancellationToken: cancellationToken));

        return rows.Select(row => row.ToRule()).ToList();
    }

    public async Task<bool> UpdateAsync(CategorizationRule original, CategorizationRule updated, CancellationToken token)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await PostgresImportRepository.LockCompanyAsync(connection, transaction, original.OrganizationId, token);
        var current = await ReadAsync(connection, transaction, original.OrganizationId, false, token);
        if (!current.Contains(original) || (updated.IsActive && updated.MatchField == SimilarTransactions.RuleField
            && current.Any(r => r.Id != original.Id && r.IsActive && r.MatchField == updated.MatchField
                && r.MatchValue == updated.MatchValue)))
        {
            return false;
        }

        const string sql = """
            UPDATE categorization_rules SET name = @Name, match_field = @MatchField,
                match_operator = @op, match_value = @MatchValue, target_account_id = @TargetAccountId,
                priority = @Priority, is_active = @IsActive, updated_at = now()
            WHERE organization_id = @OrganizationId AND id = @Id
            """;
        var count = await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            updated.Name, updated.MatchField, op = CategorizationRuleOperatorNames.ToStorageValue(updated.MatchOperator),
            updated.MatchValue, updated.TargetAccountId, updated.Priority, updated.IsActive, original.OrganizationId, original.Id
        }, transaction, cancellationToken: token));
        await transaction.CommitAsync(token);
        return count == 1;
    }

    public async Task<bool> DeleteAsync(Guid organizationId, Guid ruleId, CancellationToken token)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await PostgresImportRepository.LockCompanyAsync(connection, transaction, organizationId, token);
        const string sql = """
            DELETE FROM categorization_rules WHERE organization_id = @organizationId AND id = @ruleId
                AND NOT EXISTS (SELECT 1 FROM imported_transactions WHERE matched_rule_id = @ruleId)
            """;
        var count = await connection.ExecuteAsync(new CommandDefinition(sql, new { organizationId, ruleId },
            transaction, cancellationToken: token));
        await transaction.CommitAsync(token);
        return count == 1;
    }

    private sealed record CategorizationRuleRow(
        Guid Id,
        Guid OrganizationId,
        string Name,
        string MatchField,
        string MatchOperator,
        string MatchValue,
        Guid TargetAccountId,
        int Priority,
        bool IsActive)
    {
        public CategorizationRule ToRule()
        {
            if (!CategorizationRuleOperatorNames.TryParse(MatchOperator, out var matchOperator))
            {
                throw new InvalidOperationException(
                    $"Unknown categorization rule operator '{MatchOperator}'.");
            }

            return new CategorizationRule
            {
                Id = Id,
                OrganizationId = OrganizationId,
                Name = Name,
                MatchField = MatchField,
                MatchOperator = matchOperator,
                MatchValue = MatchValue,
                TargetAccountId = TargetAccountId,
                Priority = Priority,
                IsActive = IsActive
            };
        }
    }
}
