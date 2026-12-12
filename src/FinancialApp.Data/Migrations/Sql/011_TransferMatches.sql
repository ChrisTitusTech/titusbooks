ALTER TABLE imported_transactions
    ADD COLUMN transfer_peer_id uuid,
    ADD COLUMN auto_match_disabled boolean NOT NULL DEFAULT false,
    ADD CONSTRAINT uq_import_company_row UNIQUE (organization_id, id),
    ADD CONSTRAINT fk_import_transfer_peer FOREIGN KEY (organization_id, transfer_peer_id)
        REFERENCES imported_transactions (organization_id, id),
    ADD CONSTRAINT ck_transfer_other_row CHECK (transfer_peer_id <> id),
    ADD CONSTRAINT uq_transfer_peer UNIQUE (organization_id, transfer_peer_id);
