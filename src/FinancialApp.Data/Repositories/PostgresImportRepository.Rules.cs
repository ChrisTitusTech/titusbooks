using Dapper;
using FinancialApp.Core.Categorization;
using FinancialApp.Core.Imports;
using Npgsql;

namespace FinancialApp.Data.Repositories;

public sealed partial class PostgresImportRepository
{
    private sealed record InboxRule(Guid Id, string Value, Guid Category);

    // Scoped rules run after transfer review, unlike generic CSV field rules.
    private static async Task<Dictionary<string, InboxRule>> ReadInboxRulesAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, Guid organizationId, CancellationToken token)
    {
        const string sql = """
            SELECT id, match_value AS Value, target_account_id AS Category
            FROM categorization_rules
            WHERE organization_id = @organizationId AND match_field = @field AND is_active
            """;
        var rules = await connection.QueryAsync<InboxRule>(new CommandDefinition(sql,
            new { organizationId, field = SimilarTransactions.RuleField }, transaction, cancellationToken: token));
        return rules.ToDictionary(r => r.Value);
    }

    public async Task<int> CreateAndApplyRuleAsync(Guid organizationId, Guid transactionId, Guid categoryAccountId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockCompanyAsync(connection, transaction, organizationId, cancellationToken);
        var inbox = await ReadInboxAsync(connection, transaction, organizationId, cancellationToken);
        var rows = inbox.Review().ToList();
        var seed = rows.SingleOrDefault(t => t.Id == transactionId);
        if (seed is null || !(seed.Status == ImportedTransactionStatus.Pending && seed.CategoryAccountId == null
            || seed.Status == ImportedTransactionStatus.Categorized && seed.CategoryAccountId == categoryAccountId))
        {
            throw new ArgumentException("Choose a pending row or one already categorized under the selected category.");
        }

        var value = SimilarTransactions.RuleValue(seed with { MatchedRuleId = null })
            ?? throw new ArgumentException("This row cannot safely identify a merchant. Review it individually.");
        const string validate = """
            SELECT id FROM accounts WHERE organization_id = @organizationId AND id = @categoryAccountId
                AND is_active AND currency = @currency AND id <> @sourceAccountId FOR SHARE
            """;
        if (await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(validate,
            new { organizationId, categoryAccountId, seed.Currency, seed.SourceAccountId },
            transaction, cancellationToken: cancellationToken)) is null)
        {
            throw new ArgumentException("Choose a different active account with the same currency as the transaction.");
        }

        var rules = await ReadInboxRulesAsync(connection, transaction, organizationId, cancellationToken);
        if (!rules.TryGetValue(value, out var rule))
        {
            rule = new(Guid.NewGuid(), value, categoryAccountId);
            const string insert = """
                INSERT INTO categorization_rules
                    (id, organization_id, name, match_field, match_operator, match_value, target_account_id)
                VALUES (@id, @organizationId, @name, @field, 'equals', @value, @categoryAccountId)
                """;
            await connection.ExecuteAsync(new CommandDefinition(insert,
                new { rule.Id, organizationId, name = $"Match {seed.Description}", field = SimilarTransactions.RuleField,
                    value, categoryAccountId }, transaction, cancellationToken: cancellationToken));
        }
        else if (rule.Category != categoryAccountId)
        {
            throw new ArgumentException("An active rule already assigns this merchant to another category.");
        }

        var ids = rows.Where(t => SimilarTransactions.PendingRuleValue(t) == value).Select(t => t.Id).ToArray();
        var applied = await ApplyPendingAsync(connection, transaction, organizationId, ids,
            categoryAccountId, cancellationToken, rule.Id);
        if (applied.Count() != ids.Length)
        {
            throw new ArgumentException("The inbox changed. Refresh and try again.");
        }

        await transaction.CommitAsync(cancellationToken);
        return ids.Length;
    }
}
