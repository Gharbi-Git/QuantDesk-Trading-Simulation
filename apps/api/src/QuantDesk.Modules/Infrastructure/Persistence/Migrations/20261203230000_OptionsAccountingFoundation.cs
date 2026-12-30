using Microsoft.EntityFrameworkCore.Migrations;

namespace QuantDesk.Modules.Infrastructure.Persistence.Migrations;

// Explicit SQL repository schema. These tables are not EF tracked entities;
// the existing EF model snapshot is deliberately unchanged.
public partial class OptionsAccountingFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA qd_options;
        CREATE TABLE qd_options.account_scopes (
            account_id uuid PRIMARY KEY REFERENCES public.comptes_trading("Id") ON DELETE RESTRICT,
            scope_id uuid NOT NULL,
            UNIQUE (account_id, scope_id)
        );
        CREATE TABLE qd_options.contracts (
            scope_id uuid NOT NULL,
            instrument_id varchar(128) NOT NULL CHECK (length(trim(instrument_id)) > 0 AND instrument_id = trim(instrument_id)),
            underlying_id varchar(128) NOT NULL CHECK (length(trim(underlying_id)) > 0 AND underlying_id = trim(underlying_id)),
            kind varchar(4) NOT NULL CHECK (kind IN ('Call','Put')),
            strike numeric(20,4) NOT NULL CHECK (strike > 0),
            multiplier integer NOT NULL CHECK (multiplier > 0),
            expires_at_market_utc timestamptz NOT NULL,
            currency varchar(3) NOT NULL CHECK (currency = 'USD'),
            PRIMARY KEY (scope_id, instrument_id)
        );
        CREATE TABLE qd_options.positions (
            account_id uuid NOT NULL,
            scope_id uuid NOT NULL,
            instrument_id varchar(128) NOT NULL,
            quantity bigint NOT NULL CHECK (quantity >= 0),
            cost_basis numeric(28,8) NOT NULL CHECK (cost_basis >= 0),
            realized_pnl numeric(28,8) NOT NULL,
            expired boolean NOT NULL DEFAULT false,
            CHECK (quantity > 0 OR cost_basis = 0),
            CHECK (NOT expired OR quantity = 0),
            PRIMARY KEY (account_id, scope_id, instrument_id),
            FOREIGN KEY (account_id, scope_id) REFERENCES qd_options.account_scopes(account_id, scope_id),
            FOREIGN KEY (scope_id, instrument_id) REFERENCES qd_options.contracts(scope_id, instrument_id)
        );
        CREATE TABLE qd_options.reservations (
            account_id uuid NOT NULL,
            scope_id uuid NOT NULL,
            instrument_id varchar(128) NOT NULL,
            order_id uuid NOT NULL,
            side varchar(4) NOT NULL CHECK (side IN ('Buy','Sell')),
            original_quantity bigint NOT NULL CHECK (original_quantity > 0),
            filled_quantity bigint NOT NULL CHECK (filled_quantity >= 0 AND filled_quantity <= original_quantity),
            limit_premium numeric(20,4) NOT NULL CHECK (limit_premium > 0),
            status varchar(8) NOT NULL CHECK (status IN ('Active','Filled','Released')),
            CHECK ((status = 'Filled') = (filled_quantity = original_quantity)),
            PRIMARY KEY (account_id, order_id),
            FOREIGN KEY (account_id, scope_id) REFERENCES qd_options.account_scopes(account_id, scope_id),
            FOREIGN KEY (scope_id, instrument_id) REFERENCES qd_options.contracts(scope_id, instrument_id)
        );
        CREATE INDEX ix_option_reservations_active ON qd_options.reservations(account_id, scope_id, instrument_id, side) WHERE status = 'Active';
        CREATE TABLE qd_options.events (
            account_id uuid NOT NULL,
            scope_id uuid NOT NULL,
            instrument_id varchar(128) NOT NULL,
            event_id uuid NOT NULL,
            event_kind varchar(16) NOT NULL CHECK (event_kind IN ('ReserveBuy','ReserveSell','Fill','Release','Expire')),
            payload text NOT NULL,
            cash_delta numeric(20,4) NOT NULL,
            recorded_at_utc timestamptz NOT NULL,
            PRIMARY KEY (account_id, event_id),
            FOREIGN KEY (account_id, scope_id) REFERENCES qd_options.account_scopes(account_id, scope_id),
            FOREIGN KEY (scope_id, instrument_id) REFERENCES qd_options.contracts(scope_id, instrument_id)
        );
        CREATE INDEX ix_option_events_account_time ON qd_options.events(account_id, recorded_at_utc DESC);
        CREATE TABLE qd_options.marks (
            scope_id uuid NOT NULL,
            instrument_id varchar(128) NOT NULL,
            premium numeric(20,4) NOT NULL CHECK (premium >= 0),
            observed_at_utc timestamptz NOT NULL,
            market_time_utc timestamptz NOT NULL,
            source varchar(128) NOT NULL CHECK (length(trim(source)) > 0),
            PRIMARY KEY (scope_id, instrument_id),
            FOREIGN KEY (scope_id, instrument_id) REFERENCES qd_options.contracts(scope_id, instrument_id)
        );
        """);

    // Never silently discard financial history. Reverting a populated schema
    // requires a separate reviewed migration/backup procedure.
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM qd_options.account_scopes) OR
               EXISTS (SELECT 1 FROM qd_options.contracts) THEN
                RAISE EXCEPTION 'Options schema contains financial data; destructive rollback refused';
            END IF;
        END $$;
        DROP TABLE qd_options.marks, qd_options.events, qd_options.reservations,
                   qd_options.positions, qd_options.contracts, qd_options.account_scopes;
        DROP SCHEMA qd_options;
        """);
}
