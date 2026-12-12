-- Run on a migrated test database as the migration owner.
BEGIN;
DO $$
DECLARE
    company uuid := gen_random_uuid();
    entry uuid := gen_random_uuid();
BEGIN
    INSERT INTO organizations(id, name) VALUES(company, 'Period test');
    PERFORM change_period(company, NULL, '2026-01-31', 'Test close');
    BEGIN
        INSERT INTO journal_entries(id, organization_id, entry_date) VALUES(entry, company, '2026-01-31');
        RAISE EXCEPTION 'Closed-period posting succeeded';
    EXCEPTION WHEN SQLSTATE 'TB001' THEN NULL;
    END;
    INSERT INTO journal_entries(id, organization_id, entry_date) VALUES(entry, company, '2026-02-01');
    BEGIN
        UPDATE journal_entries SET entry_date = '2026-01-31' WHERE id = entry;
        RAISE EXCEPTION 'Backdating succeeded';
    EXCEPTION WHEN SQLSTATE 'TB001' THEN NULL;
    END;
    PERFORM change_period(company, '2026-01-31', NULL, 'Test reopening');
    UPDATE journal_entries SET entry_date = '2026-01-31' WHERE id = entry;
    IF (SELECT count(*) FROM period_history WHERE organization_id = company AND changed_by = session_user) <> 2 THEN
        RAISE EXCEPTION 'Missing period history';
    END IF;
END;
$$;
ROLLBACK;
