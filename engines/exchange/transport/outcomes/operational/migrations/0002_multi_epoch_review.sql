-- M06.12c.6 / M06.13.2: explicit transaction, isolated review or fresh local test provisioning.
-- No production deployment. Stop all engine/backend/M07 writers.
DO $$ BEGIN
    IF current_database() <> 'quantdesk_test' OR COALESCE(current_setting('quantdesk.multi_epoch_review',true),'') NOT IN ('rollback-test','local-test-provision') THEN
        RAISE EXCEPTION 'Multi-epoch review requires explicit isolated rollback test or local test provisioning';
    END IF;
    IF NOT pg_try_advisory_xact_lock(6061204::bigint) OR NOT pg_try_advisory_xact_lock(6061203::bigint) THEN
        RAISE EXCEPTION 'Operational host or flow still owns lease' USING ERRCODE='23514';
    END IF;
    IF current_setting('quantdesk.multi_epoch_review',true) = 'local-test-provision' THEN
        LOCK TABLE qd_exchange_v4.journal_binding, qd_exchange_v4.commands, public.equity_order_reservations IN SHARE ROW EXCLUSIVE MODE;
        IF EXISTS (SELECT 1 FROM qd_exchange_v4.journal_binding) OR EXISTS (SELECT 1 FROM qd_exchange_v4.commands) OR EXISTS (SELECT 1 FROM public.equity_order_reservations WHERE status='Active') THEN
            RAISE EXCEPTION 'Local provisioning requires empty registry and no active reservations' USING ERRCODE='23514';
        END IF;
    END IF;
    IF NOT EXISTS (SELECT 1 FROM qd_exchange_v4.schema_version WHERE singleton AND version=1) THEN
        RAISE EXCEPTION 'Expected schema version 1';
    END IF;
END $$;
LOCK TABLE qd_exchange_v4.journal_binding, qd_exchange_v4.commands, qd_exchange_v4.schema_version IN ACCESS EXCLUSIVE MODE;
-- Existing UNIQUE(journal_epoch) is retained: commands keep their original FK.
-- singleton now means active (true), retired (false); at most one true row.
ALTER TABLE qd_exchange_v4.journal_binding
    DROP CONSTRAINT journal_binding_pkey,
    DROP CONSTRAINT journal_binding_singleton_check,
    ALTER COLUMN singleton SET NOT NULL,
    ADD PRIMARY KEY (journal_epoch),
    ADD COLUMN retired_at timestamptz,
    ADD COLUMN archive_sha256 text,
    ADD CONSTRAINT epoch_retirement_metadata CHECK (
        (singleton AND retired_at IS NULL AND archive_sha256 IS NULL) OR
        (NOT singleton AND retired_at IS NOT NULL AND archive_sha256 IS NOT NULL
          AND archive_sha256 ~ '^[0-9a-f]{64}$' AND last_command_sequence=observed_head));
CREATE UNIQUE INDEX one_active_epoch ON qd_exchange_v4.journal_binding(singleton) WHERE singleton;
ALTER TABLE qd_exchange_v4.schema_version DROP CONSTRAINT schema_version_version_check;
UPDATE qd_exchange_v4.schema_version SET version=2 WHERE singleton;
ALTER TABLE qd_exchange_v4.schema_version ADD CONSTRAINT schema_version_version_check CHECK (version=2);

-- DB proof only. Caller separately verifies offline archive hash/replay, receipt equality,
-- no open orders, authenticated new engine status, and stops every writer.
CREATE FUNCTION qd_exchange_v4.assert_retirement_ready(p_epoch uuid,p_head bigint)
RETURNS void LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE b qd_exchange_v4.journal_binding%ROWTYPE;
BEGIN
    SELECT * INTO b FROM qd_exchange_v4.journal_binding WHERE singleton AND journal_epoch=p_epoch;
    IF NOT FOUND OR p_head IS NULL OR p_head NOT BETWEEN 0 AND 2048 OR b.observed_head<>p_head OR b.last_command_sequence<>p_head THEN
        RAISE EXCEPTION 'Retirement requires matching fully reconciled head' USING ERRCODE='23514';
    END IF;
    IF (SELECT count(*) FROM qd_exchange_v4.commands WHERE journal_epoch=p_epoch)<>p_head OR EXISTS (
        SELECT 1 FROM qd_exchange_v4.commands WHERE journal_epoch=p_epoch AND
          (phase NOT IN ('accepted','rejected') OR decision_sequence IS NULL OR decision_sequence NOT BETWEEN 1 AND p_head)) THEN
        RAISE EXCEPTION 'Retirement requires complete terminal decisions' USING ERRCODE='23514';
    END IF;
    -- Conservative: every submission must have its real M07 reservation in a terminal state.
    IF EXISTS (SELECT 1 FROM qd_exchange_v4.commands c LEFT JOIN public.equity_order_reservations r ON r.order_id=c.order_id
        WHERE c.journal_epoch=p_epoch AND c.kind='submit' AND (r.order_id IS NULL OR r.status NOT IN ('Filled','Released') OR r.status IS NULL)) THEN
        RAISE EXCEPTION 'Retirement requires terminal reservation for every submission' USING ERRCODE='23514';
    END IF;
    IF EXISTS (SELECT 1 FROM public.equity_order_reservations WHERE status='Active') THEN
        RAISE EXCEPTION 'Retirement blocked by active financial reservations' USING ERRCODE='23514';
    END IF;
END $$;

CREATE OR REPLACE FUNCTION qd_exchange_v4.guard_binding() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
    IF TG_OP='DELETE' THEN RAISE EXCEPTION 'Journal epochs cannot be deleted' USING ERRCODE='23514'; END IF;
    IF TG_OP='INSERT' THEN
        IF NOT NEW.singleton OR NEW.observed_head<>0 OR NEW.last_command_sequence<>0 THEN
            RAISE EXCEPTION 'New epoch requires active empty journal' USING ERRCODE='23514';
        END IF;
        RETURN NEW;
    END IF;
    IF NOT OLD.singleton THEN RAISE EXCEPTION 'Retired epoch is immutable' USING ERRCODE='23514'; END IF;
    IF NOT NEW.singleton THEN
        IF ROW(NEW.journal_epoch,NEW.bound_at,NEW.observed_head,NEW.last_command_sequence) IS DISTINCT FROM
           ROW(OLD.journal_epoch,OLD.bound_at,OLD.observed_head,OLD.last_command_sequence) THEN
            RAISE EXCEPTION 'Retirement cannot change identity or checkpoint' USING ERRCODE='23514';
        END IF;
        PERFORM qd_exchange_v4.assert_retirement_ready(OLD.journal_epoch,OLD.observed_head);
        RETURN NEW;
    END IF;
    IF NEW.journal_epoch <> OLD.journal_epoch OR NEW.bound_at <> OLD.bound_at
        OR NEW.observed_head < OLD.observed_head OR NEW.last_command_sequence < OLD.last_command_sequence
        OR NEW.last_command_sequence - OLD.last_command_sequence > 1 THEN
        RAISE EXCEPTION 'Journal identity or cursor regression/skip' USING ERRCODE='23514';
    END IF;
    IF NEW.last_command_sequence <> OLD.last_command_sequence AND NOT EXISTS (
        SELECT 1 FROM qd_exchange_v4.commands WHERE journal_epoch = NEW.journal_epoch
          AND decision_sequence = NEW.last_command_sequence AND phase IN ('accepted','rejected')
    ) THEN RAISE EXCEPTION 'Checkpoint requires recorded decision' USING ERRCODE='23514'; END IF;
    RETURN NEW;
END $$;

CREATE FUNCTION qd_exchange_v4.guard_active_epoch_command() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
    -- Lock the binding row so a competing retirement cannot change it while a command is written.
    PERFORM 1 FROM qd_exchange_v4.journal_binding WHERE journal_epoch=NEW.journal_epoch AND singleton FOR SHARE;
    IF NOT FOUND THEN RAISE EXCEPTION 'Commands require active journal epoch' USING ERRCODE='23514'; END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER active_epoch_guard BEFORE INSERT OR UPDATE ON qd_exchange_v4.commands
    FOR EACH ROW EXECUTE FUNCTION qd_exchange_v4.guard_active_epoch_command();
CREATE FUNCTION qd_exchange_v4.reject_truncate() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN RAISE EXCEPTION 'Durable exchange history cannot be truncated' USING ERRCODE='23514'; END $$;
CREATE TRIGGER no_binding_truncate BEFORE TRUNCATE ON qd_exchange_v4.journal_binding FOR EACH STATEMENT EXECUTE FUNCTION qd_exchange_v4.reject_truncate();
CREATE TRIGGER no_command_truncate BEFORE TRUNCATE ON qd_exchange_v4.commands FOR EACH STATEMENT EXECUTE FUNCTION qd_exchange_v4.reject_truncate();

CREATE FUNCTION qd_exchange_v4.bind_initial_epoch(p_epoch uuid, p_format integer, p_healthy boolean, p_head bigint)
RETURNS void LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
    IF p_epoch IS NULL OR p_format IS DISTINCT FROM 4 OR p_healthy IS DISTINCT FROM true OR p_head IS DISTINCT FROM 0::bigint THEN
        RAISE EXCEPTION 'Provisioning requires healthy empty V4 journal' USING ERRCODE='23514';
    END IF;
    LOCK TABLE qd_exchange_v4.journal_binding IN SHARE ROW EXCLUSIVE MODE;
    IF EXISTS (SELECT 1 FROM qd_exchange_v4.journal_binding) THEN
        RAISE EXCEPTION 'Initial binding requires empty registry' USING ERRCODE='23514';
    END IF;
    INSERT INTO qd_exchange_v4.journal_binding(journal_epoch) VALUES (p_epoch);
END $$;

-- Persist the highest authenticated engine watermark ever observed. This is
-- a fence, NOT proof the journal is intact or the financial effects are applied.
CREATE FUNCTION qd_exchange_v4.observe_epoch(p_epoch uuid, p_format integer, p_healthy boolean, p_head bigint)
RETURNS bigint LANGUAGE plpgsql SET search_path = pg_catalog AS $$
DECLARE b qd_exchange_v4.journal_binding%ROWTYPE;
BEGIN
    SELECT * INTO b FROM qd_exchange_v4.journal_binding WHERE singleton FOR UPDATE;
    IF NOT FOUND OR p_epoch IS DISTINCT FROM b.journal_epoch OR p_format IS DISTINCT FROM 4
       OR p_healthy IS DISTINCT FROM true OR p_head IS NULL OR p_head < b.observed_head THEN
        RAISE EXCEPTION 'Engine not ready: missing binding, epoch/format mismatch, unhealthy or regressed head' USING ERRCODE='23514';
    END IF;
    UPDATE qd_exchange_v4.journal_binding SET observed_head=p_head WHERE singleton;
    RETURN b.last_command_sequence;
END $$;

-- Trusted consumer must call AFTER all M07 effects durably commit; a retry
-- after effects commit but before cursor commit must replay the same decision.
CREATE FUNCTION qd_exchange_v4.advance_epoch_checkpoint(p_epoch uuid, p_previous bigint, p_next bigint)
RETURNS void LANGUAGE plpgsql SET search_path = pg_catalog AS $$
DECLARE b qd_exchange_v4.journal_binding%ROWTYPE;
BEGIN
    SELECT * INTO b FROM qd_exchange_v4.journal_binding WHERE singleton FOR UPDATE;
    IF NOT FOUND OR p_epoch IS DISTINCT FROM b.journal_epoch OR p_previous IS DISTINCT FROM b.last_command_sequence
       OR p_next IS NULL OR p_next <= b.last_command_sequence OR p_next - b.last_command_sequence <> 1
       OR p_next > b.observed_head THEN RAISE EXCEPTION 'Checkpoint compare-and-swap or sequence failed' USING ERRCODE='23514'; END IF;
    UPDATE qd_exchange_v4.journal_binding SET last_command_sequence=p_next WHERE singleton;
END $$;

-- Deliberately fence the existing schema-v1 C# flow; no compatibility alias.
CREATE OR REPLACE FUNCTION qd_exchange_v4.bind_empty_journal(p_epoch uuid,p_format integer,p_healthy boolean,p_head bigint)
RETURNS void LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN RAISE EXCEPTION 'Schema v2 requires reviewed operational client upgrade' USING ERRCODE='23514'; END $$;
CREATE OR REPLACE FUNCTION qd_exchange_v4.observe_engine(p_epoch uuid,p_format integer,p_healthy boolean,p_head bigint)
RETURNS bigint LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN RAISE EXCEPTION 'Schema v2 requires reviewed operational client upgrade' USING ERRCODE='23514'; END $$;
CREATE OR REPLACE FUNCTION qd_exchange_v4.advance_checkpoint(p_epoch uuid,p_previous bigint,p_next bigint)
RETURNS void LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN RAISE EXCEPTION 'Schema v2 requires reviewed operational client upgrade' USING ERRCODE='23514'; END $$;

-- Owner/maintenance-only candidate. All input evidence is supplied by a trusted offline
-- operator; SQL cannot independently attest to file integrity, replay or RPC status.
-- Caller owns the transaction. Any error rolls back both retirement and activation.
CREATE FUNCTION qd_exchange_v4.retire_and_activate_epoch(
    p_old_epoch uuid,p_old_head bigint,p_old_open_orders bigint,p_archive_sha256 text,
    p_new_epoch uuid,p_new_format integer,p_new_healthy boolean,p_new_head bigint)
RETURNS void LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
    IF current_database()<>'quantdesk_test' THEN RAISE EXCEPTION 'Test database required'; END IF;
    IF NOT pg_try_advisory_xact_lock(6061204::bigint) OR NOT pg_try_advisory_xact_lock(6061203::bigint) THEN
        RAISE EXCEPTION 'Operational host or flow still owns lease' USING ERRCODE='23514';
    END IF;
    LOCK TABLE qd_exchange_v4.journal_binding, qd_exchange_v4.commands, public.equity_order_reservations IN SHARE ROW EXCLUSIVE MODE;
    IF p_old_epoch IS NULL OR p_old_open_orders IS DISTINCT FROM 0::bigint OR p_archive_sha256 IS NULL OR
       p_archive_sha256 !~ '^[0-9a-f]{64}$' OR p_new_epoch IS NULL OR p_new_epoch='00000000-0000-0000-0000-000000000000' OR
       p_new_format IS DISTINCT FROM 4 OR p_new_healthy IS DISTINCT FROM true OR p_new_head IS DISTINCT FROM 0::bigint THEN
        RAISE EXCEPTION 'Rotation requires drained verified archive and healthy empty V4 successor' USING ERRCODE='23514';
    END IF;
    IF EXISTS (SELECT 1 FROM qd_exchange_v4.journal_binding WHERE journal_epoch=p_new_epoch) THEN
        RAISE EXCEPTION 'Successor epoch already used' USING ERRCODE='23514';
    END IF;
    PERFORM qd_exchange_v4.assert_retirement_ready(p_old_epoch,p_old_head);
    UPDATE qd_exchange_v4.journal_binding SET singleton=false,retired_at=clock_timestamp(),archive_sha256=p_archive_sha256
        WHERE singleton AND journal_epoch=p_old_epoch;
    IF NOT FOUND THEN RAISE EXCEPTION 'Active epoch changed' USING ERRCODE='23514'; END IF;
    INSERT INTO qd_exchange_v4.journal_binding(journal_epoch) VALUES(p_new_epoch);
END $$;
REVOKE ALL ON ALL TABLES IN SCHEMA qd_exchange_v4 FROM PUBLIC;
REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA qd_exchange_v4 FROM PUBLIC;
-- No service grants; explicit local test provisioning only.
