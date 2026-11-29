\set ON_ERROR_STOP on
BEGIN;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='60s';
SET LOCAL quantdesk.multi_epoch_review='rollback-test';
DO $$ BEGIN
    IF current_database()<>'quantdesk_test' THEN RAISE EXCEPTION 'Test database required'; END IF;
    IF to_regnamespace('qd_exchange_v4') IS NOT NULL THEN RAISE EXCEPTION 'Operational schema already exists; refusing to modify it'; END IF;
    IF to_regclass('public.equity_order_reservations') IS NULL THEN RAISE EXCEPTION 'M07 reservation migration required'; END IF;
    IF EXISTS (SELECT 1 FROM public.equity_order_reservations WHERE status='Active') THEN RAISE EXCEPTION 'Test needs no active financial reservations; no rows changed'; END IF;
END $$;
\ir ../migrations/0001_exchange_v4.sql
CREATE FUNCTION pg_temp.expect_error(statement text,expected_state text,expected_message text DEFAULT NULL) RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    BEGIN EXECUTE statement;
    EXCEPTION WHEN OTHERS THEN
        IF SQLSTATE=expected_state AND (expected_message IS NULL OR position(expected_message in SQLERRM)>0) THEN RETURN; END IF;
        RAISE;
    END;
    RAISE EXCEPTION 'Unexpected success: %',statement;
END $$;
CREATE FUNCTION pg_temp.assert_true(value boolean,message text) RETURNS void LANGUAGE plpgsql AS $$
BEGIN IF value IS DISTINCT FROM true THEN RAISE EXCEPTION '%',message; END IF; END $$;
-- V1 fixture: a completed registration only. Opaque bytes, not authenticated receipts.
SELECT qd_exchange_v4.bind_empty_journal('10000000-0000-4000-8000-000000000001',4,true,0);
INSERT INTO qd_exchange_v4.commands(command_id,journal_epoch,kind,payload) VALUES ('20000000-0000-4000-8000-000000000001','10000000-0000-4000-8000-000000000001','register',decode('01','hex'));
SELECT qd_exchange_v4.observe_engine('10000000-0000-4000-8000-000000000001',4,true,1);
UPDATE qd_exchange_v4.commands SET phase='accepted',decision_sequence=1,decision_payload=decode('11','hex') WHERE command_id='20000000-0000-4000-8000-000000000001';
SELECT qd_exchange_v4.advance_checkpoint('10000000-0000-4000-8000-000000000001',0,1);
\ir ../migrations/0002_multi_epoch_review.sql
SELECT pg_temp.assert_true((SELECT version=2 FROM qd_exchange_v4.schema_version WHERE singleton), 'Schema version');
SELECT pg_temp.assert_true((SELECT journal_epoch='10000000-0000-4000-8000-000000000001' AND observed_head=1 AND last_command_sequence=1 FROM qd_exchange_v4.journal_binding WHERE singleton), 'Existing binding preserved');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.observe_engine('10000000-0000-4000-8000-000000000001',4,true,1)$q$, '23514', 'Schema v2 requires');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.bind_empty_journal('10000000-0000-4000-8000-000000000002',4,true,0)$q$, '23514', 'Schema v2 requires');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.advance_checkpoint('10000000-0000-4000-8000-000000000001',1,2)$q$, '23514', 'Schema v2 requires');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.bind_initial_epoch('10000000-0000-4000-8000-000000000002',4,true,0)$q$, '23514', 'Initial binding requires empty registry');
\echo PASS: v1 migration preserves binding and fences legacy write API
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',2,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,true,0)$q$, '23514', 'matching fully reconciled head');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,1,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,true,0)$q$, '23514', 'drained verified archive');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,0,'bad','10000000-0000-4000-8000-000000000002',4,true,0)$q$, '23514', 'drained verified archive');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,0,repeat('a',64),'10000000-0000-4000-8000-000000000001',4,true,0)$q$, '23514', 'Successor epoch already used');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',3,true,0)$q$, '23514', 'drained verified archive');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,false,0)$q$, '23514', 'drained verified archive');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,true,1)$q$, '23514', 'drained verified archive');
-- Subtransactions roll back synthetic unresolved/financial fixture rows immediately.
DO $$ BEGIN
  BEGIN
    INSERT INTO qd_exchange_v4.commands(command_id,journal_epoch,kind,payload) VALUES ('20000000-0000-4000-8000-000000000002','10000000-0000-4000-8000-000000000001','register',decode('01','hex'));
    PERFORM pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,true,0)$q$,'23514','complete terminal decisions');
    PERFORM qd_exchange_v4.observe_epoch('10000000-0000-4000-8000-000000000001',4,true,2);
    PERFORM pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',2,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,true,0)$q$,'23514','matching fully reconciled head');
    RAISE EXCEPTION 'rollback fixture' USING ERRCODE='PZ001';
  EXCEPTION WHEN SQLSTATE 'PZ001' THEN NULL;
  END;
  BEGIN
    INSERT INTO qd_exchange_v4.commands(command_id,journal_epoch,kind,owner_user_id,order_id,admission_reference,risk_policy_version,payload)
    VALUES('20000000-0000-4000-8000-000000000002','10000000-0000-4000-8000-000000000001','submit','30000000-0000-4000-8000-000000000001','40000000-0000-4000-8000-000000000001','test-admission','test-risk',decode('02','hex'));
    UPDATE qd_exchange_v4.commands SET phase='reserved' WHERE command_id='20000000-0000-4000-8000-000000000002';
    PERFORM qd_exchange_v4.observe_epoch('10000000-0000-4000-8000-000000000001',4,true,2);
    UPDATE qd_exchange_v4.commands SET phase='rejected',decision_sequence=2,decision_payload=decode('12','hex') WHERE command_id='20000000-0000-4000-8000-000000000002';
    PERFORM qd_exchange_v4.advance_epoch_checkpoint('10000000-0000-4000-8000-000000000001',1,2);
    PERFORM pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',2,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,true,0)$q$,'23514','terminal reservation');
    RAISE EXCEPTION 'rollback fixture' USING ERRCODE='PZ001';
  EXCEPTION WHEN SQLSTATE 'PZ001' THEN NULL;
  END;
END $$;
\echo PASS: nonempty successor, unresolved decisions, unprocessed head and missing M07 reservation block rotation
-- Demonstrate transactional rollback of a successful switch before the real fixture switch.
DO $$ BEGIN
    BEGIN
        PERFORM qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,true,0);
        RAISE EXCEPTION 'simulate transaction failure' USING ERRCODE='PZ001';
    EXCEPTION WHEN SQLSTATE 'PZ001' THEN NULL;
    END;
END $$;
SELECT pg_temp.assert_true((SELECT count(*)=1 AND count(*) FILTER (WHERE singleton AND journal_epoch='10000000-0000-4000-8000-000000000001')=1 FROM qd_exchange_v4.journal_binding), 'Atomic rollback preserves old active epoch');
SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000001',1,0,repeat('a',64),'10000000-0000-4000-8000-000000000002',4,true,0);
SELECT pg_temp.assert_true((SELECT count(*)=2 AND count(*) FILTER (WHERE singleton AND journal_epoch='10000000-0000-4000-8000-000000000002' AND observed_head=0 AND last_command_sequence=0)=1 FROM qd_exchange_v4.journal_binding), 'Exactly one new active epoch');
SELECT pg_temp.assert_true((SELECT NOT singleton AND retired_at IS NOT NULL AND archive_sha256=repeat('a',64) AND observed_head=1 AND last_command_sequence=1 FROM qd_exchange_v4.journal_binding WHERE journal_epoch='10000000-0000-4000-8000-000000000001'), 'Retirement metadata and final cursor');
SELECT pg_temp.assert_true((SELECT journal_epoch='10000000-0000-4000-8000-000000000001' AND phase='accepted' AND decision_sequence=1 AND decision_payload=decode('11','hex') FROM qd_exchange_v4.commands WHERE command_id='20000000-0000-4000-8000-000000000001'), 'Original historical receipt retained');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.observe_epoch('10000000-0000-4000-8000-000000000001',4,true,1)$q$, '23514', 'Engine not ready');
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.advance_epoch_checkpoint('10000000-0000-4000-8000-000000000001',1,2)$q$, '23514', 'Checkpoint compare-and-swap');
SELECT pg_temp.expect_error($q$INSERT INTO qd_exchange_v4.commands(command_id,journal_epoch,kind,payload) VALUES ('20000000-0000-4000-8000-000000000002','10000000-0000-4000-8000-000000000001','register',decode('01','hex'))$q$, '23514', 'Commands require active journal epoch');
SELECT pg_temp.expect_error($q$UPDATE qd_exchange_v4.commands SET payload=decode('22','hex') WHERE command_id='20000000-0000-4000-8000-000000000001'$q$, '23514', 'Commands require active journal epoch');
SELECT pg_temp.expect_error($q$UPDATE qd_exchange_v4.journal_binding SET singleton=true WHERE journal_epoch='10000000-0000-4000-8000-000000000001'$q$, '23514', 'Retired epoch is immutable');
SELECT pg_temp.expect_error($q$DELETE FROM qd_exchange_v4.journal_binding WHERE journal_epoch='10000000-0000-4000-8000-000000000001'$q$, '23514', 'Journal epochs cannot be deleted');
SELECT pg_temp.expect_error($q$DELETE FROM qd_exchange_v4.commands WHERE command_id='20000000-0000-4000-8000-000000000001'$q$, '23514', 'Durable commands cannot be deleted');
SELECT pg_temp.expect_error($q$TRUNCATE qd_exchange_v4.commands$q$, '23514', 'Durable exchange history cannot be truncated');
SELECT pg_temp.expect_error($q$INSERT INTO qd_exchange_v4.commands(command_id,journal_epoch,kind,payload) VALUES ('20000000-0000-4000-8000-000000000001','10000000-0000-4000-8000-000000000002','register',decode('01','hex'))$q$, '23505', NULL);
SELECT pg_temp.expect_error($q$INSERT INTO qd_exchange_v4.journal_binding(journal_epoch) VALUES('10000000-0000-4000-8000-000000000003')$q$, '23505', NULL);
\echo PASS: atomic retirement/activation, immutable retired rows and global command IDs
INSERT INTO qd_exchange_v4.commands(command_id,journal_epoch,kind,payload) VALUES ('20000000-0000-4000-8000-000000000002','10000000-0000-4000-8000-000000000002','register',decode('01','hex'));
SELECT qd_exchange_v4.observe_epoch('10000000-0000-4000-8000-000000000002',4,true,1);
UPDATE qd_exchange_v4.commands SET phase='rejected',decision_sequence=1,decision_payload=decode('12','hex') WHERE command_id='20000000-0000-4000-8000-000000000002';
SELECT qd_exchange_v4.advance_epoch_checkpoint('10000000-0000-4000-8000-000000000002',0,1);
SELECT pg_temp.expect_error($q$SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000002',1,0,repeat('a',64),'10000000-0000-4000-8000-000000000001',4,true,0)$q$, '23514', 'Successor epoch already used');
SELECT qd_exchange_v4.retire_and_activate_epoch('10000000-0000-4000-8000-000000000002',1,0,repeat('b',64),'10000000-0000-4000-8000-000000000003',4,true,0);
SELECT pg_temp.assert_true((SELECT count(*)=3 AND count(*) FILTER (WHERE singleton)=1 AND count(*) FILTER (WHERE NOT singleton)=2 FROM qd_exchange_v4.journal_binding), 'Three distinct epochs');
SELECT pg_temp.assert_true((SELECT count(*)=2 AND count(*) FILTER (WHERE decision_sequence=1)=2 FROM qd_exchange_v4.commands), 'Sequence numbers local to each epoch');
SELECT pg_temp.assert_true((SELECT singleton AND observed_head=0 AND last_command_sequence=0 FROM qd_exchange_v4.journal_binding WHERE journal_epoch='10000000-0000-4000-8000-000000000003'), 'Third epoch starts empty');
\echo PASS: repeated rotation, per-epoch sequences and retired epoch reuse blocked
ROLLBACK;
DO $$ BEGIN IF to_regnamespace('qd_exchange_v4') IS NOT NULL THEN RAISE EXCEPTION 'Expected migration rollback'; END IF; END $$;
\echo M06 MULTI-EPOCH SCHEMA REVIEW SMOKE PASSED - ROLLED BACK
