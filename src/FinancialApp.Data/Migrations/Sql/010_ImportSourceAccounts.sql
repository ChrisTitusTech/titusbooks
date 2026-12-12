-- Older imports have no reliable source account. Keep those rows unassigned.
ALTER TABLE accounts ADD CONSTRAINT uq_accounts_organization_id_id UNIQUE (organization_id, id);
ALTER TABLE imported_transactions
    ADD COLUMN source_account_id uuid,
    ADD CONSTRAINT fk_import_source_account FOREIGN KEY (organization_id, source_account_id)
        REFERENCES accounts (organization_id, id),
    DROP CONSTRAINT imported_transactions_organization_id_source_fingerprint_key;

DROP INDEX ux_imported_transactions_organization_fingerprint;
CREATE UNIQUE INDEX ux_imported_transactions_account_fingerprint
    ON imported_transactions (organization_id, source_account_id, fingerprint);
CREATE UNIQUE INDEX ux_imported_transactions_legacy_fingerprint
    ON imported_transactions (organization_id, fingerprint) WHERE source_account_id IS NULL;
