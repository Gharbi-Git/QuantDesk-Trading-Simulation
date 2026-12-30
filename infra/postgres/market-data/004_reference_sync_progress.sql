BEGIN;
CREATE SCHEMA IF NOT EXISTS market_data;
CREATE TABLE IF NOT EXISTS market_data.reference_sync_scope (
    scope text PRIMARY KEY,
    source_date date NOT NULL,
    checked_at_utc timestamptz,
    CHECK (scope ~ '^(all-stock-options|selected-[0-9a-f]{64})$')
);
CREATE TABLE IF NOT EXISTS market_data.reference_sync_product (
    scope text NOT NULL REFERENCES market_data.reference_sync_scope(scope),
    product_code text NOT NULL CHECK (product_code ~ '^[A-Z0-9]{1,20}$'),
    product_id bigint NOT NULL CHECK (product_id > 0),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 256),
    currency text NOT NULL CHECK (currency ~ '^[A-Z]{3}$'),
    underlying_isin text CHECK (underlying_isin ~ '^[A-Z]{2}[A-Z0-9]{9}[0-9]$'),
    active boolean NOT NULL DEFAULT true,
    last_success_date date,
    last_success_utc timestamptz,
    last_attempt_utc timestamptz,
    failures integer NOT NULL DEFAULT 0 CHECK (failures BETWEEN 0 AND 30),
    retry_at_utc timestamptz,
    last_error text CHECK (length(last_error) BETWEEN 1 AND 128),
    last_import_id uuid REFERENCES market_data.catalog_import_batch(id),
    PRIMARY KEY (scope, product_code),
    CHECK ((last_success_date IS NULL) = (last_import_id IS NULL)),
    CHECK ((last_success_date IS NULL) = (last_success_utc IS NULL)),
    CHECK ((failures = 0 AND retry_at_utc IS NULL AND last_error IS NULL)
        OR (failures > 0 AND retry_at_utc IS NOT NULL AND last_error IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS ix_reference_sync_product_queue
    ON market_data.reference_sync_product(scope, active, last_success_date, retry_at_utc, product_code);
CREATE TABLE IF NOT EXISTS market_data.reference_sync_xetra (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    source_date date NOT NULL,
    checked_at_utc timestamptz NOT NULL,
    import_id uuid NOT NULL REFERENCES market_data.catalog_import_batch(id)
);
COMMIT;
