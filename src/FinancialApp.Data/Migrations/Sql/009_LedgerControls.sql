ALTER TABLE journal_entries
    ADD COLUMN is_adjustment boolean NOT NULL DEFAULT false,
    ADD COLUMN reverses_id uuid REFERENCES journal_entries(id),
    ADD CONSTRAINT one_reversal UNIQUE (reverses_id),
    ADD CHECK (reverses_id IS NULL OR (is_adjustment AND reverses_id <> id));

ALTER TABLE organizations ADD COLUMN closed_through date;

CREATE TABLE period_history (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    organization_id uuid NOT NULL REFERENCES organizations(id),
    old_date date,
    new_date date,
    changed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    changed_by text NOT NULL DEFAULT session_user,
    reason text NOT NULL CHECK (length(btrim(reason)) > 0)
);
CREATE INDEX period_history_company ON period_history(organization_id, changed_at);

-- The expected date prevents a stale operator command from reopening another close.
CREATE FUNCTION change_period(company uuid, expected date, cutoff date, explanation text)
RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    UPDATE organizations SET closed_through = cutoff, updated_at = now()
    WHERE id = company AND closed_through IS NOT DISTINCT FROM expected
      AND closed_through IS DISTINCT FROM cutoff;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Check the organization and current closing date.';
    END IF;
    INSERT INTO period_history(organization_id, old_date, new_date, reason)
    VALUES (company, expected, cutoff, explanation);
END;
$$;
REVOKE EXECUTE ON FUNCTION change_period(uuid, date, date, text) FROM PUBLIC;

-- Serialize posting with period changes, including bulk import writes.
CREATE FUNCTION check_open_period(company uuid, posted date) RETURNS void LANGUAGE plpgsql AS $$
DECLARE cutoff date;
BEGIN
    SELECT closed_through INTO cutoff FROM organizations WHERE id = company FOR SHARE;
    IF posted <= cutoff THEN
        RAISE EXCEPTION 'Accounting period is closed.' USING ERRCODE = 'TB001';
    END IF;
END;
$$;

CREATE FUNCTION protect_closed_entry() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP <> 'INSERT' THEN
        PERFORM check_open_period(OLD.organization_id, OLD.entry_date);
    END IF;
    IF TG_OP <> 'DELETE' THEN
        PERFORM check_open_period(NEW.organization_id, NEW.entry_date);
        RETURN NEW;
    END IF;
    RETURN OLD;
END;
$$;
CREATE TRIGGER closed_entry BEFORE INSERT OR UPDATE OR DELETE ON journal_entries
FOR EACH ROW EXECUTE FUNCTION protect_closed_entry();

CREATE FUNCTION protect_closed_line() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    -- Reconciliation metadata remains editable under the existing reconciliation guard.
    IF TG_OP <> 'INSERT' THEN
        PERFORM check_open_period(organization_id, entry_date)
        FROM journal_entries WHERE id = OLD.journal_entry_id;
    END IF;
    IF TG_OP <> 'DELETE' THEN
        PERFORM check_open_period(organization_id, entry_date)
        FROM journal_entries WHERE id = NEW.journal_entry_id;
        RETURN NEW;
    END IF;
    RETURN OLD;
END;
$$;
CREATE TRIGGER closed_line BEFORE INSERT OR DELETE OR UPDATE OF
    id, journal_entry_id, account_id, debit, credit, memo ON journal_lines
FOR EACH ROW EXECUTE FUNCTION protect_closed_line();
