using Dapper;
using FinancialApp.Core.Categorization;
using FinancialApp.Core.Imports;
using Npgsql;

namespace FinancialApp.Data.Repositories;

public sealed partial class PostgresImportRepository
{
    // Serialize both import orders and manual changes for this company, including an empty inbox.
    internal static Task LockCompanyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid organizationId, CancellationToken token) =>
        connection.ExecuteAsync(new CommandDefinition(
            "SELECT id FROM organizations WHERE id = @organizationId FOR NO KEY UPDATE",
            new { organizationId }, transaction, cancellationToken: token));

    private static async Task<IReadOnlyList<ImportedTransaction>> MatchBatchAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, ImportBatch batch,
        IReadOnlyCollection<ImportedTransaction> added, CancellationToken token)
    {
        var inbox = await ReadInboxAsync(connection, transaction, batch.OrganizationId, token);
        var result = added.ToDictionary(t => t.Id);
        foreach (var row in inbox.Rows.Where(t => t.TransferPeerId != null &&
                     t.Status == ImportedTransactionStatus.Categorized && inbox.Reversed.Contains(t.Id)))
        {
            await WritePairAsync(connection, transaction, row, row.TransferPeerId!.Value, null, true, token);
        }

        foreach (var pair in inbox.Candidates.Where(c => c.Automatic &&
                     (result.ContainsKey(c.PayPal.Id) || result.ContainsKey(c.Bank.Id))))
        {
            await WritePairAsync(connection, transaction, pair.PayPal, pair.Bank.Id, pair.Bank.SourceAccountId, false, token);
            if (result.ContainsKey(pair.PayPal.Id))
            {
                result[pair.PayPal.Id] = pair.PayPal with
                {
                    Status = ImportedTransactionStatus.Categorized, CategoryAccountId = pair.Bank.SourceAccountId,
                    TransferPeerId = pair.Bank.Id
                };
            }
            if (result.ContainsKey(pair.Bank.Id))
            {
                result[pair.Bank.Id] = pair.Bank with
                {
                    Status = ImportedTransactionStatus.Duplicate, TransferPeerId = pair.PayPal.Id
                };
            }
        }

        // Review marks both possible and confirmed transfer candidates before using category history.
        var reviewed = inbox.Review().ToList();
        var assignments = SimilarTransactions.FromHistory(reviewed, batch.Id)
            .ToDictionary(x => x.Key, x => (Category: x.Value, RuleId: (Guid?)null));
        var rules = await PostgresCategorizationRuleRepository.ReadAsync(connection, transaction, batch.OrganizationId, true, token);
        if (rules.Count > 0)
        {
            var currencies = await ReadCurrenciesAsync(connection, transaction, batch.OrganizationId, token);
            var engine = new CategorizationRuleEngine();
            var ordered = rules.OrderBy(r => r.Priority).ThenBy(r => r.Id).ToList();
            foreach (var row in reviewed.Where(t => t.ImportBatchId == batch.Id))
            {
                var match = ordered.FirstOrDefault(r => currencies.TryGetValue(r.TargetAccountId, out var currency)
                    && engine.MatchesPending(row, r, currency));
                if (match != null)
                {
                    assignments[row.Id] = (match.TargetAccountId, match.Id);
                }
            }
        }
        foreach (var group in assignments.GroupBy(item => item.Value))
        {
            var applied = await ApplyPendingAsync(connection, transaction, batch.OrganizationId,
                group.Select(item => item.Key).ToArray(), group.Key.Category, token, group.Key.RuleId);
            foreach (var id in applied)
            {
                result[id] = result[id] with
                {
                    CategoryAccountId = group.Key.Category, MatchedRuleId = group.Key.RuleId,
                    Status = ImportedTransactionStatus.Categorized
                };
            }
        }

        return result.Values.ToList();
    }

    public async Task<bool> ChangeTransferAsync(Guid organizationId, Guid firstId, Guid secondId, bool undo,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockCompanyAsync(connection, transaction, organizationId, cancellationToken);
        var inbox = await ReadInboxAsync(connection, transaction, organizationId, cancellationToken);
        var selected = inbox.Rows.Where(t => t.Id == firstId || t.Id == secondId).ToList();
        if (selected.Count != 2)
        {
            return false;
        }

        if (undo)
        {
            var payment = selected.FirstOrDefault(t => t.Status == ImportedTransactionStatus.Categorized);
            var bank = selected.FirstOrDefault(t => t.Status == ImportedTransactionStatus.Duplicate);
            if (payment == null || bank == null || payment.TransferPeerId != bank.Id || bank.TransferPeerId != payment.Id)
            {
                return false;
            }
            await WritePairAsync(connection, transaction, payment, bank.Id, null, true, cancellationToken);
        }
        else
        {
            var pair = inbox.Candidates.FirstOrDefault(c =>
                (c.PayPal.Id == firstId && c.Bank.Id == secondId) || (c.PayPal.Id == secondId && c.Bank.Id == firstId));
            if (pair == null)
            {
                return false;
            }
            await WritePairAsync(connection, transaction, pair.PayPal, pair.Bank.Id, pair.Bank.SourceAccountId,
                false, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static async Task WritePairAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        ImportedTransaction payment, Guid bankId, Guid? checkingId, bool undo, CancellationToken token)
    {
        const string sql = """
            UPDATE imported_transactions
            SET status = CASE WHEN @undo THEN 'pending' WHEN id = @paymentId THEN 'categorized' ELSE 'duplicate' END,
                transfer_peer_id = CASE WHEN @undo THEN NULL WHEN id = @paymentId THEN @bankId ELSE @paymentId END,
                category_account_id = CASE WHEN id = @paymentId THEN @checkingId::uuid ELSE NULL END,
                auto_match_disabled = @undo, updated_at = now()
            WHERE organization_id = @organizationId AND id IN (@paymentId, @bankId)
              AND ((NOT @undo AND status = 'pending' AND transfer_peer_id IS NULL)
                OR (@undo AND ((id = @paymentId AND status = 'categorized' AND transfer_peer_id = @bankId)
                  OR (id = @bankId AND status = 'duplicate' AND transfer_peer_id = @paymentId))))
            """;
        var count = await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            payment.OrganizationId, paymentId = payment.Id, bankId, checkingId, undo
        }, transaction, cancellationToken: token));
        if (count != 2)
        {
            throw new InvalidOperationException("Transfer changed. Refresh the inbox and review both rows.");
        }
    }
}
