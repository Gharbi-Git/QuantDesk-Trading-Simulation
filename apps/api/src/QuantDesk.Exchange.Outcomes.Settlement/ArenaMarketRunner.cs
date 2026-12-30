using System.Text.Json;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using W = QuantDesk.Contracts.V1.Exchange;

namespace QuantDesk.Exchange.Outcomes.Settlement;

public sealed record ArenaMarketLaunch(Guid MatchId, Guid JournalEpoch, Guid RegistrationId, ArenaTransportScope Scope)
{
    // Arguments only; operator must choose protected persistent path and TLS directory.
    // Never automatically replace a lost journal with a new journal of the same epoch.
    public string[] EngineArguments(bool create, string journalPath, string tlsDirectory)
    {
        if (string.IsNullOrWhiteSpace(journalPath) || string.IsNullOrWhiteSpace(tlsDirectory)) throw new ArgumentException("Paths required.");
        return [create ? "--create-secure-arena-liquidity" : "--open-secure-arena-liquidity", journalPath,
            ExchangeWire.Id(JournalEpoch), tlsDirectory, ExchangeWire.Id(Scope.SessionId), ExchangeWire.Id(Scope.FirstAccountId),
            ExchangeWire.Id(Scope.SecondAccountId), Scope.StartsAtMicros.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Scope.EndsAtMicros.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ExchangeWire.Id(Scope.LiquidityAccountId!.Value), Scope.LiquidityInstrumentId!, "--max-commands=2048"];
    }
}

public sealed class ArenaMarketBusyException() : InvalidOperationException("Market step already running.");

public sealed record ArenaMarketRunStep(ArenaQuoteRefreshReport? Refresh, ArenaClosureReport? Closure);

/// <summary>Single-match local review runner. Explicit invocation, no API registration or
/// process supervision. Exclusive trusted writers and a persistent authenticated engine required.
/// Faults stop the loop; retry with the same persisted launch and journal, never a new epoch.</summary>
public sealed class ArenaMarketRunner(string connectionString, TimeProvider clock, ArenaMarketPolicy policy, Func<Guid,DateTimeOffset,DateTimeOffset,int?>? abandonedSlot = null)
{
    private readonly ArenaMatchRepository repo = new(connectionString, allowSharedLobby: true);
    private const int JournalCapacity = 2048;
    private const int ParticipantHeadroom = 256;

    public static void RequireBudget(ArenaTransportScope scope, ArenaMarketPolicy policy)
    {
        scope.Validate(); policy.Validate();
        if (scope.LiquidityAccountId is null) throw new InvalidOperationException("Maker scope required.");
        var start = ExchangeWire.ToUtc(scope.StartsAtMicros); var end = ExchangeWire.ToUtc(scope.EndsAtMicros);
        long ticks = 1L + policy.StepAt(start, end, end.AddTicks(-1));
        // At most 2*Levels submissions and as many cancels per tick, plus registration.
        if (1 + 4L * policy.Levels * ticks + ParticipantHeadroom > JournalCapacity)
            throw new InvalidOperationException("Market schedule exceeds bounded journal budget; reduce depth or refresh frequency.");
    }

    public Task<ArenaMarketLaunch> PrepareAsync(Guid matchId, CancellationToken ct = default)
        => PrepareCoreAsync(matchId, false, ct);

    // This projects the future scope on a detached aggregate; no persisted state
    // becomes Running and no financial orders may be admitted during countdown.
    public Task<ArenaMarketLaunch> PrepareBeforeStartAsync(Guid matchId, CancellationToken ct = default)
        => PrepareCoreAsync(matchId, true, ct);

    private async Task<ArenaMarketLaunch> PrepareCoreAsync(Guid matchId, bool beforeStart, CancellationToken ct)
    {
        ExchangeWire.Id(matchId);
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        await using (var q = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", c, tx))
        {
            q.Parameters.AddWithValue("id", matchId);
            if (await q.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Match not found.");
        }
        var match = (await ArenaMatchRepository.ReadCoreAsync(c, tx, matchId, ct)
            ?? throw new KeyNotFoundException("Match not found.")).Match;
        DateTimeOffset? scheduled = null;
        if (beforeStart)
        {
            if (match.State != ArenaMatchState.Countdown) throw new InvalidOperationException("Countdown required.");
            scheduled = match.CountdownEndsAtUtc ?? throw new InvalidOperationException("Countdown deadline required.");
            var now = clock.GetUtcNow();
            if (now.Offset != TimeSpan.Zero || now < match.LastChangedAtUtc) throw new InvalidOperationException("Invalid market clock.");
            match.Start(scheduled.Value); // projection only
        }
        else if (match.State is not (ArenaMatchState.Running or ArenaMatchState.Finalizing))
            throw new InvalidOperationException("Started match required.");
        var scope = await ArenaOrderDispatcher.ScopeForAsync(c,tx,match,ct);
        RequireBudget(scope, policy);
        var maker = await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct) ?? throw new InvalidOperationException("Funded maker required.");
        await ArenaFinancialScope.RequireMakerIdentityAsync(c,tx,maker,ct);
        string config = JsonSerializer.Serialize(policy);
        await using (var q = new NpgsqlCommand("SELECT opening_price FROM qd_arena.liquidity_accounts WHERE match_id=@id",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId);
            if (await q.ExecuteScalarAsync(ct) is not decimal opening || opening != policy.ReferenceAt(0)/10000m)
                throw new InvalidOperationException("Market reference differs from funded opening price.");
        }
        ArenaMarketLaunch? prior = null;
        await using (var q = new NpgsqlCommand("SELECT journal_epoch,registration_id,policy FROM qd_arena.market_launches WHERE match_id=@id",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId);
            await using var r = await q.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                if (r.GetString(2)!=config) throw new InvalidOperationException("Immutable launch policy conflict.");
                prior = new(matchId,r.GetGuid(0),r.GetGuid(1),scope);
            }
        }
        if (prior is not null) { await tx.CommitAsync(ct); return prior; }
        if (scheduled is DateTimeOffset start)
        {
            var now = clock.GetUtcNow();
            if (now.Offset != TimeSpan.Zero || now >= start)
                throw new InvalidOperationException("Cannot create a prepared launch after countdown.");
        }
        else ArenaPvpOrderPolicy.RequireOpen(match,clock.GetUtcNow());
        var launch = new ArenaMarketLaunch(matchId,Guid.NewGuid(),Guid.NewGuid(),scope);
        await using (var q = new NpgsqlCommand("INSERT INTO qd_arena.dispatch_journals(match_id,journal_epoch) VALUES (@id,@epoch) ON CONFLICT(match_id) DO NOTHING",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",launch.JournalEpoch);
            if (await q.ExecuteNonQueryAsync(ct)!=1) throw new InvalidOperationException("Existing journal cannot be adopted by a new launch.");
        }
        await using (var q = new NpgsqlCommand("INSERT INTO qd_arena.market_launches(match_id,journal_epoch,registration_id,policy) VALUES (@id,@epoch,@reg,@policy)",c,tx))
        {
            q.Parameters.AddWithValue("id",matchId); q.Parameters.AddWithValue("epoch",launch.JournalEpoch);
            q.Parameters.AddWithValue("reg",launch.RegistrationId); q.Parameters.AddWithValue("policy",config);
            await q.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct); return launch;
    }

    /// <summary>Authenticate and register the book before countdown ends. The operator
    /// must have opened the exact persistent native journal using the launch descriptor.</summary>
    public async Task RegisterBeforeStartAsync(Guid matchId, IArenaMarketTransport exchange, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        var launch = await PrepareBeforeStartAsync(matchId, ct);
        RequireTransport(launch, exchange);
        var snapshot = await repo.ReadAsync(matchId, ct) ?? throw new KeyNotFoundException("Match not found.");
        if (snapshot.Match.State != ArenaMatchState.Countdown || snapshot.Match.CountdownEndsAtUtc is not DateTimeOffset deadline)
            throw new InvalidOperationException("Countdown required.");
        var now = clock.GetUtcNow();
        if (now.Offset != TimeSpan.Zero || now < snapshot.Match.LastChangedAtUtc || now >= deadline)
            throw new InvalidOperationException("Pre-start registration deadline reached.");
        await RegisterAsync(launch, exchange, true, ct, deadline, requirePristine: true);
    }

    /// <summary>Advance the exact scheduled window only after the registered book
    /// is reverified. No registration or new journal creation is allowed here.</summary>
    public async Task<ArenaMatchSnapshot> StartPreparedAsync(Guid matchId, IArenaMarketTransport exchange, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        var snapshot = await repo.ReadAsync(matchId, ct) ?? throw new KeyNotFoundException("Match not found.");
        if (snapshot.Match.State != ArenaMatchState.Countdown || snapshot.Match.CountdownEndsAtUtc is not DateTimeOffset deadline)
            throw new InvalidOperationException("Countdown required.");
        var now = clock.GetUtcNow();
        if (now.Offset != TimeSpan.Zero || now < deadline || now - deadline > TimeSpan.FromSeconds(1))
            throw new InvalidOperationException("Prepared start outside the local scheduler tolerance.");
        var launch = await PrepareBeforeStartAsync(matchId, ct);
        RequireTransport(launch, exchange);
        await RegisterAsync(launch, exchange, false, ct, requirePristine: true, requireConfirmed: true);
        return await new ArenaPvpActivationService(repo, clock).StartPreparedAsync(matchId, snapshot.Version, launch.JournalEpoch, ct);
    }

    private static void RequireTransport(ArenaMarketLaunch launch, IArenaMarketTransport exchange)
    {
        if (exchange.Scope != launch.Scope || exchange.JournalEpoch != launch.JournalEpoch)
            throw new InvalidOperationException("Wrong launch scope or journal epoch.");
    }

    public async Task<ArenaMarketRunStep> StepAsync(Guid matchId, IArenaMarketTransport exchange, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        await using var guard = await repo.OpenAsync(ct); await using var lease = await guard.BeginTransactionAsync(ct);
        await using (var q = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(hashtextextended(@key,0))",guard,lease))
        {
            q.Parameters.AddWithValue("key",$"qd-arena-market-run:{matchId:D}");
            if (await q.ExecuteScalarAsync(ct) is not true) throw new ArenaMarketBusyException();
        }
        var launch = await PrepareAsync(matchId,ct);
        if (exchange.Scope != launch.Scope || exchange.JournalEpoch != launch.JournalEpoch)
            throw new InvalidOperationException("Wrong launch scope or journal epoch.");
        var snapshot = await repo.ReadAsync(matchId,ct) ?? throw new KeyNotFoundException("Match not found.");
        var now = clock.GetUtcNow();
        if (now.Offset != TimeSpan.Zero || now < snapshot.Match.LastChangedAtUtc) throw new InvalidOperationException("Invalid market clock.");
        var start = ExchangeWire.ToUtc(launch.Scope.StartsAtMicros); var end = ExchangeWire.ToUtc(launch.Scope.EndsAtMicros);
        if (now < start) return new(null,null);
        // Always authenticate and validate the stable registration before refresh. An empty
        // expired journal can close without creating a book; a nonempty foreign journal cannot.
        await RegisterAsync(launch,exchange,now < end && snapshot.Match.State == ArenaMatchState.Running,ct);
        ArenaMarketRunStep result;
        now = clock.GetUtcNow();
        if (now.Offset != TimeSpan.Zero || now < snapshot.Match.LastChangedAtUtc) throw new InvalidOperationException("Invalid market clock.");
        var forfeiture = await ArenaForfeitStore.ReadCoreAsync(guard,lease,matchId,ct);
        if (forfeiture is null && snapshot.Match.IsTradingWindowOpen(now) && abandonedSlot?.Invoke(matchId,snapshot.Match.StartedAtUtc!.Value,now) is int slot)
        {
            var absent = snapshot.Match.Participants.Single(p=>p.Slot==slot);
            forfeiture = await ArenaForfeitStore.RecordCoreAsync(guard,lease,snapshot.Match,absent.Competitor.Id,"Abandonment",now,ct);
            // Never freeze native state until the irreversible adjudication commits.
            await lease.CommitAsync(ct);
            return new(null,null);
        }
        if (forfeiture is not null && snapshot.Match.State == ArenaMatchState.Running && exchange is IArenaEarlyFreezeTransport early)
        {
            var cutoff = ExchangeWire.ToUtc(await early.FreezeAsync(ct));
            now = clock.GetUtcNow();
            if (cutoff < end)
            {
                if (cutoff.UtcTicks < forfeiture.DecidedTicks || cutoff <= start) throw new InvalidDataException("Native cutoff predates forfeiture.");
                if (now < cutoff) { await lease.CommitAsync(ct); return new(null,null); }
                snapshot = await repo.UpdateAsync(matchId,snapshot.Version,m=>m.BeginForfeitFinalization(cutoff),ct);
            }
        }
        if (snapshot.Match.State == ArenaMatchState.Running && now >= snapshot.Match.TradingEndsAtUtc!.Value)
            snapshot = await repo.UpdateAsync(matchId,snapshot.Version,m=>m.BeginFinalization(now),ct);
        if (snapshot.Match.State == ArenaMatchState.Finalizing)
            result = new(null,await new ArenaClosureCoordinator(connectionString,exchange,clock).CloseAsync(matchId,ct));
        else if (forfeiture is null && now >= start && now < end)
            result = new(await new ArenaQuoteRefreshCoordinator(connectionString,exchange,clock,policy).RefreshAsync(matchId,ct),null);
        else result = new(null,null); // native microsecond window may end just before domain deadline
        await lease.CommitAsync(ct); return result;
    }

    private async Task RegisterAsync(ArenaMarketLaunch launch, IArenaMarketTransport exchange, bool allowCreate, CancellationToken ct,
        DateTimeOffset? registrationDeadline = null, bool requirePristine = false, bool requireConfirmed = false)
    {
        var book = new W.BookKey { SessionId=ExchangeWire.Id(launch.Scope.SessionId), InstrumentId=launch.Scope.LiquidityInstrumentId! };
        await using var c = await repo.OpenAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        bool registeredBefore;
        await using (var q = new NpgsqlCommand("SELECT registration_confirmed FROM qd_arena.market_launches WHERE match_id=@id AND journal_epoch=@epoch FOR UPDATE",c,tx))
        {
            q.Parameters.AddWithValue("id",launch.MatchId); q.Parameters.AddWithValue("epoch",launch.JournalEpoch);
            if (await q.ExecuteScalarAsync(ct) is not bool confirmed) throw new InvalidOperationException("Missing market launch.");
            registeredBefore=confirmed;
        }
        if (requireConfirmed && !registeredBefore) throw new InvalidOperationException("Registration was not confirmed before start.");
        var receipt = await exchange.GetCommandReceiptAsync(launch.RegistrationId,ct);
        if (receipt is null)
        {
            if (registeredBefore) throw new InvalidOperationException("Confirmed registration missing; do not recreate the journal.");
            var head = await exchange.GetDeliveryBatchAsync(0,1,ct);
            OutcomeWire.ValidateDelivery(head,launch.JournalEpoch,0,1);
            if (head.HighWatermark!=0 || head.Records.Count!=0) throw new InvalidOperationException("Journal lacks expected initial registration.");
            if (!allowCreate) { await tx.CommitAsync(ct); return; }
            receipt = await exchange.RegisterBookAsync(launch.RegistrationId,book,ct);
        }
        OutcomeWire.ValidateReceipt(receipt,launch.JournalEpoch,launch.RegistrationId);
        if (OutcomeWire.Sequence(receipt.Record)!=1 || receipt.Record.Accepted?.Registered?.Book is not W.BookKey registered || !registered.Equals(book))
            throw new InvalidOperationException("Expected initial accepted book registration.");
        var first = await exchange.GetDeliveryBatchAsync(0,1,ct);
        OutcomeWire.ValidateDelivery(first,launch.JournalEpoch,0,1);
        if (first.Records.Count!=1 || !first.Records[0].Equals(receipt.Record) || (requirePristine && first.HighWatermark != 1))
            throw new InvalidOperationException("Registration delivery mismatch or non-pristine prepared journal.");
        if (registrationDeadline is DateTimeOffset deadline)
        {
            var now = clock.GetUtcNow();
            if (now.Offset != TimeSpan.Zero || now >= deadline)
                throw new InvalidOperationException("Registration was not verified before countdown ended.");
        }
        if (!registeredBefore)
        {
            await using var q=new NpgsqlCommand("UPDATE qd_arena.market_launches SET registration_confirmed=true WHERE match_id=@id AND journal_epoch=@epoch",c,tx);
            q.Parameters.AddWithValue("id",launch.MatchId); q.Parameters.AddWithValue("epoch",launch.JournalEpoch);
            if (await q.ExecuteNonQueryAsync(ct)!=1) throw new InvalidOperationException("Registration acknowledgement conflict.");
        }
        await tx.CommitAsync(ct);
    }

    public async Task<ArenaClosureReport> RunAsync(Guid matchId, IArenaMarketTransport exchange, CancellationToken ct = default)
    {
        // A failed step stops the runner. Do not spin on unknown financial/transport faults.
        // The operator can retry with the same durable launch. Missed ticks are skipped.
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            ArenaMarketRunStep step;
            try { step = await StepAsync(matchId,exchange,ct); }
            catch (ArenaTickElapsedException) { await Task.Delay(TimeSpan.FromMilliseconds(150),clock,ct); continue; }
            catch (ArenaMarketBusyException) { await Task.Delay(TimeSpan.FromMilliseconds(50),clock,ct); continue; }
            if (step.Closure is not null) return step.Closure;
            var now=clock.GetUtcNow(); var start=ExchangeWire.ToUtc(exchange.Scope.StartsAtMicros); var end=ExchangeWire.ToUtc(exchange.Scope.EndsAtMicros);
            TimeSpan delay;
            if (now < start) delay=start-now;
            else if (now >= end) delay=TimeSpan.FromMilliseconds(10);
            else if (step.Refresh is { } refreshed)
            {
                var next=start.AddSeconds((refreshed.Step+1L)*policy.IntervalSeconds);
                if(next>end) next=end;
                delay=next-now;
            }
            else delay=TimeSpan.FromSeconds(1);
            // Yield the shared writer lease to player requests even after a slow tick.
            if (delay < TimeSpan.FromMilliseconds(150) && now < end) delay=TimeSpan.FromMilliseconds(150);
            if (delay > TimeSpan.Zero) await Task.Delay(delay,clock,ct);
        }
    }
}
