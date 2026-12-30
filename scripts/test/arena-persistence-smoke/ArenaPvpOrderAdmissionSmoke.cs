using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

internal static class ArenaPvpOrderAdmissionSmoke
{
    private sealed class ManualClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    public static async Task RunAsync(string cs)
    {
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs).Options;
        var users = Enumerable.Range(0, 3).Select(_ => new Utilisateur
        { KeycloakSubject = $"arena-admission-test-{Guid.NewGuid():N}", Username = $"arena-{Guid.NewGuid():N}" }).ToArray();
        var ids = users.Select(u => u.Id).ToArray();
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
        var repo = new ArenaMatchRepository(cs);
        var activation = new ArenaPvpActivationService(repo, clock);
        var svc = new ArenaPvpOrderAdmissionService(repo, clock, new[] { "AAPL" });
        var rules = new ArenaRules("admission-review-v1", 1000m, TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        bool seeded = false;
        try
        {
            await using (var db = new QuantDeskDbContext(options))
            {
                db.Utilisateurs.AddRange(users); db.ComptesTrading.Add(CompteTrading.OpenPersonal(ids[0], 777m));
                await db.SaveChangesAsync(); seeded = true;
            }
            var match = new ArenaMatch(Guid.NewGuid(), Guid.NewGuid(), ArenaMode.PvP, rules, clock.Now);
            await repo.CreateAsync(match);
            var paired = await repo.UpdateAsync(match.Id, 0, m => { m.Join(ArenaCompetitor.Human(ids[0]), clock.Now); m.Join(ArenaCompetitor.Human(ids[1]), clock.Now); });
            Task<ArenaOrderAdmission> Buy(Guid user, Guid order, long quantity = 1, Guid? session = null, string instrument = "AAPL") =>
                svc.ReserveAsync(match.Id, user, session ?? match.SessionId, order, instrument, EquityReservationSide.Buy, quantity, 100m);
            await Expect<InvalidOperationException>(() => Buy(ids[0], Guid.NewGuid()));
            var first = await activation.ConfirmAsync(match.Id, ids[0], paired.Version);
            var warm = await activation.ConfirmAsync(match.Id, ids[1], first.Snapshot.Version);
            await Expect<InvalidOperationException>(() => Buy(ids[0], Guid.NewGuid()));
            var countdown = await activation.AdvanceAsync(match.Id, warm.Snapshot.Version, ArenaMatchState.Countdown);
            clock.Now = countdown.Match.CountdownEndsAtUtc!.Value;
            var running = await activation.AdvanceAsync(match.Id, countdown.Version, ArenaMatchState.Running);
            var account = running.Match.Participants[0].TradingAccountId!.Value;
            var otherAccount = running.Match.Participants[1].TradingAccountId!.Value;
            await Expect<InvalidOperationException>(() => Buy(ids[2], Guid.NewGuid()));
            await Expect<InvalidOperationException>(() => Buy(ids[0], Guid.NewGuid(), session: Guid.NewGuid()));
            await Expect<ArgumentException>(() => Buy(ids[0], Guid.NewGuid(), instrument: "UNKNOWN"));
            await Expect<InvalidOperationException>(() => svc.ReserveAsync(match.Id, ids[0], match.SessionId, Guid.NewGuid(), "AAPL", EquityReservationSide.Sell, 1, 100m));
            var order = Guid.NewGuid();
            var duplicates = await Task.WhenAll(Buy(ids[0], order, 4), Buy(ids[0], order, 4));
            Require(duplicates.All(x => x.AccountId == account && x.Reservation.ReservedCash == 400m) && duplicates.Count(x => x.Reservation.AlreadyApplied) == 1, "Exactly one reservation for duplicate order.");
            await Expect<InvalidOperationException>(() => Buy(ids[0], order, 5));
            await Expect<InvalidOperationException>(() => Buy(ids[1], order, 4));
            async Task<bool> Compete()
            {
                try { await Buy(ids[0], Guid.NewGuid(), 4); return true; }
                catch (InvalidOperationException) { return false; }
            }
            var results = await Task.WhenAll(Compete(), Compete());
            Require(results.Count(x => x) == 1, "Concurrent orders cannot overreserve.");
            // Late write failure after M07 SaveChanges must roll back account version and reservation.
            var failed = Guid.NewGuid();
            await using (var c = new NpgsqlConnection(cs))
            {
                await c.OpenAsync();
                await using var cmd = new NpgsqlCommand($"ALTER TABLE qd_arena.order_admissions ADD CONSTRAINT reject_smoke_admission CHECK (order_id <> '{failed:D}'::uuid)", c);
                await cmd.ExecuteNonQueryAsync();
            }
            try { await Buy(ids[0], failed); throw new Exception("Expected late admission failure."); }
            catch (PostgresException e) when (e.SqlState == "23514" && e.ConstraintName == "reject_smoke_admission") { }
            finally
            {
                await using var c = new NpgsqlConnection(cs); await c.OpenAsync();
                await using var cmd = new NpgsqlCommand("ALTER TABLE qd_arena.order_admissions DROP CONSTRAINT reject_smoke_admission", c);
                await cmd.ExecuteNonQueryAsync();
            }
            await using (var db = new QuantDeskDbContext(options))
            {
                var reservations = await db.EquityOrderReservations.AsNoTracking().Where(r => r.AccountId == account).ToListAsync();
                Require(reservations.Count == 2 && reservations.Sum(r => r.ReservedCash) == 800m && reservations.All(r => r.SessionId == match.SessionId), "Only committed correct-session holds remain.");
                var a = await db.ComptesTrading.SingleAsync(a => a.Id == account);
                var other = await db.ComptesTrading.SingleAsync(a => a.Id == otherAccount);
                var personal = await db.ComptesTrading.SingleAsync(a => a.OwnerUserId == ids[0] && a.AccountType == "Personal");
                Require(a.Version == 2 && a.CashBalance == 1000m && other.Version == 0 && other.CashBalance == 1000m && personal.Version == 0 && personal.CashBalance == 777m, "No settled cash or unrelated account mutation; rollback preserved version.");
                Require(!await db.EquityOrderReservations.AnyAsync(r => r.OrderId == failed), "Late failure left no hold.");
                var suspended = await db.Utilisateurs.SingleAsync(u => u.Id == ids[1]); suspended.Suspendre(); await db.SaveChangesAsync();
            }
            await Expect<InvalidOperationException>(() => Buy(ids[1], Guid.NewGuid()));
            clock.Now = running.Match.TradingEndsAtUtc!.Value;
            await Expect<InvalidOperationException>(() => Buy(ids[0], Guid.NewGuid()));
            var retry = await Buy(ids[0], order, 4);
            Require(retry.Reservation.AlreadyApplied && retry.AdmittedAtUtc == duplicates[0].AdmittedAtUtc, "Historical retry after cutoff is read-only.");
            await repo.UpdateAsync(match.Id, running.Version, m => m.BeginFinalization(clock.Now));
            await Expect<InvalidOperationException>(() => Buy(ids[0], Guid.NewGuid()));
            Console.WriteLine("PASS: PvP admission, ownership, session, instrument, cash/share checks, concurrent holds, retry, suspension, exact cutoff, late rollback, personal isolation");
        }
        finally
        {
            if (seeded)
            {
                await using var c = new NpgsqlConnection(cs); await c.OpenAsync();
                await using var tx = await c.BeginTransactionAsync();
                await using var cmd = new NpgsqlCommand("""
                    DELETE FROM qd_arena.order_admissions WHERE competitor_id=ANY(@owners);
                    DELETE FROM public.equity_order_reservations WHERE account_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.cash_journal WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.portefeuilles WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.comptes_trading WHERE owner_user_id=ANY(@owners);
                    DELETE FROM public.utilisateurs WHERE id=ANY(@owners);
                    """, c, tx);
                cmd.Parameters.AddWithValue("owners", ids); await cmd.ExecuteNonQueryAsync(); await tx.CommitAsync();
            }
        }
        Console.WriteLine("M13 ARENA PVP ORDER ADMISSION SMOKE PASSED - FIXTURE ACCOUNTS REMOVED");
    }
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static async Task Expect<T>(Func<Task> call) where T : Exception
    { try { await call(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
}
