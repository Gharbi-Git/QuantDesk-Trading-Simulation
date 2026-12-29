-- Run against the same QuantDesk application database as its application owner.
-- Independent M01 schema; no EF migration-history mutation.
BEGIN;
CREATE SCHEMA IF NOT EXISTS market_data;
CREATE TABLE IF NOT EXISTS market_data.trade_day_cache (
    venue text NOT NULL CHECK (venue IN ('XETR','XEUR')),
    isin text NOT NULL CHECK (isin ~ '^[A-Z]{2}[A-Z0-9]{9}[0-9]$'),
    utc_day date NOT NULL,
    archive_index jsonb NOT NULL CHECK (jsonb_typeof(archive_index) = 'object'),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (venue, isin, utc_day)
);
COMMIT;
