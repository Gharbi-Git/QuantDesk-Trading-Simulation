using Npgsql;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;

if (args.Length != 1) throw new ArgumentException("Expected migration path.");
var raw = Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING");
var settings = string.IsNullOrWhiteSpace(raw)
    ? new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = 5433, Database = "quantdesk_test", Username = "qd_app", Password = Environment.GetEnvironmentVariable("QD_ARENA_TEST_PASSWORD") ?? throw new InvalidOperationException("Missing test password.") }
    : new NpgsqlConnectionStringBuilder(raw);
if (settings.Database != "quantdesk_test" || settings.Host is not ("127.0.0.1" or "localhost" or "::1"))
    throw new InvalidOperationException("Local quantdesk_test only.");
settings.Pooling = false;
settings.Multiplexing = false;
var connectionString = settings.ConnectionString;
await using var maintenance = new NpgsqlConnection(connectionString);
await maintenance.OpenAsync();
await using (var lease = new NpgsqlCommand("SELECT pg_try_advisory_lock(6130201)", maintenance))
    Require(await lease.ExecuteScalarAsync() is true, "Another Arena smoke owns the lease.");
bool createdSchema = false;
try
{
    await using (var exists = new NpgsqlCommand("SELECT to_regnamespace('qd_arena') IS NOT NULL", maintenance))
        Require(await exists.ExecuteScalarAsync() is false, "Refusing existing qd_arena schema. No cleanup performed.");
    await using (var tx = await maintenance.BeginTransactionAsync())
    {
        await ArenaSharedSchema.ApplyAsync(maintenance, tx);
        await tx.CommitAsync();
        createdSchema = true;
    }
    await using (var tx = await maintenance.BeginTransactionAsync())
    {
        await ArenaSharedSchema.ApplyAsync(maintenance, tx); // retry must be non-destructive
        await using (var removeMarker = new NpgsqlCommand("COMMENT ON SCHEMA qd_arena IS NULL", maintenance, tx))
            await removeMarker.ExecuteNonQueryAsync();
        await Expect<InvalidOperationException>(() => ArenaSharedSchema.ApplyAsync(maintenance, tx));
        await tx.RollbackAsync(); // original marker restored
    }
    Console.WriteLine("PASS: versioned schema provisioning, idempotent retry and unmarked schema refusal");
    var repo = new ArenaMatchRepository(connectionString);
    var t = new DateTimeOffset(2026,11,29,12,0,0,TimeSpan.Zero).AddTicks(7);
    var rules = new ArenaRules("review-v1", 10000.25m, TimeSpan.FromSeconds(5).Add(TimeSpan.FromTicks(3)), TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(10));
    ArenaMatch Fresh(ArenaMode mode = ArenaMode.PvP, Guid? session = null) => new(Guid.NewGuid(), session ?? Guid.NewGuid(), mode, rules, t);
    var match = Fresh(ArenaMode.PvBot);
    var a = ArenaCompetitor.Human(Guid.NewGuid());
    var b = ArenaCompetitor.Bot(Guid.NewGuid(), Guid.NewGuid());
    var accountA = Guid.NewGuid(); var accountB = Guid.NewGuid();
    Require(await repo.ReadAsync(match.Id) is null, "Missing match lookup.");
    var initial = await repo.CreateAsync(match);
    Require(initial.Version == 0, "Initial version.");
    await ExpectSql("23505", async () => { await repo.CreateAsync(Fresh(session:match.SessionId)); });
    var current = await repo.UpdateAsync(match.Id, 0, m => { m.Join(a,t.AddTicks(1)); m.AttachTradingAccount(a.Id,accountA,t.AddTicks(2)); m.MarkReady(a.Id,t.AddTicks(3)); });
    var read = await new ArenaMatchRepository(connectionString).ReadAsync(match.Id) ?? throw new Exception("Missing persisted match.");
    Require(read.Version == 1 && read.Match.State == ArenaMatchState.Waiting && read.Match.Participants.Single().IsReady && read.Match.LastChangedAtUtc == t.AddTicks(3), "Partial readiness round trip.");
    current = await repo.UpdateAsync(match.Id,current.Version,m => { m.Join(b,t.AddTicks(4)); m.AttachTradingAccount(b.Id,accountB,t.AddTicks(5)); m.MarkReady(b.Id,t.AddTicks(6)); });
    Require(current.Match.State == ArenaMatchState.Ready, "Ready state.");
    var other = Fresh(); await repo.CreateAsync(other);
    await ExpectSql("23505", async () => { await repo.UpdateAsync(other.Id,0,m => { m.Join(ArenaCompetitor.Human(Guid.NewGuid()),t); m.AttachTradingAccount(m.Participants[0].Competitor.Id,accountA,t); }); });
    var otherRead = (await repo.ReadAsync(other.Id))!;
    Require(otherRead.Version == 0 && otherRead.Match.Participants.Count == 0, "Cross-match account conflict must roll back entire update.");
    await Expect<ArenaConcurrencyException>(async () => { await repo.UpdateAsync(match.Id,0,m => m.CancelBeforeStart(t.AddSeconds(1))); });
    Console.WriteLine("PASS: committed round trip, exact UTC ticks, unique session/account, atomic rollback and stale version rejection");

    var warm = t.AddSeconds(1);
    current = await repo.UpdateAsync(match.Id,current.Version,m => m.BeginWarmup(warm));
    current = await repo.UpdateAsync(match.Id,current.Version,m => m.BeginCountdown(m.WarmupEndsAtUtc!.Value));
    current = await repo.UpdateAsync(match.Id,current.Version,m => m.Start(m.CountdownEndsAtUtc!.Value));
    read = (await new ArenaMatchRepository(connectionString).ReadAsync(match.Id))!;
    Require(read.Match.State == ArenaMatchState.Running && read.Match.Rules.StartingCash == 10000.25m && read.Match.Participants[1].Competitor.StrategyId == b.StrategyId && read.Match.StartedAtUtc == current.Match.StartedAtUtc && read.Match.TradingEndsAtUtc == current.Match.TradingEndsAtUtc, "Running reconstruction.");
    Require(read.Match.IsTradingWindowOpen(read.Match.StartedAtUtc!.Value) && !read.Match.IsTradingWindowOpen(read.Match.TradingEndsAtUtc!.Value), "Deadline predicate.");
    await Expect<InvalidOperationException>(async () => { await repo.UpdateAsync(match.Id,read.Version,m => m.BeginFinalization(m.TradingEndsAtUtc!.Value.AddTicks(-1))); });
    current = await repo.UpdateAsync(match.Id,read.Version,m => m.BeginFinalization(m.TradingEndsAtUtc!.Value));
    read = (await repo.ReadAsync(match.Id))!;
    Require(read.Version == current.Version && read.Match.State == ArenaMatchState.Finalizing && read.Match.FinalizingAtUtc == current.Match.FinalizingAtUtc, "Finalizing round trip.");
    var cancelled = Fresh(ArenaMode.BotBot); await repo.CreateAsync(cancelled);
    await repo.UpdateAsync(cancelled.Id,0,m => m.CancelBeforeStart(t.AddTicks(2)));
    Require((await repo.ReadAsync(cancelled.Id))!.Match.State == ArenaMatchState.Cancelled, "Cancelled round trip.");
    Console.WriteLine("PASS: timed lifecycle reconstruction, deadline fencing, bot identity and cancellation");

    var race = Fresh(); await repo.CreateAsync(race);
    using var barrier = new Barrier(2);
    async Task<bool> JoinRace()
    {
        try
        {
            await repo.UpdateAsync(race.Id,0,m => { m.Join(ArenaCompetitor.Human(Guid.NewGuid()),t); if (!barrier.SignalAndWait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Race barrier timed out."); });
            return true;
        }
        catch (ArenaConcurrencyException) { return false; }
    }
    var results = await Task.WhenAll(Task.Run(JoinRace),Task.Run(JoinRace));
    read = (await repo.ReadAsync(race.Id))!;
    Require(results.Count(x => x) == 1 && read.Version == 1 && read.Match.Participants.Count == 1, "Concurrent lost update protection.");
    await repo.UpdateAsync(race.Id,read.Version,m => m.Join(ArenaCompetitor.Human(Guid.NewGuid()),t));
    Require((await repo.ReadAsync(race.Id))!.Match.Participants.Count == 2, "Reload and retry.");
    Console.WriteLine("PASS: concurrent competing joins, exactly one version wins, reload and retry");
    // A trusted writer cannot rely on the repository to repair inconsistent snapshots.
    await using (var corrupt = new NpgsqlCommand("UPDATE qd_arena.arena_matches SET state=2 WHERE id=@id",maintenance))
    {
        corrupt.Parameters.AddWithValue("id",race.Id); await corrupt.ExecuteNonQueryAsync();
    }
    await Expect<InvalidOperationException>(async () => { await repo.ReadAsync(race.Id); });
    Console.WriteLine("PASS: invalid persisted aggregate fails closed");
    await ArenaCreationSmoke.RunAsync(connectionString);
    await ArenaAccountFundingSmoke.RunAsync(connectionString);
    await ArenaMatchmakingSmoke.RunAsync(connectionString);
    await ArenaSocialSmoke.RunAsync(connectionString);
    await ArenaPvpActivationSmoke.RunAsync(connectionString);
    await ArenaPvpOrderAdmissionSmoke.RunAsync(connectionString);
    await ArenaDispatchSmoke.RunAsync(connectionString);
    await ArenaSettlementSmoke.RunAsync(connectionString);
    await ArenaSettlementSmoke.RunAsync(connectionString, cancellation: true);
    await ArenaSettlementSmoke.RunAsync(connectionString, closure: true);
    await ArenaLiquidityAccountSmoke.RunAsync(connectionString);
    await ArenaSettlementSmoke.RunAsync(connectionString, liquidity: true);
    await ArenaSettlementSmoke.RunAsync(connectionString, refresh: true);
    await ArenaSettlementSmoke.RunAsync(connectionString, blockedRefresh: true);
    await ArenaSettlementSmoke.RunAsync(connectionString, marketRunner: true);
    await ArenaSettlementSmoke.RunAsync(connectionString, marketRunner: true, scoreTrade: true);
    await ArenaSettlementSmoke.RunAsync(connectionString, marketRunner: true, scoreTrade: true, forfeitReason: "Surrender");
    await ArenaSettlementSmoke.RunAsync(connectionString, marketRunner: true, scoreTrade: true, forfeitReason: "Abandonment");
}
finally
{
    if (createdSchema)
    {
        await using var cleanup = new NpgsqlCommand("DROP SCHEMA qd_arena CASCADE",maintenance);
        await cleanup.ExecuteNonQueryAsync();
    }
}
Console.WriteLine("M13 ARENA PERSISTENCE SMOKE PASSED - TEST SCHEMA REMOVED");

static void Require(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }
static async Task Expect<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name);
}
static async Task ExpectSql(string state,Func<Task> action)
{
    try { await action(); } catch (PostgresException e) when (e.SqlState == state) { return; }
    throw new InvalidOperationException("Expected SQLSTATE " + state);
}
