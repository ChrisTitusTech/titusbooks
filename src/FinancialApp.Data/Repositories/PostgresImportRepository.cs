using FinancialApp.Core.Categorization;
using Dapper;
using Npgsql;
using FinancialApp.Core.Imports;
using FinancialApp.Data.Database;

namespace FinancialApp.Data.Repositories;

public sealed partial class PostgresImportRepository : IImportRepository
{
    private readonly DatabaseConnectionFactory connectionFactory;

    public PostgresImportRepository(DatabaseConnectionFactory connectionFactory)
    {
        this.connectionFactory = connectionFactory;
    }

    public async Task<IReadOnlySet<string>> FindExistingFingerprintsAsync(
        Guid organizationId,
        Guid? sourceAccountId,
        IReadOnlyCollection<string> fingerprints,
        CancellationToken cancellationToken = default)
    {
        if (fingerprints.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        const string sql = """
            SELECT fingerprint
            FROM imported_transactions
            WHERE organization_id = @OrganizationId
              AND (source_account_id = @SourceAccountId OR source_account_id IS NULL)
              AND fingerprint = ANY(@Fingerprints)
            """;

        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        var command = new CommandDefinition(
            sql,
            new
            {
                OrganizationId = organizationId,
                SourceAccountId = sourceAccountId,
                Fingerprints = fingerprints.ToArray()
            },
            cancellationToken: cancellationToken);
        var existing = await connection.QueryAsync<string>(command);

        return existing.ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<ImportedTransaction>> AddBatchAsync(
        ImportBatch batch,
        IReadOnlyCollection<ImportedTransaction> transactions,
        CancellationToken cancellationToken = default)
    {
        const string insertBatchSql = """
            INSERT INTO import_batches (
                id,
                organization_id,
                source,
                file_name,
                file_hash,
                imported_at,
                raw_metadata
            )
            VALUES (
                @Id,
                @OrganizationId,
                @Source,
                @FileName,
                @FileHash,
                @ImportedAt,
                CAST(@RawMetadataJson AS jsonb)
            )
            """;

        const string insertTransactionSql = """
            INSERT INTO imported_transactions (
                id,
                organization_id,
                import_batch_id,
                source_account_id,
                source,
                source_transaction_id,
                reference_transaction_id,
                source_type,
                source_status,
                posted_date,
                posted_time,
                source_time_zone,
                description,
                raw_description,
                amount,
                balance,
                gross_amount,
                fee_amount,
                net_amount,
                transaction_kind,
                currency,
                status,
                category_account_id,
                matched_rule_id,
                fingerprint,
                raw_payload
            )
            VALUES (
                @Id,
                @OrganizationId,
                @ImportBatchId,
                @SourceAccountId,
                @Source,
                @SourceTransactionId,
                @ReferenceTransactionId,
                @SourceType,
                @SourceStatus,
                @PostedDate,
                @PostedTime,
                @SourceTimeZone,
                @Description,
                @RawDescription,
                @Amount,
                @Balance,
                @GrossAmount,
                @FeeAmount,
                @NetAmount,
                @TransactionKind,
                @Currency,
                @Status,
                @CategoryAccountId,
                @MatchedRuleId,
                @Fingerprint,
                CAST(@RawPayloadJson AS jsonb)
            )
            """;

        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await LockCompanyAsync(connection, transaction, batch.OrganizationId, cancellationToken);
            var batchCommand = new CommandDefinition(
                insertBatchSql,
                new
                {
                    batch.Id,
                    batch.OrganizationId,
                    batch.Source,
                    batch.FileName,
                    batch.FileHash,
                    batch.ImportedAt,
                    batch.RawMetadataJson
                },
                transaction,
                cancellationToken: cancellationToken);
            await connection.ExecuteAsync(batchCommand);

            foreach (var importedTransaction in transactions)
            {
                var transactionCommand = new CommandDefinition(
                    insertTransactionSql,
                    new
                    {
                        importedTransaction.Id,
                        importedTransaction.OrganizationId,
                        importedTransaction.ImportBatchId,
                        importedTransaction.SourceAccountId,
                        importedTransaction.Source,
                        importedTransaction.SourceTransactionId,
                        importedTransaction.ReferenceTransactionId,
                        importedTransaction.SourceType,
                        importedTransaction.SourceStatus,
                        PostedDate = importedTransaction.PostedDate.ToDateTime(TimeOnly.MinValue),
                        PostedTime = importedTransaction.PostedTime?.ToTimeSpan(),
                        importedTransaction.SourceTimeZone,
                        importedTransaction.Description,
                        importedTransaction.RawDescription,
                        importedTransaction.Amount,
                        importedTransaction.Balance,
                        importedTransaction.GrossAmount,
                        importedTransaction.FeeAmount,
                        importedTransaction.NetAmount,
                        TransactionKind = ImportedTransactionKindNames.ToStorageValue(
                            importedTransaction.Kind),
                        importedTransaction.Currency,
                        Status = importedTransaction.Status.ToString().ToLowerInvariant(),
                        importedTransaction.CategoryAccountId,
                        importedTransaction.MatchedRuleId,
                        importedTransaction.Fingerprint,
                        importedTransaction.RawPayloadJson
                    },
                    transaction,
                    cancellationToken: cancellationToken);
                await connection.ExecuteAsync(transactionCommand);
            }

            var saved = await MatchBatchAsync(connection, transaction, batch, transactions, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return saved;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<ImportedTransaction>> ListTransactionsAsync(
        Guid organizationId,
        ImportedTransactionStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        var inbox = await ReadInboxAsync(connection, null, organizationId, cancellationToken);
        return inbox.Review().Where(t => status == null || t.Status == status).ToList();
    }

    private static async Task<TransferInbox> ReadInboxAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, Guid organizationId, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                id,
                organization_id AS OrganizationId,
                import_batch_id AS ImportBatchId,
                source_account_id AS SourceAccountId,
                source,
                source_transaction_id AS SourceTransactionId,
                reference_transaction_id AS ReferenceTransactionId,
                source_type AS SourceType,
                source_status AS SourceStatus,
                posted_date AS PostedDate,
                posted_time AS PostedTime,
                source_time_zone AS SourceTimeZone,
                description,
                raw_description AS RawDescription,
                amount,
                balance,
                gross_amount AS GrossAmount,
                fee_amount AS FeeAmount,
                net_amount AS NetAmount,
                transaction_kind AS TransactionKind,
                currency,
                status,
                category_account_id AS CategoryAccountId,
                matched_rule_id AS MatchedRuleId,
                fingerprint,

                transfer_peer_id AS TransferPeerId,
                auto_match_disabled AS AutoMatchDisabled,
                CASE WHEN source = 'Shopify Payments' THEN raw_payload::text END AS RawPayloadJson
            FROM imported_transactions
            WHERE organization_id = @OrganizationId
            ORDER BY posted_date DESC, created_at DESC, id
            """;

        var parameters = new { OrganizationId = organizationId };
        var rows = await connection.QueryAsync<ImportedTransactionRow>(new CommandDefinition(
            sql, parameters, transaction, cancellationToken: cancellationToken));
        const string accountsSql = """
            SELECT id, name, account_subtype AS Subtype FROM accounts
            WHERE organization_id = @OrganizationId AND is_active AND account_type = 'Asset'
            """;
        var accounts = (await connection.QueryAsync<SourceAccount>(new CommandDefinition(
            accountsSql, parameters, transaction, cancellationToken: cancellationToken))).ToList();
        return new TransferInbox(rows.Select(row => row.ToImportedTransaction()).ToList(),
            accounts.Where(a => a.Is("Checking")).Select(a => a.Id).ToHashSet(),
            accounts.Where(a => a.Is("PayPal") || a.Is("PayPal Balance")).Select(a => a.Id).ToHashSet());
    }

    private sealed record SourceAccount(Guid Id, string Name, string? Subtype)
    {
        public bool Is(string role) => string.Equals(Subtype, role, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Name, role, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<int> CategorizeTransactionsAsync(
        Guid organizationId,
        IReadOnlyCollection<Guid> transactionIds,
        Guid categoryAccountId,
        CancellationToken cancellationToken = default)
    {
        if (transactionIds.Count == 0)
        {
            return 0;
        }

        const string updateSql = """
            UPDATE imported_transactions
            SET
                category_account_id = @CategoryAccountId,
                matched_rule_id = NULL,
                status = 'categorized',
                updated_at = now()
            WHERE organization_id = @OrganizationId
              AND id = ANY(@TransactionIds)
              AND source_account_id IS DISTINCT FROM @CategoryAccountId
              AND transfer_peer_id IS NULL
              AND status IN ('pending', 'categorized')
            """;

        var distinctIds = transactionIds.Distinct().ToArray();
        await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockCompanyAsync(connection, transaction, organizationId, cancellationToken);
        var inbox = await ReadInboxAsync(connection, transaction, organizationId, cancellationToken);
        var extra = SimilarTransactions.PendingMatches(inbox.Review().ToList(), distinctIds.ToHashSet());
        var parameters = new
        {
            OrganizationId = organizationId,
            TransactionIds = distinctIds,
            CategoryAccountId = categoryAccountId
        };
        var updated = await connection.ExecuteAsync(new CommandDefinition(
            updateSql,
            parameters,
            transaction,
            cancellationToken: cancellationToken));
        if (updated != distinctIds.Length)
        {
            await transaction.RollbackAsync(cancellationToken);
            return 0;
        }
        if (extra.Length > 0)
        {
            var applied = await ApplyPendingAsync(connection, transaction, organizationId, extra, categoryAccountId, cancellationToken);
            updated += applied.Count();
        }
        await transaction.CommitAsync(cancellationToken);
        return updated;
    }

    private static Task<IEnumerable<Guid>> ApplyPendingAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid organizationId, Guid[] transactionIds, Guid categoryAccountId, CancellationToken token, Guid? ruleId = null)
    {
        const string sql = """
            UPDATE imported_transactions t
            SET category_account_id = @categoryAccountId, matched_rule_id = @ruleId, status = 'categorized', updated_at = now()
            FROM accounts a
            WHERE t.organization_id = @organizationId AND t.id = ANY(@transactionIds)
              AND t.status = 'pending' AND t.category_account_id IS NULL AND t.matched_rule_id IS NULL
              AND t.transfer_peer_id IS NULL AND NOT t.auto_match_disabled
              AND a.organization_id = t.organization_id AND a.id = @categoryAccountId AND a.is_active
              AND a.currency = t.currency AND a.id <> t.source_account_id
            RETURNING t.id
            """;
        return connection.QueryAsync<Guid>(new CommandDefinition(sql, new { organizationId, transactionIds, categoryAccountId, ruleId },
            transaction, cancellationToken: token));
    }

    private sealed record ImportedTransactionRow(
        Guid Id,
        Guid OrganizationId,
        Guid? ImportBatchId,
        Guid? SourceAccountId,
        string Source,
        string? SourceTransactionId,
        string? ReferenceTransactionId,
        string? SourceType,
        string? SourceStatus,
        DateOnly PostedDate,
        TimeOnly? PostedTime,
        string? SourceTimeZone,
        string Description,
        string? RawDescription,
        decimal Amount,
        decimal? Balance,
        decimal? GrossAmount,
        decimal? FeeAmount,
        decimal? NetAmount,
        string TransactionKind,
        string Currency,
        string Status,
        Guid? CategoryAccountId,
        Guid? MatchedRuleId,
        string Fingerprint,
        Guid? TransferPeerId,
        bool AutoMatchDisabled,
        string? RawPayloadJson)
    {
        public ImportedTransaction ToImportedTransaction()
        {
            return new ImportedTransaction
            {
                Id = Id,
                OrganizationId = OrganizationId,
                ImportBatchId = ImportBatchId,
                SourceAccountId = SourceAccountId,
                Source = Source,
                SourceTransactionId = SourceTransactionId,
                ReferenceTransactionId = ReferenceTransactionId,
                SourceType = SourceType,
                SourceStatus = SourceStatus,
                PostedDate = PostedDate,
                PostedTime = PostedTime,
                SourceTimeZone = SourceTimeZone,
                Description = Description,
                RawDescription = RawDescription,
                Amount = Amount,
                Balance = Balance,
                GrossAmount = GrossAmount,
                FeeAmount = FeeAmount,
                NetAmount = NetAmount,
                Kind = ImportedTransactionKindNames.Parse(TransactionKind),
                Currency = Currency,
                Status = Enum.Parse<ImportedTransactionStatus>(Status, ignoreCase: true),
                CategoryAccountId = CategoryAccountId,
                MatchedRuleId = MatchedRuleId,
                Fingerprint = Fingerprint,
                TransferPeerId = TransferPeerId,
                AutoMatchDisabled = AutoMatchDisabled,
                RawPayloadJson = RawPayloadJson
            };
        }
    }
}
