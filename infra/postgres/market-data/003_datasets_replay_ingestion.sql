-- M01-P4/P5/P6/P7: additive; keep the existing P1/P2/P3 ZIPs, indices and research tables.
-- Dataset payloads are immutable at the application boundary. Each owner has a bounded quota.
BEGIN;
CREATE SCHEMA IF NOT EXISTS market_data;
CREATE TABLE IF NOT EXISTS market_data.dataset_version (
    owner_user_id uuid NOT NULL REFERENCES utilisateurs(id),
    dataset_id text NOT NULL CHECK (dataset_id ~ '^md-(xetr|xeur)-[a-z0-9]{12}$'),
    dataset_version text NOT NULL CHECK (dataset_version ~ '^[0-9a-f]{64}$'),
    created_at_utc timestamptz NOT NULL,
    uses_direct boolean NOT NULL,
    manifest jsonb NOT NULL CHECK (jsonb_typeof(manifest) = 'object'),
    csv_bytes bytea NOT NULL CHECK (octet_length(csv_bytes) BETWEEN 1 AND 67108864),
    event_bytes bytea NOT NULL CHECK (octet_length(event_bytes) BETWEEN 1 AND 67108864),
    PRIMARY KEY (owner_user_id, dataset_id, dataset_version)
);
CREATE INDEX IF NOT EXISTS ix_market_dataset_owner_created ON market_data.dataset_version(owner_user_id, created_at_utc DESC, dataset_version);
CREATE TABLE IF NOT EXISTS market_data.ingestion_schedule (
    id uuid PRIMARY KEY,
    owner_user_id uuid NOT NULL REFERENCES utilisateurs(id),
    venue text NOT NULL CHECK (venue IN ('XETR','XEUR')),
    isin text NOT NULL CHECK (isin ~ '^[A-Z]{2}[A-Z0-9]{9}[0-9]$'),
    include_today boolean NOT NULL DEFAULT false,
    next_due_utc timestamptz NOT NULL,
    last_run_utc timestamptz,
    last_status text CHECK (last_status IN ('ok','partial','unavailable','skipped','failed')),
    last_reason text CHECK (length(last_reason) <= 128),
    lease_token uuid,
    UNIQUE (owner_user_id, venue, isin)
);
CREATE INDEX IF NOT EXISTS ix_market_ingestion_due ON market_data.ingestion_schedule(next_due_utc, id);
COMMIT;
