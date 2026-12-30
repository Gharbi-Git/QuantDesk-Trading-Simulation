using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

/// <summary>Versioned shared schema and additive room extension. Never adopts or deletes
/// an existing unmarked schema. The smoke runner uses its isolated test DB.</summary>
public static class ArenaSharedSchema
{
    private const string Resource = "QuantDesk.Arena.Schema.V1";
    private static readonly string Sql = LoadSql();
    public static string Marker { get; } = "quantdesk-arena-shared-v1:" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Sql))).ToLowerInvariant();

    public static bool IsSharedDatabase(NpgsqlConnectionStringBuilder settings) =>
        settings.Database == "quantdesk" && settings.Host is "localhost" or "127.0.0.1" or "::1" or "postgres";

    private static bool IsTestDatabase(NpgsqlConnectionStringBuilder settings) =>
        settings.Database == "quantdesk_test" && settings.Host is "localhost" or "127.0.0.1" or "::1";

    private static string LoadSql()
    {
        using var stream = typeof(ArenaSharedSchema).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException("Missing embedded Arena schema.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    public static async Task EnsureAsync(string connectionString, CancellationToken ct = default)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        if (!IsSharedDatabase(settings)) throw new InvalidOperationException("Shared Arena database required.");
        settings.Timeout = 5;
        settings.CommandTimeout = 10;
        await using var c = new NpgsqlConnection(settings.ConnectionString);
        await c.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await ApplyAsync(c, tx, ct);
        await tx.CommitAsync(ct);
    }

    // Caller owns the transaction. Public for the isolated persistence smoke only;
    // HTTP callers never select a database, schema or SQL string.
    public static async Task ApplyAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct = default)
    {
        var settings = new NpgsqlConnectionStringBuilder(c.ConnectionString);
        if ((!IsSharedDatabase(settings) && !IsTestDatabase(settings)) || c.Database != settings.Database)
            throw new InvalidOperationException("Unexpected Arena migration database.");
        await using (var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(6130901)", c, tx))
            await gate.ExecuteNonQueryAsync(ct);
        await using (var exists = new NpgsqlCommand("SELECT to_regnamespace('qd_arena') IS NOT NULL", c, tx))
        {
            if (await exists.ExecuteScalarAsync(ct) is true)
            {
                await VerifyAsync(c, tx, ct);
                await EnsureRoomAsync(c, tx, ct);
                await EnsurePrivateRoomsAsync(c, tx, ct);
                await EnsureForfeitsAsync(c, tx, ct);
                await EnsureEarlyClosureAsync(c, tx, ct);
                await EnsureCompetitiveExtrasAsync(c, tx, ct);
                await EnsureSocialAsync(c, tx, ct);
                return;
            }
        }
        // All DDL and the marker commit together. Existing public tables are only FK targets.
        await using (var ddl = new NpgsqlCommand(Sql, c, tx)) await ddl.ExecuteNonQueryAsync(ct);
        // Marker consists solely of the fixed prefix and lowercase SHA-256 hex.
        await using (var mark = new NpgsqlCommand($"COMMENT ON SCHEMA qd_arena IS '{Marker}'", c, tx))
            await mark.ExecuteNonQueryAsync(ct);
        await VerifyAsync(c, tx, ct);
        await EnsureRoomAsync(c, tx, ct);
        await EnsurePrivateRoomsAsync(c, tx, ct);
        await EnsureForfeitsAsync(c, tx, ct);
        await EnsureEarlyClosureAsync(c, tx, ct);
        await EnsureCompetitiveExtrasAsync(c, tx, ct);
        await EnsureSocialAsync(c, tx, ct);
    }

    // Additive extension: preserve the original V1 resource and schema hash.
    private static async Task EnsureSocialAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var ddl = new NpgsqlCommand("""
            DO $migration$
            BEGIN
                IF to_regclass('qd_arena.social_contacts') IS NULL THEN
                    CREATE TABLE qd_arena.social_contacts (
                        id uuid PRIMARY KEY, sender_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
                        recipient_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
                        state text NOT NULL CHECK (state IN ('Pending','Accepted','Declined','Withdrawn','Removed')),
                        created_ticks bigint NOT NULL,
                        CHECK(sender_id<>recipient_id)
                    );
                    CREATE UNIQUE INDEX social_contacts_live_pair ON qd_arena.social_contacts
                        ((LEAST(sender_id,recipient_id)),(GREATEST(sender_id,recipient_id))) WHERE state IN ('Pending','Accepted');
                    CREATE INDEX social_contacts_recipient ON qd_arena.social_contacts(recipient_id,state);
                    CREATE INDEX social_contacts_sender ON qd_arena.social_contacts(sender_id,state);
                    COMMENT ON TABLE qd_arena.social_contacts IS 'quantdesk-social-contacts-v1';
                ELSIF obj_description('qd_arena.social_contacts'::regclass,'pg_class') IS DISTINCT FROM 'quantdesk-social-contacts-v1' THEN
                    RAISE EXCEPTION 'Unrecognized Arena social contacts schema';
                END IF;
                IF to_regclass('qd_arena.social_challenges') IS NULL THEN
                    CREATE TABLE qd_arena.social_challenges (
                        id uuid PRIMARY KEY, sender_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
                        recipient_id uuid NOT NULL REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
                        rules_version text NOT NULL, sender_auth_version bigint NOT NULL, recipient_auth_version bigint NOT NULL,
                        state text NOT NULL CHECK(state IN ('Pending','Accepted','Declined','Withdrawn','Expired')),
                        created_ticks bigint NOT NULL, expires_ticks bigint NOT NULL,
                        match_id uuid UNIQUE REFERENCES qd_arena.arena_matches(id) ON DELETE CASCADE,
                        CHECK(sender_id<>recipient_id AND expires_ticks>created_ticks),
                        CHECK((state='Accepted')=(match_id IS NOT NULL))
                    );
                    CREATE UNIQUE INDEX social_challenges_live_pair ON qd_arena.social_challenges
                        ((LEAST(sender_id,recipient_id)),(GREATEST(sender_id,recipient_id))) WHERE state='Pending';
                    CREATE INDEX social_challenges_recipient ON qd_arena.social_challenges(recipient_id,state,expires_ticks);
                    CREATE INDEX social_challenges_sender ON qd_arena.social_challenges(sender_id,state,expires_ticks);
                    COMMENT ON TABLE qd_arena.social_challenges IS 'quantdesk-social-challenges-v1';
                ELSIF obj_description('qd_arena.social_challenges'::regclass,'pg_class') IS DISTINCT FROM 'quantdesk-social-challenges-v1' THEN
                    RAISE EXCEPTION 'Unrecognized Arena social challenges schema';
                END IF;
            END; $migration$;
            """, c, tx);
        await ddl.ExecuteNonQueryAsync(ct);
    }

    private static async Task EnsureCompetitiveExtrasAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var ddl = new NpgsqlCommand("""
            DO $migration$
            BEGIN
                IF to_regclass('qd_arena.rematch_intents') IS NULL THEN
                    CREATE TABLE qd_arena.rematch_intents (
                        source_match_id uuid PRIMARY KEY REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
                        expires_ticks bigint NOT NULL CHECK (expires_ticks BETWEEN 0 AND 3155378975999999999),
                        first_accepted boolean NOT NULL DEFAULT false,
                        second_accepted boolean NOT NULL DEFAULT false,
                        declined boolean NOT NULL DEFAULT false,
                        next_match_id uuid UNIQUE REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
                        CHECK (next_match_id IS NULL OR (first_accepted AND second_accepted AND NOT declined AND next_match_id<>source_match_id))
                    );
                    COMMENT ON TABLE qd_arena.rematch_intents IS 'quantdesk-rematch-v1';
                ELSIF obj_description('qd_arena.rematch_intents'::regclass,'pg_class') IS DISTINCT FROM 'quantdesk-rematch-v1' THEN
                    RAISE EXCEPTION 'Unrecognized Arena rematch schema';
                END IF;
                IF to_regclass('qd_arena.profile_visibility') IS NULL THEN
                    CREATE TABLE qd_arena.profile_visibility (
                        user_id uuid PRIMARY KEY REFERENCES public.utilisateurs(id) ON DELETE CASCADE,
                        share_avatar boolean NOT NULL DEFAULT false,
                        share_career boolean NOT NULL DEFAULT false
                    );
                    COMMENT ON TABLE qd_arena.profile_visibility IS 'quantdesk-profile-visibility-v1';
                ELSIF obj_description('qd_arena.profile_visibility'::regclass,'pg_class') IS DISTINCT FROM 'quantdesk-profile-visibility-v1' THEN
                    RAISE EXCEPTION 'Unrecognized Arena profile visibility schema';
                END IF;
            END; $migration$;
            """,c,tx);
        await ddl.ExecuteNonQueryAsync(ct);
    }

    private static async Task EnsureEarlyClosureAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        // Keep the V1 schema resource and marker unchanged. Replace only its known
        // finalization time constraint; the repository still requires forfeit evidence.
        await using var ddl = new NpgsqlCommand("""
            DO $migration$
            DECLARE legacy_name text; legacy_count integer;
            BEGIN
              IF EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid='qd_arena.arena_matches'::regclass AND conname='qd_arena_effective_finalizing_v2') THEN
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid='qd_arena.arena_matches'::regclass AND conname='qd_arena_effective_finalizing_v2' AND contype='c' AND convalidated AND pg_get_constraintdef(oid) LIKE '%finalizing_ticks > started_ticks%' AND pg_get_constraintdef(oid) LIKE '%finalizing_ticks <= changed_ticks%') THEN
                  RAISE EXCEPTION 'Unrecognized effective finalization constraint';
                END IF;
                RETURN;
              END IF;
              SELECT count(*), min(conname::text) INTO legacy_count, legacy_name
              FROM pg_constraint WHERE conrelid='qd_arena.arena_matches'::regclass AND contype='c'
                AND pg_get_constraintdef(oid) LIKE '%finalizing_ticks IS NULL%'
                AND pg_get_constraintdef(oid) LIKE '%finalizing_ticks >= trading_end_ticks%'
                AND pg_get_constraintdef(oid) LIKE '%finalizing_ticks <= changed_ticks%';
              IF legacy_count <> 1 THEN RAISE EXCEPTION 'Unrecognized Arena finalization constraint'; END IF;
              EXECUTE format('ALTER TABLE qd_arena.arena_matches DROP CONSTRAINT %I',legacy_name);
              ALTER TABLE qd_arena.arena_matches ADD CONSTRAINT qd_arena_effective_finalizing_v2
                CHECK (finalizing_ticks IS NULL OR (trading_end_ticks IS NOT NULL AND finalizing_ticks > started_ticks AND finalizing_ticks <= changed_ticks));
            END; $migration$;
            """,c,tx);
        await ddl.ExecuteNonQueryAsync(ct);
    }

    private static async Task EnsureForfeitsAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var exists = new NpgsqlCommand("SELECT to_regclass('qd_arena.match_forfeits') IS NOT NULL",c,tx);
        if (await exists.ExecuteScalarAsync(ct) is false)
        {
            await using var ddl = new NpgsqlCommand("""
                CREATE TABLE qd_arena.match_forfeits (
                    match_id uuid PRIMARY KEY REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
                    forfeiter_id uuid NOT NULL,
                    reason text NOT NULL CHECK (reason IN ('Surrender','Abandonment')),
                    decided_ticks bigint NOT NULL CHECK (decided_ticks BETWEEN 0 AND 3155378975999999999),
                    FOREIGN KEY (match_id,forfeiter_id) REFERENCES qd_arena.arena_participants(match_id,competitor_id) ON DELETE RESTRICT
                );
                COMMENT ON TABLE qd_arena.match_forfeits IS 'quantdesk-arena-forfeit-v1';
                """,c,tx);
            await ddl.ExecuteNonQueryAsync(ct);
        }
        await using var marker = new NpgsqlCommand("SELECT obj_description(to_regclass('qd_arena.match_forfeits')::oid, 'pg_class')",c,tx);
        if (await marker.ExecuteScalarAsync(ct) is not "quantdesk-arena-forfeit-v1")
            throw new InvalidOperationException("Unrecognized Arena forfeiture extension.");
    }

    private static async Task EnsurePrivateRoomsAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var exists = new NpgsqlCommand("SELECT to_regclass('qd_arena.private_room_tickets') IS NOT NULL",c,tx);
        if (await exists.ExecuteScalarAsync(ct) is false)
        {
            await using var ddl = new NpgsqlCommand("""
                CREATE TABLE qd_arena.private_room_tickets (
                    request_id uuid PRIMARY KEY REFERENCES qd_arena.matchmaking_tickets(request_id) ON DELETE RESTRICT,
                    room_code uuid NOT NULL REFERENCES qd_arena.matchmaking_tickets(request_id) ON DELETE RESTRICT
                );
                COMMENT ON TABLE qd_arena.private_room_tickets IS 'quantdesk-arena-private-rooms-v1';
                """,c,tx);
            await ddl.ExecuteNonQueryAsync(ct);
        }
        await using var marker = new NpgsqlCommand("SELECT obj_description(to_regclass('qd_arena.private_room_tickets')::oid, 'pg_class')",c,tx);
        if (await marker.ExecuteScalarAsync(ct) is not "quantdesk-arena-private-rooms-v1")
            throw new InvalidOperationException("Unrecognized Arena private room extension.");
    }

    private const string RoomMarker = "quantdesk-arena-room-v1";
    private static async Task EnsureRoomAsync(NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var check = new NpgsqlCommand("SELECT to_regclass('qd_arena.room_intents') IS NOT NULL", c, tx);
        if (await check.ExecuteScalarAsync(ct) is false)
        {
            await using var ddl = new NpgsqlCommand("""
                CREATE TABLE qd_arena.room_intents (
                    match_id uuid PRIMARY KEY REFERENCES qd_arena.arena_matches(id) ON DELETE RESTRICT,
                    first_ready boolean NOT NULL DEFAULT false,
                    second_ready boolean NOT NULL DEFAULT false,
                    first_version bigint NOT NULL DEFAULT 0 CHECK (first_version >= 0),
                    second_version bigint NOT NULL DEFAULT 0 CHECK (second_version >= 0)
                );
                COMMENT ON TABLE qd_arena.room_intents IS 'quantdesk-arena-room-v1';
                """, c, tx);
            await ddl.ExecuteNonQueryAsync(ct);
        }
        await using var marker = new NpgsqlCommand("SELECT obj_description(to_regclass('qd_arena.room_intents')::oid, 'pg_class')", c, tx);
        if (await marker.ExecuteScalarAsync(ct) is not string value || value != RoomMarker)
            throw new InvalidOperationException("Unrecognized Arena room extension.");
    }

    internal static async Task VerifyAsync(NpgsqlConnection c, NpgsqlTransaction? tx, CancellationToken ct)
    {
        await using (var marker = new NpgsqlCommand("SELECT obj_description(to_regnamespace('qd_arena')::oid, 'pg_namespace')", c, tx))
            if (await marker.ExecuteScalarAsync(ct) is not string value || value != Marker)
                throw new InvalidOperationException("Arena schema is missing or has an unrecognized migration marker.");
        await using (var version = new NpgsqlCommand("SELECT version FROM qd_arena.schema_version WHERE singleton", c, tx))
            if (await version.ExecuteScalarAsync(ct) is not 1)
                throw new InvalidOperationException("Unexpected shared Arena schema version.");
        await using var tables = new NpgsqlCommand("""
            SELECT count(*) FROM information_schema.tables WHERE table_schema='qd_arena' AND table_type='BASE TABLE'
            AND table_name IN ('schema_version','arena_matches','arena_participants','matchmaking_tickets',
                'readiness_confirmations','liquidity_accounts','order_admissions','dispatch_journals','dispatch_intents',
                'settlement_checkpoints','cancellation_intents','market_cycles','market_launches','final_results','risk_results','match_completions')
            """, c, tx);
        if (await tables.ExecuteScalarAsync(ct) is not 16L)
            throw new InvalidOperationException("Shared Arena schema is incomplete.");
    }
}
