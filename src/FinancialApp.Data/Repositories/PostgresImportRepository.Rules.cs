using Dapper;
using FinancialApp.Core.Categorization;
using FinancialApp.Core.Imports;
using Npgsql;

namespace FinancialApp.Data.Repositories;

public sealed partial class PostgresImportRepository
{
    private sealed record AccountCurrency(Guid Id, string Currency);

    private static async Task<Dictionary<Guid, string>> ReadCurrenciesAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, Guid organizationId, CancellationToken token)
    {
        const string sql = "SELECT id, currency FROM accounts WHERE organization_id = @organizationId AND is_active";
        var rows = await connection.QueryAsync<AccountCurrency>(new CommandDefinition(sql, new { organizationId },
            transaction, cancellationToken: token));
        return rows.ToDictionary(a => a.Id, a => a.Currency);
    }

    public async Task<int> ApplyRuleAsync(CategorizationRule rule, Guid[] ids, CancellationToken token)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        var organizationId = rule.OrganizationId;
        await LockCompanyAsync(connection, transaction, organizationId, token);
        var rules = await PostgresCategorizationRuleRepository.ReadAsync(connection, transaction, organizationId, true, token);
        var currencies = await ReadCurrenciesAsync(connection, transaction, organizationId, token);
        if (!rules.Contains(rule) || !currencies.TryGetValue(rule.TargetAccountId, out var currency))
        {
            return 0;
        }

        var inbox = await ReadInboxAsync(connection, transaction, organizationId, token);
        var engine = new CategorizationRuleEngine();
        var matches = inbox.Review().Where(t => engine.MatchesPending(t, rule, currency)).Select(t => t.Id).ToHashSet();
        if (ids.Length == 0 || !matches.SetEquals(ids))
        {
            return 0;
        }

        var applied = await ApplyPendingAsync(connection, transaction, organizationId, ids, rule.TargetAccountId, token, rule.Id);
        if (applied.Count() != matches.Count)
        {
            return 0;
        }
        await transaction.CommitAsync(token);
        return matches.Count;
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

        var rules = await PostgresCategorizationRuleRepository.ReadAsync(connection, transaction, organizationId, true, cancellationToken);
        var rule = rules.SingleOrDefault(r => r.MatchField == SimilarTransactions.RuleField && r.MatchValue == value);
        var ruleId = rule?.Id ?? Guid.NewGuid();
        if (rule is null)
        {
            const string insert = """
                INSERT INTO categorization_rules
                    (id, organization_id, name, match_field, match_operator, match_value, target_account_id)
                VALUES (@id, @organizationId, @name, @field, 'equals', @value, @categoryAccountId)
                """;
            await connection.ExecuteAsync(new CommandDefinition(insert,
                new { id = ruleId, organizationId, name = $"Match {seed.Description}", field = SimilarTransactions.RuleField,
                    value, categoryAccountId }, transaction, cancellationToken: cancellationToken));
        }
        else if (rule.TargetAccountId != categoryAccountId)
        {
            throw new ArgumentException("An active rule already assigns this merchant to another category.");
        }

        var ids = rows.Where(t => SimilarTransactions.PendingRuleValue(t) == value).Select(t => t.Id).ToArray();
        var applied = await ApplyPendingAsync(connection, transaction, organizationId, ids,
            categoryAccountId, cancellationToken, ruleId);
        if (applied.Count() != ids.Length)
        {
            throw new ArgumentException("The inbox changed. Refresh and try again.");
        }

        await transaction.CommitAsync(cancellationToken);
        return ids.Length;
    }
}
