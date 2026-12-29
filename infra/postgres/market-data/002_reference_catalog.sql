-- Additive M01-P2/P3 migration. Run as the application DB owner after 001.
-- No data deletion, EF schema changes, or modification of P1 archives.
BEGIN;
CREATE SCHEMA IF NOT EXISTS market_data;
CREATE TABLE IF NOT EXISTS market_data.catalog_import_batch (
    id uuid PRIMARY KEY,
    source text NOT NULL CHECK (source IN ('xetra-csv-upload','eurex-contract-upload','calendar-upload')),
    source_as_of date NOT NULL,
    source_reference text NOT NULL CHECK (length(source_reference) BETWEEN 1 AND 512),
    sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    imported_at_utc timestamptz NOT NULL DEFAULT now(),
    input_rows integer NOT NULL CHECK (input_rows > 0),
    applied_rows integer NOT NULL CHECK (applied_rows >= 0 AND applied_rows <= input_rows),
    UNIQUE (source, source_as_of, sha256)
);
CREATE TABLE IF NOT EXISTS market_data.reference_listing (
    venue text NOT NULL CHECK (venue IN ('XETR','XEUR')),
    isin text NOT NULL CHECK (isin ~ '^[A-Z]{2}[A-Z0-9]{9}[0-9]$'),
    listing_id text NOT NULL CHECK (length(listing_id) BETWEEN 1 AND 128),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 256),
    symbol text CHECK (length(symbol) BETWEEN 1 AND 64),
    kind text NOT NULL CHECK (kind IN ('Equity','ETF','ETN','ETC','Bond','Fund','Warrant','SubscriptionRight','Option','Future','Other','Unknown')),
    currency text NOT NULL CHECK (currency ~ '^[A-Z]{3}$'),
    status text NOT NULL CHECK (status IN ('Active','Inactive','Unknown')),
    product_code text CHECK (length(product_code) BETWEEN 1 AND 64),
    underlying_isin text CHECK (underlying_isin ~ '^[A-Z]{2}[A-Z0-9]{9}[0-9]$'),
    expiry date,
    strike numeric CHECK (strike >= 0),
    option_right text CHECK (option_right IN ('Call','Put')),
    contract_multiplier numeric CHECK (contract_multiplier > 0),
    source_as_of date NOT NULL,
    source text NOT NULL CHECK (source IN ('xetra-csv-upload','eurex-contract-upload')),
    import_id uuid NOT NULL REFERENCES market_data.catalog_import_batch(id),
    PRIMARY KEY (venue, isin, listing_id),
    CHECK ((kind = 'Option' AND venue = 'XEUR' AND expiry IS NOT NULL AND strike IS NOT NULL
        AND option_right IS NOT NULL AND product_code IS NOT NULL)
        OR (kind <> 'Option' AND strike IS NULL AND option_right IS NULL)),
    CHECK (kind <> 'Future' OR (venue = 'XEUR' AND expiry IS NOT NULL AND product_code IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS ix_market_reference_kind ON market_data.reference_listing(venue, kind, status, isin);
CREATE INDEX IF NOT EXISTS ix_market_reference_symbol ON market_data.reference_listing(lower(symbol));
CREATE INDEX IF NOT EXISTS ix_market_reference_product ON market_data.reference_listing(venue, product_code, expiry, strike);
CREATE INDEX IF NOT EXISTS ix_market_reference_underlying ON market_data.reference_listing(venue, underlying_isin, expiry, strike);

CREATE TABLE IF NOT EXISTS market_data.venue_calendar (
    venue text NOT NULL CHECK (venue IN ('XETR','XEUR')),
    utc_day date NOT NULL,
    status text NOT NULL CHECK (status IN ('Open','Closed','Unknown')),
    reason text CHECK (length(reason) <= 256),
    source_as_of date NOT NULL,
    import_id uuid NOT NULL REFERENCES market_data.catalog_import_batch(id),
    PRIMARY KEY (venue, utc_day)
);
CREATE TABLE IF NOT EXISTS market_data.trade_day_observation (
    venue text NOT NULL CHECK (venue IN ('XETR','XEUR')),
    isin text NOT NULL CHECK (isin ~ '^[A-Z]{2}[A-Z0-9]{9}[0-9]$'),
    utc_day date NOT NULL,
    status text NOT NULL CHECK (status IN ('acquired','cached','partial','stale','unavailable')),
    reason text CHECK (length(reason) <= 128),
    provider text CHECK (provider IN ('sparcero','deutsche-boerse')),
    zip_sha256 text CHECK (zip_sha256 ~ '^[0-9a-f]{64}$'),
    observed_at_utc timestamptz NOT NULL,
    PRIMARY KEY (venue, isin, utc_day)
);
CREATE INDEX IF NOT EXISTS ix_market_cache_day_catalog ON market_data.trade_day_cache(utc_day, venue, isin);
COMMIT;
