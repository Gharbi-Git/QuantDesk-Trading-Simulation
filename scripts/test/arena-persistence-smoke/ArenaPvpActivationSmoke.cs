using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

internal static class ArenaPvpActivationSmoke
{
    private sealed class ManualClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static async Task RunAsync(string cs)
    {
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs).Options;
        var users = Enumerable.Range(0, 9).Select(_ => new Utilisateur
        { KeycloakSubject = $"arena-activation-test-{Guid.NewGuid():N}", Username = $"arena-{Guid.NewGuid():N}" }).ToArray();
        users[4].Suspendre();
        var ids = users.Select(u => u.Id).ToArray();
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        var repo = new ArenaMatchRepository(cs);
        var rules = new ArenaRules("activation-review-v1", 10000.25m, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(10));
        ArenaPvpActivationService Service() => new(new ArenaMatchRepository(cs), clock, new("activation-maker-v1", "AAPL", 100000m, 500, 100m));
        var matchIds = new List<Guid>();
        var svc = Service(); bool seeded = false;
        try
        {
            await using (var db = new QuantDeskDbContext(options))
            {
                db.Utilisateurs.AddRange(users);
                db.ComptesTrading.Add(CompteTrading.OpenPersonal(ids[0], 4321m));
                await db.SaveChangesAsync(); seeded = true;
            }
            async Task<ArenaMatchSnapshot> Fresh(ArenaMode mode, params ArenaCompetitor[] actors)
            {
                var m = new ArenaMatch(Guid.NewGuid(), Guid.NewGuid(), mode, rules, clock.Now);
                matchIds.Add(m.Id);
                await repo.CreateAsync(m);
                return await repo.UpdateAsync(m.Id, 0, a => { foreach (var actor in actors) a.Join(actor, clock.Now); });
            }
            async Task<int> AccountCount()
            {
                await using var db = new QuantDeskDbContext(options);
                return await db.ComptesTrading.CountAsync(a => ids.Contains(a.OwnerUserId));
            }
            async Task<ArenaMatchSnapshot> Load(Guid id) => (await repo.ReadAsync(id))!;

            // Real M13.5 pairing into the new service.
            var queue = new ArenaMatchmakingService(repo, clock, new[] { rules });
            await queue.EnqueueAsync(Guid.NewGuid(), ids[0], rules.Version);
            await queue.EnqueueAsync(Guid.NewGuid(), ids[1], rules.Version);
            var id = (await queue.TryPairAsync(rules.Version))!.Value;
            matchIds.Add(id);
            async Task<long> MakerCount(Guid matchId)
            {
                await using var c = new NpgsqlConnection(cs); await c.OpenAsync();
                await using var cmd = new NpgsqlCommand("SELECT count(*) FROM qd_arena.liquidity_accounts WHERE match_id=@id",c);
                cmd.Parameters.AddWithValue("id",matchId);
                return (long)(await cmd.ExecuteScalarAsync() ?? throw new InvalidOperationException("Missing count."));
            }
            var original = await Load(id);
            Require(await svc.ReadAsync(id, ids[2]) is null, "Readiness outsider denied.");
            await Expect<InvalidOperationException>(() => svc.ConfirmAsync(id, ids[2], original.Version));
            await Expect<ArenaConcurrencyException>(() => svc.ConfirmAsync(id, ids[0], 0));
            await Expect<InvalidOperationException>(() => svc.AdvanceAsync(id, original.Version, ArenaMatchState.Running));
            clock.Now = clock.Now.AddSeconds(1);
            var first = await svc.ConfirmAsync(id, ids[0], original.Version);
            Require(first.ConfirmedUserIds.SequenceEqual(new[] { ids[0] }) && first.Snapshot.Version == original.Version + 1 &&
                first.Snapshot.Match.State == ArenaMatchState.Waiting && first.Snapshot.Match.Participants.All(p => !p.IsReady && p.TradingAccountId is null) &&
                await AccountCount() == 1 && await MakerCount(id) == 0, "First consent cannot fund or start.");
            var replay = await Service().ConfirmAsync(id, ids[0], original.Version);
            Require(replay.Snapshot.Version == first.Snapshot.Version && replay.ConfirmedUserIds.SequenceEqual(first.ConfirmedUserIds), "First retry must be read-only.");
            await Expect<ArenaConcurrencyException>(() => svc.ConfirmAsync(id, ids[1], original.Version));
            clock.Now = clock.Now.AddTicks(-1);
            await Expect<InvalidOperationException>(() => svc.ConfirmAsync(id, ids[1], first.Snapshot.Version));
            clock.Now = clock.Now.AddTicks(1);

            // Both second-consent requests share the same expected version; one writes and the other replays.
            var activated = await Task.WhenAll(svc.ConfirmAsync(id, ids[1], first.Snapshot.Version),
                Service().ConfirmAsync(id, ids[1], first.Snapshot.Version));
            var warm = await Load(id);
            Require(await MakerCount(id) == 1 && (await svc.ReadAsync(id, ids[0]))?.ConfirmedUserIds.Count == 2, "Atomic maker funding and coherent readiness read.");
            Require(activated.All(a => a.Snapshot.Version == warm.Version && a.ConfirmedUserIds.Count == 2) &&
                warm.Version == first.Snapshot.Version + 1 && warm.Match.State == ArenaMatchState.Warmup &&
                warm.Match.WarmupEndsAtUtc == clock.Now + rules.WarmupDuration && warm.Match.Participants.All(p => p.IsReady) &&
                !warm.Match.IsTradingWindowOpen(clock.Now), "Exactly one activation, both ready, no trading window yet.");
            var accountIds = warm.Match.Participants.Select(p => p.TradingAccountId!.Value).ToArray();
            Require(accountIds.Distinct().Count() == 2 && await AccountCount() == 3, "Two distinct Arena accounts, one personal account.");
            await using (var db = new QuantDeskDbContext(options))
            {
                var accounts = await db.ComptesTrading.AsNoTracking().Where(a => ids.Contains(a.OwnerUserId)).ToListAsync();
                Require(accounts.Single(a => a.AccountType == "Personal").CashBalance == 4321m, "Personal balance unchanged.");
                foreach (var p in warm.Match.Participants)
                {
                    var a = accounts.Single(a => a.Id == p.TradingAccountId);
                    var journal = await db.CashJournal.Where(j => j.CompteTradingId == a.Id).ToListAsync();
                    Require(a.OwnerUserId == p.Competitor.Id && a.AccountType == "Arena" && a.Currency == "USD" &&
                        a.CashBalance == rules.StartingCash && a.Version == 0 && journal.Count == 1 &&
                        journal[0].Amount == rules.StartingCash && journal[0].EventKey == $"initial-funding:{a.Id:D}" &&
                        await db.Portefeuilles.AnyAsync(pf => pf.CompteTradingId == a.Id), "Equal pristine M07 funding.");
                }
            }
            await Expect<InvalidOperationException>(() => svc.AdvanceAsync(id, warm.Version, ArenaMatchState.Countdown));
            await Expect<InvalidOperationException>(() => svc.AdvanceAsync(id, warm.Version, ArenaMatchState.Running));
            clock.Now = warm.Match.WarmupEndsAtUtc!.Value;
            var countdown = await svc.AdvanceAsync(id, warm.Version, ArenaMatchState.Countdown);
            Require(countdown.Match.State == ArenaMatchState.Countdown && !countdown.Match.IsTradingWindowOpen(clock.Now), "Countdown only.");
            Require((await Service().AdvanceAsync(id, warm.Version, ArenaMatchState.Countdown)).Version == countdown.Version, "Countdown retry.");
            clock.Now = countdown.Match.CountdownEndsAtUtc!.Value.AddTicks(-1);
            await Expect<InvalidOperationException>(() => svc.AdvanceAsync(id, countdown.Version, ArenaMatchState.Running));
            clock.Now = countdown.Match.CountdownEndsAtUtc!.Value;
            var starts = await Task.WhenAll(svc.AdvanceAsync(id, countdown.Version, ArenaMatchState.Running),
                Service().AdvanceAsync(id, countdown.Version, ArenaMatchState.Running));
            var running = await Load(id);
            Require(starts.All(s => s.Version == countdown.Version + 1) && running.Match.State == ArenaMatchState.Running &&
                running.Match.StartedAtUtc == clock.Now && running.Match.TradingEndsAtUtc == clock.Now + rules.TradingDuration &&
                running.Match.IsTradingWindowOpen(clock.Now) && !running.Match.IsTradingWindowOpen(running.Match.TradingEndsAtUtc!.Value), "One start, exact trading cutoff.");
            Require((await svc.ConfirmAsync(id, ids[0], original.Version)).Snapshot.Version == running.Version && await AccountCount() == 3, "Late consent retry cannot refuel.");

            // Expiry at the exact boundary and pre-start cancellation.
            var expired = await Fresh(ArenaMode.PvP, ArenaCompetitor.Human(ids[2]), ArenaCompetitor.Human(ids[3]));
            var expFirst = await svc.ConfirmAsync(expired.Match.Id, ids[2], expired.Version);
            clock.Now = expired.Match.CreatedAtUtc + ArenaPvpReadinessPolicy.ConfirmationWindow;
            await Expect<InvalidOperationException>(() => svc.ConfirmAsync(expired.Match.Id, ids[3], expFirst.Snapshot.Version));
            var cancelled = await svc.AdvanceAsync(expired.Match.Id, expFirst.Snapshot.Version, ArenaMatchState.Cancelled);
            Require(cancelled.Match.State == ArenaMatchState.Cancelled && await AccountCount() == 3, "Expiry cancels without funding.");
            await Expect<InvalidOperationException>(() => svc.ConfirmAsync(expired.Match.Id, ids[3], cancelled.Version));
            await Expect<InvalidOperationException>(() => svc.AdvanceAsync(expired.Match.Id, cancelled.Version, ArenaMatchState.Running));
            var blocked = await Fresh(ArenaMode.PvP, ArenaCompetitor.Human(ids[2]), ArenaCompetitor.Human(ids[4]));
            await Expect<InvalidOperationException>(() => svc.ConfirmAsync(blocked.Match.Id, ids[2], blocked.Version));
            var bot = await Fresh(ArenaMode.PvBot, ArenaCompetitor.Human(ids[2]), ArenaCompetitor.Bot(Guid.NewGuid(), Guid.NewGuid()));
            await Expect<InvalidOperationException>(() => svc.ConfirmAsync(bot.Match.Id, ids[2], bot.Version));
            var incomplete = await Fresh(ArenaMode.PvP, ArenaCompetitor.Human(ids[2]));
            await Expect<InvalidOperationException>(() => svc.ConfirmAsync(incomplete.Match.Id, ids[2], incomplete.Version));

            // Late SQL failure after EF writes: second consent, both accounts, journals,
            // warmup and match version must all roll back, leaving first consent intact.
            var fail = await Fresh(ArenaMode.PvP, ArenaCompetitor.Human(ids[2]), ArenaCompetitor.Human(ids[3]));
            var consent = await svc.ConfirmAsync(fail.Match.Id, ids[2], fail.Version);
            await using (var conn = new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand($"""
                    CREATE FUNCTION qd_arena.reject_test_activation() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN IF NEW.id='{fail.Match.Id:D}'::uuid AND NEW.state=3 THEN
                        RAISE EXCEPTION 'injected activation failure' USING ERRCODE='23514';
                    END IF; RETURN NEW; END; $$;
                    CREATE TRIGGER reject_test_activation BEFORE UPDATE ON qd_arena.arena_matches
                    FOR EACH ROW EXECUTE FUNCTION qd_arena.reject_test_activation();
                    """, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            try { await svc.ConfirmAsync(fail.Match.Id, ids[3], consent.Snapshot.Version); throw new Exception("Expected injected failure."); }
            catch (PostgresException e) when (e.SqlState == "23514" && e.MessageText == "injected activation failure") { }
            var afterFailure = await Service().ConfirmAsync(fail.Match.Id, ids[2], fail.Version);
            Require(afterFailure.ConfirmedUserIds.SequenceEqual(new[] { ids[2] }) && afterFailure.Snapshot.Version == consent.Snapshot.Version &&
                afterFailure.Snapshot.Match.State == ArenaMatchState.Waiting && afterFailure.Snapshot.Match.Participants.All(p => p.TradingAccountId is null) &&
                await AccountCount() == 3 && await MakerCount(fail.Match.Id) == 0, "No partial activation or orphan accounts after rollback.");
            await using (var conn = new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("DROP TRIGGER reject_test_activation ON qd_arena.arena_matches; DROP FUNCTION qd_arena.reject_test_activation()", conn);
                await cmd.ExecuteNonQueryAsync();
            }
            var recovered = await Service().ConfirmAsync(fail.Match.Id, ids[3], consent.Snapshot.Version);
            Require(recovered.Snapshot.Match.State == ArenaMatchState.Warmup && await AccountCount() == 5 && await MakerCount(fail.Match.Id) == 1, "Recovery after rollback.");
            await using (var db = new QuantDeskDbContext(options))
            {
                var owned = db.ComptesTrading.Where(a => ids.Contains(a.OwnerUserId)).Select(a => a.Id);
                Require(await db.CashJournal.CountAsync(j => owned.Contains(j.CompteTradingId)) == 5, "Exactly one initial journal per fixture account.");
                var user = await db.Utilisateurs.SingleAsync(u => u.Id == ids[3]);
                user.Suspendre(); await db.SaveChangesAsync();
            }
            clock.Now = recovered.Snapshot.Match.WarmupEndsAtUtc!.Value;
            await Expect<InvalidOperationException>(() => svc.AdvanceAsync(fail.Match.Id, recovered.Snapshot.Version, ArenaMatchState.Countdown));
            Require((await Load(fail.Match.Id)).Version == recovered.Snapshot.Version, "Suspension prevents advance.");
            // Explicit legacy trusted cancellation seam (no public cancellation endpoint).
            var stopped = await repo.UpdateAsync(fail.Match.Id, recovered.Snapshot.Version, m => m.CancelBeforeStart(clock.Now));
            await Expect<InvalidOperationException>(() => svc.AdvanceAsync(fail.Match.Id, stopped.Version, ArenaMatchState.Countdown));
            // Game-room start is an all-or-nothing conversion of reversible intent.
            var duel = await Fresh(ArenaMode.PvP, ArenaCompetitor.Human(ids[0]), ArenaCompetitor.Human(ids[1]));
            var room = new ArenaRoomService(repo);
            await room.SetAsync(duel.Match.Id, ids[0], true, 0);
            await Expect<InvalidOperationException>(() => svc.StartFromRoomAsync(duel.Match.Id, ids[0], duel.Version, 1, 0));
            await room.SetAsync(duel.Match.Id, ids[1], true, 0);
            await Expect<KeyNotFoundException>(() => svc.StartFromRoomAsync(duel.Match.Id, ids[2], duel.Version, 1, 1));
            await room.SetAsync(duel.Match.Id, ids[1], false, 1);
            await room.SetAsync(duel.Match.Id, ids[1], true, 2);
            await Expect<ArenaConcurrencyException>(() => svc.StartFromRoomAsync(duel.Match.Id, ids[0], duel.Version, 1, 1));
            var countBefore = await AccountCount();
            Require(await MakerCount(duel.Match.Id) == 0, "Ready intents do not fund.");
            var singleSlot = new ArenaPvpActivationService(repo, clock, new("activation-maker-v1", "AAPL", 100000m, 500, 100m), allowSharedExecution: true);
            // Earlier fixture is Running; the same shared-mode admission gate must
            // reject a second funded competition while leaving the room untouched.
            await Expect<InvalidOperationException>(() => singleSlot.StartFromRoomAsync(duel.Match.Id, ids[0], duel.Version, 1, 3));
            Require((await Load(duel.Match.Id)).Match.State == ArenaMatchState.Waiting && await AccountCount() == countBefore && await MakerCount(duel.Match.Id) == 0,
                "Single active competition gate does not fund a second match.");
            Console.WriteLine("PASS: shared-mode single competition slot rejects another start without funding (isolated database)");
            // Inject a late failure after all three accounts and both consents are staged.
            await using (var conn = new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand($"""
                    CREATE FUNCTION qd_arena.reject_test_room_start() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN IF NEW.id='{duel.Match.Id:D}'::uuid AND NEW.state=3 THEN
                        RAISE EXCEPTION 'injected room start failure' USING ERRCODE='23514';
                    END IF; RETURN NEW; END; $$;
                    CREATE TRIGGER reject_test_room_start BEFORE UPDATE ON qd_arena.arena_matches
                    FOR EACH ROW EXECUTE FUNCTION qd_arena.reject_test_room_start();
                    """, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            try { await svc.StartFromRoomAsync(duel.Match.Id, ids[0], duel.Version, 1, 3); throw new Exception("Expected injected room failure."); }
            catch (PostgresException e) when (e.SqlState == "23514" && e.MessageText == "injected room start failure") { }
            var rolledBack = await svc.ReadAsync(duel.Match.Id, ids[0]);
            Require(rolledBack is not null && rolledBack.ConfirmedUserIds.Count == 0 && rolledBack.Snapshot.Version == duel.Version &&
                rolledBack.Snapshot.Match.State == ArenaMatchState.Waiting && await AccountCount() == countBefore &&
                await MakerCount(duel.Match.Id) == 0, "Room start rollback leaves no consent or funding.");
            await using (var conn = new NpgsqlConnection(cs))
            {
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("DROP TRIGGER reject_test_room_start ON qd_arena.arena_matches; DROP FUNCTION qd_arena.reject_test_room_start()", conn);
                await cmd.ExecuteNonQueryAsync();
            }
            var roomStarts = await Task.WhenAll(svc.StartFromRoomAsync(duel.Match.Id, ids[0], duel.Version, 1, 3),
                Service().StartFromRoomAsync(duel.Match.Id, ids[1], duel.Version, 1, 3));
            var launchedRoom = await Load(duel.Match.Id);
            Require(launchedRoom.Version == duel.Version + 1 && launchedRoom.Match.State == ArenaMatchState.Warmup &&
                roomStarts.All(s => s.Snapshot.Version == launchedRoom.Version && s.ConfirmedUserIds.Count == 2) &&
                await AccountCount() == countBefore + 2 && await MakerCount(duel.Match.Id) == 1,
                "Concurrent room start funds exactly once and enters Warmup.");
            Console.WriteLine("PASS: atomic room start, stale intent fencing, outsider rejection, rollback and concurrent start retry");
            // Two existing active PvP fixtures. Race two independent rooms for the third slot.
            var extraA=await Fresh(ArenaMode.PvP,ArenaCompetitor.Human(ids[5]),ArenaCompetitor.Human(ids[6]));
            var extraB=await Fresh(ArenaMode.PvP,ArenaCompetitor.Human(ids[7]),ArenaCompetitor.Human(ids[8]));
            foreach(var extra in new[]{extraA,extraB})
                foreach(var participant in extra.Match.Participants)
                    await room.SetAsync(extra.Match.Id,participant.Competitor.Id,true,0);
            var beforeCapacity=await AccountCount();
            async Task<ArenaReadinessSnapshot?> StartBounded(ArenaMatchSnapshot candidate)
            {
                var bounded=new ArenaPvpActivationService(repo,clock,new("activation-maker-v1","AAPL",100000m,500,100m),allowSharedExecution:true,maxActiveMatches:3);
                try { return await bounded.StartFromRoomAsync(candidate.Match.Id,candidate.Match.Participants[0].Competitor.Id,candidate.Version,1,1); }
                catch(ArenaCapacityException) { return null; }
            }
            var admitted=await Task.WhenAll(StartBounded(extraA),StartBounded(extraB));
            Require(admitted.Count(x=>x is not null)==1 && await AccountCount()==beforeCapacity+2,"Exactly one final slot funded under concurrency.");
            var accepted=admitted.Single(x=>x is not null)!.Snapshot;
            var rejected=accepted.Match.Id==extraA.Match.Id?extraB:extraA;
            Require((await Load(rejected.Match.Id)).Match.State==ArenaMatchState.Waiting && await MakerCount(rejected.Match.Id)==0 &&
                await MakerCount(accepted.Match.Id)==1,"Capacity rejection retains unfunded room.");
            Require((await StartBounded(accepted))?.Snapshot.Version==accepted.Version && await AccountCount()==beforeCapacity+2,
                "At-capacity duplicate start returns existing activation.");
            var prior=await Load(id);
            await new ArenaMatchmakingService(repo,new ManualClock(clock.Now.AddHours(1)),new[]{rules}).ExpireAbandonedAsync();
            Require((await Load(id)).Version==prior.Version && (await Load(id)).Match.State==ArenaMatchState.Running,"Expiry cannot alter funded running match.");
            Console.WriteLine("PASS: bounded concurrent competition admission, no overfunding, idempotent retry and funded expiry fencing");
            Console.WriteLine("PASS: readiness projection, atomic three-account funding, concurrent retry and maker rollback");
            Console.WriteLine("PASS: PvP consent, paired funding, stale and concurrent retries, timed activation, expiry, cancellation, suspension, no personal mutation, late rollback");
        }
        finally
        {
            if (seeded)
            {
                await using var c = new NpgsqlConnection(cs); await c.OpenAsync();
                await using var tx = await c.BeginTransactionAsync();
                var owners = ids.ToList();
                await using (var maker = new NpgsqlCommand("DELETE FROM qd_arena.liquidity_accounts WHERE match_id=ANY(@matches) RETURNING owner_id", c, tx))
                {
                    maker.Parameters.AddWithValue("matches", matchIds.ToArray());
                    await using var reader = await maker.ExecuteReaderAsync();
                    while (await reader.ReadAsync()) owners.Add(reader.GetGuid(0));
                }
                await using var cmd = new NpgsqlCommand("""
                    DELETE FROM public.positions_action WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.cash_journal WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.portefeuilles WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.comptes_trading WHERE owner_user_id=ANY(@owners);
                    DELETE FROM public.utilisateurs WHERE id=ANY(@owners);
                    """, c, tx);
                cmd.Parameters.AddWithValue("owners", owners.ToArray()); await cmd.ExecuteNonQueryAsync(); await tx.CommitAsync();
            }
        }
        Console.WriteLine("M13 ARENA PVP ACTIVATION SMOKE PASSED - FIXTURE ACCOUNTS REMOVED");
    }
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static async Task Expect<T>(Func<Task> call) where T : Exception
    { try { await call(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
}
