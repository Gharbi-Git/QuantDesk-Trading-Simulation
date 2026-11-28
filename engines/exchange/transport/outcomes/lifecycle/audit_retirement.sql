-- psql -X -v ON_ERROR_STOP=1 -v epoch=<UUID> -v head=<number> -f audit_retirement.sql
-- Read-only conservative preflight for the isolated test database. Stop all writers first.
-- Does not compare serialized receipts or certify a cross-resource atomic snapshot.
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
WITH binding AS (
  SELECT journal_epoch, observed_head, last_command_sequence
  FROM qd_exchange_v4.journal_binding WHERE singleton
), audit AS (
  SELECT b.*, (SELECT count(*) FROM qd_exchange_v4.commands c WHERE c.journal_epoch=b.journal_epoch) AS command_count,
    (SELECT count(*) FROM qd_exchange_v4.commands c WHERE c.journal_epoch=b.journal_epoch AND
       (c.phase NOT IN ('accepted','rejected') OR c.decision_sequence IS NULL OR c.decision_sequence NOT BETWEEN 1 AND b.last_command_sequence)) AS unresolved,
    (SELECT count(*) FROM qd_exchange_v4.commands c LEFT JOIN public.equity_order_reservations r ON r.order_id=c.order_id
       WHERE c.journal_epoch=b.journal_epoch AND c.kind='submit' AND
       (r.order_id IS NULL OR r.status NOT IN ('Filled','Released'))) AS unresolved_holds,
    (SELECT count(*) FROM public.equity_order_reservations r WHERE r.status='Active') AS active_holds_global
  FROM binding b
)
SELECT journal_epoch::text AS checked_epoch, observed_head AS checked_head
FROM audit
WHERE current_database()='quantdesk_test' AND journal_epoch=:'epoch'::uuid
  AND observed_head=:'head'::bigint AND observed_head BETWEEN 0 AND 2048
  AND last_command_sequence=observed_head AND command_count=observed_head
  AND unresolved=0 AND unresolved_holds=0 AND active_holds_global=0
  AND EXISTS (SELECT 1 FROM qd_exchange_v4.schema_version WHERE singleton AND version=1)
\gset
\echo PASS: database preflight :checked_epoch head :checked_head
ROLLBACK;
