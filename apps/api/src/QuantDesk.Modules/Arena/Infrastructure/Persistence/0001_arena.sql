-- Explicit, fresh-schema review migration. Never run on API startup.
CREATE SCHEMA qd_arena;
CREATE TABLE qd_arena.schema_version (
    singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
    version integer NOT NULL CHECK (version = 1)
);
INSERT INTO qd_arena.schema_version(version) VALUES (1);
CREATE TABLE qd_arena.arena_matches (
    id uuid PRIMARY KEY CHECK (id <> '00000000-0000-0000-0000-000000000000'),
    session_id uuid NOT NULL UNIQUE CHECK (session_id <> '00000000-0000-0000-0000-000000000000'),
    mode integer NOT NULL CHECK (mode IN (1,2,3)),
    rules_version varchar(128) NOT NULL CHECK (length(btrim(rules_version)) > 0 AND rules_version = btrim(rules_version)),
    starting_cash numeric(20,4) NOT NULL CHECK (starting_cash > 0 AND starting_cash = round(starting_cash,2)),
    warmup_ticks bigint NOT NULL CHECK (warmup_ticks >= 0),
    countdown_ticks bigint NOT NULL CHECK (countdown_ticks > 0),
    trading_ticks bigint NOT NULL CHECK (trading_ticks > 0),
    state integer NOT NULL CHECK (state IN (1,2,3,4,5,6,7,8)),
    created_ticks bigint NOT NULL CHECK (created_ticks BETWEEN 0 AND 3155378975999999999),
    changed_ticks bigint NOT NULL CHECK (changed_ticks BETWEEN created_ticks AND 3155378975999999999),
    warmup_end_ticks bigint,
    countdown_end_ticks bigint,
    started_ticks bigint,
    trading_end_ticks bigint,
    finalizing_ticks bigint,
    cancelled_ticks bigint,
    completed_ticks bigint,
    version bigint NOT NULL CHECK (version >= 0),
    CHECK (warmup_end_ticks IS NULL OR warmup_end_ticks BETWEEN created_ticks AND 3155378975999999999),
    CHECK (countdown_end_ticks IS NULL OR (warmup_end_ticks IS NOT NULL AND countdown_end_ticks BETWEEN warmup_end_ticks AND 3155378975999999999)),
    CHECK (started_ticks IS NULL OR (countdown_end_ticks IS NOT NULL AND started_ticks BETWEEN countdown_end_ticks AND changed_ticks)),
    CHECK ((started_ticks IS NULL) = (trading_end_ticks IS NULL)),
    CHECK (trading_end_ticks IS NULL OR (trading_end_ticks BETWEEN started_ticks AND 3155378975999999999 AND trading_end_ticks - started_ticks = trading_ticks)),
    CHECK (finalizing_ticks IS NULL OR (trading_end_ticks IS NOT NULL AND finalizing_ticks BETWEEN trading_end_ticks AND changed_ticks)),
    CHECK ((state = 8) = (cancelled_ticks IS NOT NULL)),
    CHECK (cancelled_ticks IS NULL OR cancelled_ticks = changed_ticks),
    CHECK ((state IN (5,6,7)) = (started_ticks IS NOT NULL)),
    CHECK ((state IN (6,7)) = (finalizing_ticks IS NOT NULL)),
    CHECK ((state = 7) = (completed_ticks IS NOT NULL)),
    CHECK (completed_ticks IS NULL OR (finalizing_ticks IS NOT NULL AND completed_ticks BETWEEN finalizing_ticks AND changed_ticks AND completed_ticks = changed_ticks)),
    CHECK (state NOT IN (1,2) OR warmup_end_ticks IS NULL),
    CHECK (state NOT IN (3,4,5,6,7) OR warmup_end_ticks IS NOT NULL),
    CHECK (state <> 3 OR countdown_end_ticks IS NULL),
    CHECK (state NOT IN (4,5,6,7) OR countdown_end_ticks IS NOT NULL)
);
CREATE TABLE qd_arena.arena_participants (
    match_id uuid NOT NULL REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
    slot integer NOT NULL CHECK (slot IN (1,2)),
    competitor_id uuid NOT NULL CHECK (competitor_id <> '00000000-0000-0000-0000-000000000000'),
    kind integer NOT NULL CHECK (kind IN (1,2)),
    strategy_id uuid,
    account_id uuid UNIQUE,
    ready boolean NOT NULL,
    PRIMARY KEY (match_id,slot),
    UNIQUE (match_id,competitor_id),
    CHECK ((kind = 1 AND strategy_id IS NULL) OR (kind = 2 AND strategy_id IS NOT NULL AND strategy_id <> '00000000-0000-0000-0000-000000000000')),
    CHECK (account_id IS NULL OR account_id <> '00000000-0000-0000-0000-000000000000'),
    CHECK (NOT ready OR account_id IS NOT NULL)
);
CREATE INDEX arena_participant_competitor ON qd_arena.arena_participants(competitor_id);

-- M13.5 addition to the fresh-schema review only; no live upgrade.
CREATE TABLE qd_arena.matchmaking_tickets (
    request_id uuid PRIMARY KEY CHECK (request_id <> '00000000-0000-0000-0000-000000000000'),
    user_id uuid NOT NULL CHECK (user_id <> '00000000-0000-0000-0000-000000000000'),
    ordinal bigint GENERATED ALWAYS AS IDENTITY UNIQUE,
    rules_version varchar(128) NOT NULL CHECK (length(btrim(rules_version)) > 0 AND rules_version = btrim(rules_version)),
    starting_cash numeric(20,4) NOT NULL CHECK (starting_cash > 0 AND starting_cash = round(starting_cash,2)),
    warmup_ticks bigint NOT NULL CHECK (warmup_ticks >= 0),
    countdown_ticks bigint NOT NULL CHECK (countdown_ticks > 0),
    trading_ticks bigint NOT NULL CHECK (trading_ticks > 0),
    enqueued_ticks bigint NOT NULL CHECK (enqueued_ticks BETWEEN 0 AND 3155378975999999999),
    state integer NOT NULL DEFAULT 1 CHECK (state IN (1,2,3)),
    match_id uuid REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
    CHECK ((state = 2) = (match_id IS NOT NULL)),
    UNIQUE (match_id,user_id)
);
CREATE UNIQUE INDEX matchmaking_one_waiting_per_user ON qd_arena.matchmaking_tickets(user_id) WHERE state=1;
CREATE INDEX matchmaking_fifo ON qd_arena.matchmaking_tickets(rules_version,ordinal) WHERE state=1;

-- M13.6 fresh-schema review: consent is distinct from funded aggregate readiness.
CREATE TABLE qd_arena.readiness_confirmations (
    match_id uuid NOT NULL,
    competitor_id uuid NOT NULL,
    confirmed_ticks bigint NOT NULL CHECK (confirmed_ticks BETWEEN 0 AND 3155378975999999999),
    PRIMARY KEY (match_id,competitor_id),
    FOREIGN KEY (match_id,competitor_id) REFERENCES qd_arena.arena_participants(match_id,competitor_id) ON DELETE RESTRICT
);

-- M13.7c.2: dedicated virtual liquidity genesis, never a competitor. Fresh schema only.
CREATE TABLE qd_arena.liquidity_accounts (
    match_id uuid PRIMARY KEY REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
    owner_id uuid NOT NULL UNIQUE REFERENCES public.utilisateurs(id) ON DELETE RESTRICT,
    account_id uuid NOT NULL UNIQUE REFERENCES public.comptes_trading("Id") ON DELETE RESTRICT,
    policy_version varchar(128) NOT NULL CHECK (length(btrim(policy_version)) > 0 AND policy_version = btrim(policy_version)),
    instrument_id varchar(128) NOT NULL CHECK (length(btrim(instrument_id)) > 0 AND instrument_id = btrim(instrument_id)),
    opening_cash numeric(20,4) NOT NULL CHECK (opening_cash > 0 AND opening_cash = round(opening_cash,2) AND opening_cash <= 922337203685477.58),
    opening_quantity bigint NOT NULL CHECK (opening_quantity BETWEEN 1 AND 1000000000),
    opening_price numeric(20,4) NOT NULL CHECK (opening_price > 0 AND opening_price <= 922337203685477.5807),
    funded_ticks bigint NOT NULL CHECK (funded_ticks BETWEEN 0 AND 3155378975999999999),
    UNIQUE (match_id,owner_id),
    CHECK (opening_quantity * opening_price <= 922337203685477.5807)
);

-- M13.7c.3b: each admission binds exactly one competitor or dedicated maker. Fresh schema only.
CREATE TABLE qd_arena.order_admissions (
    order_id uuid PRIMARY KEY REFERENCES public.equity_order_reservations(order_id) ON DELETE RESTRICT,
    match_id uuid NOT NULL,
    competitor_id uuid,
    liquidity_owner_id uuid,
    owner_id uuid GENERATED ALWAYS AS (coalesce(competitor_id,liquidity_owner_id)) STORED,
    CHECK ((competitor_id IS NULL) <> (liquidity_owner_id IS NULL)),
    admitted_ticks bigint NOT NULL CHECK (admitted_ticks BETWEEN 0 AND 3155378975999999999),
    FOREIGN KEY (match_id,competitor_id) REFERENCES qd_arena.arena_participants(match_id,competitor_id) ON DELETE RESTRICT,
    FOREIGN KEY (match_id,liquidity_owner_id) REFERENCES qd_arena.liquidity_accounts(match_id,owner_id) ON DELETE RESTRICT,
    UNIQUE (order_id,match_id,owner_id)
);
CREATE INDEX arena_admissions_match ON qd_arena.order_admissions(match_id);

-- M13.7b.2 dispatch review: one immutable journal epoch per match.
CREATE TABLE qd_arena.dispatch_journals (
    match_id uuid PRIMARY KEY REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
    journal_epoch uuid NOT NULL UNIQUE,
    UNIQUE (match_id,journal_epoch)
);
CREATE TABLE qd_arena.dispatch_intents (
    order_id uuid PRIMARY KEY REFERENCES qd_arena.order_admissions(order_id) ON DELETE RESTRICT,
    match_id uuid NOT NULL,
    journal_epoch uuid NOT NULL,
    payload bytea NOT NULL CHECK (octet_length(payload) > 0),
    decision_sequence bigint CHECK (decision_sequence > 0),
    receipt bytea CHECK (octet_length(receipt) > 0),
    CHECK ((decision_sequence IS NULL) = (receipt IS NULL)),
    FOREIGN KEY (match_id,journal_epoch) REFERENCES qd_arena.dispatch_journals(match_id,journal_epoch) ON DELETE RESTRICT,
    UNIQUE (journal_epoch,decision_sequence)
);

-- M13.7b.3a: local-only ordered settlement checkpoint. No live migration.
CREATE TABLE qd_arena.settlement_checkpoints (
    match_id uuid PRIMARY KEY,
    journal_epoch uuid NOT NULL UNIQUE,
    last_command_sequence bigint NOT NULL CHECK (last_command_sequence >= 0),
    FOREIGN KEY (match_id,journal_epoch) REFERENCES qd_arena.dispatch_journals(match_id,journal_epoch) ON DELETE RESTRICT
);

-- M13.7b.3b: durable cancellation authorization; fresh-schema review only.
CREATE TABLE qd_arena.cancellation_intents (
    command_id uuid PRIMARY KEY CHECK (command_id <> '00000000-0000-0000-0000-000000000000'),
    order_id uuid NOT NULL UNIQUE REFERENCES qd_arena.dispatch_intents(order_id) ON DELETE RESTRICT,
    match_id uuid NOT NULL,
    journal_epoch uuid NOT NULL,
    owner_id uuid NOT NULL,
    decision_sequence bigint CHECK (decision_sequence > 0),
    receipt bytea CHECK (octet_length(receipt) > 0),
    CHECK (command_id <> order_id),
    CHECK ((decision_sequence IS NULL) = (receipt IS NULL)),
    FOREIGN KEY (match_id,journal_epoch) REFERENCES qd_arena.dispatch_journals(match_id,journal_epoch) ON DELETE RESTRICT,
    FOREIGN KEY (order_id,match_id,owner_id) REFERENCES qd_arena.order_admissions(order_id,match_id,owner_id) ON DELETE RESTRICT,
    UNIQUE (journal_epoch,decision_sequence)
);


-- M13.7c.4a local review: immutable quote proposals, NOT admission or order authority.
CREATE TABLE qd_arena.market_cycles (
    match_id uuid NOT NULL REFERENCES qd_arena.liquidity_accounts(match_id) ON DELETE RESTRICT,
    step integer NOT NULL CHECK (step BETWEEN 0 AND 99999),
    policy text NOT NULL CHECK (length(policy) BETWEEN 1 AND 8192),
    plan text NOT NULL CHECK (length(plan) BETWEEN 1 AND 65536),
    PRIMARY KEY (match_id,step)
);

-- Durable local market launch identity; a launch cannot silently adopt an existing journal.
CREATE TABLE qd_arena.market_launches (
    match_id uuid PRIMARY KEY,
    journal_epoch uuid NOT NULL,
    registration_id uuid NOT NULL UNIQUE,
    registration_confirmed boolean NOT NULL DEFAULT false,
    policy text NOT NULL CHECK (length(policy)>0),
    FOREIGN KEY (match_id,journal_epoch) REFERENCES qd_arena.dispatch_journals(match_id,journal_epoch) ON DELETE RESTRICT
);

-- M13.8a: insert-only local final result, tied to the exact sealed journal.
CREATE TABLE qd_arena.final_results (
    match_id uuid PRIMARY KEY,
    journal_epoch uuid NOT NULL UNIQUE,
    scored_ticks bigint NOT NULL CHECK (scored_ticks BETWEEN 0 AND 3155378975999999999),
    result text NOT NULL CHECK (length(result) BETWEEN 1 AND 32768),
    FOREIGN KEY (match_id,journal_epoch) REFERENCES qd_arena.dispatch_journals(match_id,journal_epoch) ON DELETE RESTRICT
);

-- M13.8b: retrospective sampled equity and risk metrics, one result per sealed match.
CREATE TABLE qd_arena.risk_results (
    match_id uuid PRIMARY KEY REFERENCES qd_arena.final_results(match_id) ON DELETE RESTRICT,
    journal_epoch uuid NOT NULL UNIQUE,
    result text NOT NULL CHECK (length(result) BETWEEN 1 AND 2097152),
    FOREIGN KEY (match_id,journal_epoch) REFERENCES qd_arena.dispatch_journals(match_id,journal_epoch) ON DELETE RESTRICT
);

-- M13.8c: committed completion evidence, tied to both immutable results.
ALTER TABLE qd_arena.final_results ADD UNIQUE (match_id,journal_epoch);
ALTER TABLE qd_arena.risk_results ADD UNIQUE (match_id,journal_epoch);
CREATE TABLE qd_arena.match_completions (
    match_id uuid PRIMARY KEY REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
    journal_epoch uuid NOT NULL UNIQUE,
    completed_ticks bigint NOT NULL CHECK (completed_ticks BETWEEN 0 AND 3155378975999999999),
    FOREIGN KEY (match_id,journal_epoch) REFERENCES qd_arena.final_results(match_id,journal_epoch) ON DELETE RESTRICT,
    FOREIGN KEY (match_id,journal_epoch) REFERENCES qd_arena.risk_results(match_id,journal_epoch) ON DELETE RESTRICT
);
CREATE INDEX arena_history_participant ON qd_arena.arena_participants(competitor_id,match_id);
CREATE INDEX arena_history_completion ON qd_arena.match_completions(completed_ticks DESC,match_id DESC);
