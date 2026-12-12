using Dapper;
using FinancialApp.Core.Accounting;
using FinancialApp.Data.Database;

namespace FinancialApp.Data.Repositories;

public sealed class PostgresLedgerRepository(DatabaseConnectionFactory factory) : ILedgerRepository
{
    public async Task<IReadOnlyList<LedgerLine>> ReadAsync(
        Guid organizationId, DateOnly? startDate, DateOnly? endDate,
        Guid? accountId, Guid? entryId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT e.id AS EntryId, e.entry_date AS EntryDate, e.memo,
                   a.id AS AccountId, a.name AS AccountName, a.account_type AS AccountType,
                   l.debit, l.credit, e.is_adjustment AS IsAdjustment,
                   e.source_imported_transaction_id AS SourceImportId,
                   e.reverses_id AS ReversesId, r.id AS ReversedById
            FROM journal_entries e
            JOIN journal_lines l ON l.journal_entry_id = e.id
            JOIN accounts a ON a.id = l.account_id AND a.organization_id = e.organization_id
            LEFT JOIN journal_entries r ON r.reverses_id = e.id AND r.organization_id = e.organization_id
            WHERE e.organization_id = @organizationId AND NOT e.is_void
              AND (CAST(@start AS date) IS NULL OR e.entry_date >= @start)
              AND (CAST(@finish AS date) IS NULL OR e.entry_date <= @finish)
              AND (CAST(@accountId AS uuid) IS NULL OR a.id = @accountId)
              AND (CAST(@entryId AS uuid) IS NULL OR e.id = @entryId)
            ORDER BY e.entry_date DESC, e.created_at DESC, e.id, l.debit DESC, l.id
            """;
        await using var connection = await factory.OpenConnectionAsync(cancellationToken);
        var query = new CommandDefinition(sql, new
        {
            organizationId,
            start = startDate?.ToDateTime(TimeOnly.MinValue),
            finish = endDate?.ToDateTime(TimeOnly.MinValue),
            accountId,
            entryId
        }, cancellationToken: cancellationToken);
        return (await connection.QueryAsync<LedgerLine>(query)).AsList();
    }
}
