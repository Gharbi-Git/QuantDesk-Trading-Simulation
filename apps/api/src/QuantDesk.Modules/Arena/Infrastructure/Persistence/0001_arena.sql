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
    state integer NOT NULL CHECK (state IN (1,2,3,4,5,6,8)),
    created_ticks bigint NOT NULL CHECK (created_ticks BETWEEN 0 AND 3155378975999999999),
    changed_ticks bigint NOT NULL CHECK (changed_ticks BETWEEN created_ticks AND 3155378975999999999),
    warmup_end_ticks bigint,
    countdown_end_ticks bigint,
    started_ticks bigint,
    trading_end_ticks bigint,
    finalizing_ticks bigint,
    cancelled_ticks bigint,
    version bigint NOT NULL CHECK (version >= 0),
    CHECK (warmup_end_ticks IS NULL OR warmup_end_ticks BETWEEN created_ticks AND 3155378975999999999),
    CHECK (countdown_end_ticks IS NULL OR (warmup_end_ticks IS NOT NULL AND countdown_end_ticks BETWEEN warmup_end_ticks AND 3155378975999999999)),
    CHECK (started_ticks IS NULL OR (countdown_end_ticks IS NOT NULL AND started_ticks BETWEEN countdown_end_ticks AND changed_ticks)),
    CHECK ((started_ticks IS NULL) = (trading_end_ticks IS NULL)),
    CHECK (trading_end_ticks IS NULL OR (trading_end_ticks BETWEEN started_ticks AND 3155378975999999999 AND trading_end_ticks - started_ticks = trading_ticks)),
    CHECK (finalizing_ticks IS NULL OR (trading_end_ticks IS NOT NULL AND finalizing_ticks BETWEEN trading_end_ticks AND changed_ticks)),
    CHECK ((state = 8) = (cancelled_ticks IS NOT NULL)),
    CHECK (cancelled_ticks IS NULL OR cancelled_ticks = changed_ticks),
    CHECK ((state IN (5,6)) = (started_ticks IS NOT NULL)),
    CHECK ((state = 6) = (finalizing_ticks IS NOT NULL)),
    CHECK (state NOT IN (1,2) OR warmup_end_ticks IS NULL),
    CHECK (state NOT IN (3,4,5,6) OR warmup_end_ticks IS NOT NULL),
    CHECK (state <> 3 OR countdown_end_ticks IS NULL),
    CHECK (state NOT IN (4,5,6) OR countdown_end_ticks IS NOT NULL)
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
