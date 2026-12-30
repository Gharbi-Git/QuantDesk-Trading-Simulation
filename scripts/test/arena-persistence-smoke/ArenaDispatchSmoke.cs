using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Exchange.Outcomes.Settlement;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using W = QuantDesk.Contracts.V1.Exchange;
using V = QuantDesk.Contracts.V2.Exchange;

internal static class ArenaDispatchSmoke
{
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    // Deterministic journal double: tests the DB coordinator, not gRPC or native execution.
    private sealed class Journal(ArenaTransportScope scope) : IArenaDispatchTransport
    {
        public ArenaTransportScope Scope { get; } = scope;
        public Guid JournalEpoch { get; } = Guid.NewGuid();
        public int Submits { get; private set; }
        public bool LoseReply { get; set; }
        public bool Reject { get; set; }
        public bool WrongPage { get; set; }
        private readonly List<V.CommandReceipt> receipts = new();
        public Task<V.CommandReceipt?> GetCommandReceiptAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(receipts.SingleOrDefault(r => OutcomeWire.CommandId(r.Record) == ExchangeWire.Id(id))?.Clone());
        public Task<V.CommandReceipt> SubmitOrderAsync(Guid id, W.EquityLimitOrder order, CancellationToken ct = default)
        {
            Submits++;
            var record = Reject
                ? new V.DecisionRecord { Rejected = new V.RejectedDecision { CommandId = ExchangeWire.Id(id), CommandSequence = receipts.Count + 1, Reason = V.RejectionReason.DomainRejected, RejectedSubmit = order.Clone() } }
                : new V.DecisionRecord { Accepted = new W.DeliveryRecord { CommandId = ExchangeWire.Id(id), CommandSequence = receipts.Count + 1, Submitted = new W.SubmittedOrder { Order = order.Clone(), State = W.OrderState.Accepted, OpenQuantity = order.Quantity } } };
            var receipt = new V.CommandReceipt { JournalEpoch = ExchangeWire.Id(JournalEpoch), Record = record };
            receipts.Add(receipt.Clone());
            if (LoseReply) { LoseReply = false; throw new TimeoutException("Simulated reply lost after durable append."); }
            return Task.FromResult(receipt);
        }
        public Task<V.DeliveryBatch> GetDeliveryBatchAsync(long after, uint maxCommands = 64, CancellationToken ct = default)
        {
            var batch = new V.DeliveryBatch { JournalEpoch = ExchangeWire.Id(JournalEpoch), HighWatermark = receipts.Count };
            foreach (var receipt in receipts.Skip(checked((int)after)).Take((int)maxCommands)) batch.Records.Add(receipt.Record.Clone());
            if (WrongPage) batch.Records.Clear();
            return Task.FromResult(batch);
        }
    }
    public static async Task RunAsync(string cs)
    {
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs).Options;
        var users = Enumerable.Range(0, 2).Select(_ => new Utilisateur { KeycloakSubject = $"arena-dispatch-{Guid.NewGuid():N}", Username = $"arena-{Guid.NewGuid():N}" }).ToArray();
        var ids = users.Select(u => u.Id).ToArray();
        var clock = new ManualClock(new DateTimeOffset(2026,11,29,12,0,0,TimeSpan.Zero).AddTicks(7));
        var repo = new ArenaMatchRepository(cs);
        var activation = new ArenaPvpActivationService(repo, clock);
        var admission = new ArenaPvpOrderAdmissionService(repo, clock, new[] { "AAPL" });
        var rules = new ArenaRules("dispatch-review-v1", 1000m, TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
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
            var first = await activation.ConfirmAsync(match.Id, ids[0], paired.Version);
            var warm = await activation.ConfirmAsync(match.Id, ids[1], first.Snapshot.Version);
            var countdown = await activation.AdvanceAsync(match.Id, warm.Snapshot.Version, ArenaMatchState.Countdown);
            clock.Now = countdown.Match.CountdownEndsAtUtc!.Value;
            var running = await activation.AdvanceAsync(match.Id, countdown.Version, ArenaMatchState.Running);
            var scope = ArenaOrderDispatcher.ScopeFor(running.Match);
            Require(ExchangeWire.ToUtc(scope.StartsAtMicros) >= running.Match.StartedAtUtc!.Value && ExchangeWire.ToUtc(scope.EndsAtMicros) <= running.Match.TradingEndsAtUtc!.Value, "Conservative scope.");
            clock.Now = ExchangeWire.ToUtc(scope.StartsAtMicros);
            var journal = new Journal(scope);
            var dispatch = new ArenaOrderDispatcher(repo, journal, clock);
            var order = Guid.NewGuid(); var rejected = Guid.NewGuid(); var pending = Guid.NewGuid(); var never = Guid.NewGuid(); var mismatch = Guid.NewGuid();
            foreach (var id in new[] { order, rejected, pending, never, mismatch })
                await admission.ReserveAsync(match.Id, ids[0], match.SessionId, id, "AAPL", EquityReservationSide.Buy, 1, 100m);
            await Expect<InvalidOperationException>(() => dispatch.PrepareAsync(match.Id, Guid.NewGuid()));
            await Expect<InvalidOperationException>(() => dispatch.DispatchAsync(match.Id, never));
            var wrongScope = new ArenaOrderDispatcher(repo, new Journal(scope with { SessionId = Guid.NewGuid() }), clock);
            await Expect<InvalidOperationException>(() => wrongScope.PrepareAsync(match.Id, order));
            await Task.WhenAll(dispatch.PrepareAsync(match.Id, order), dispatch.PrepareAsync(match.Id, order));
            Require(journal.Submits == 0, "Preparation must not send.");
            var wrongEpoch = new ArenaOrderDispatcher(repo, new Journal(scope), clock);
            await Expect<InvalidOperationException>(() => wrongEpoch.PrepareAsync(match.Id, never));
            journal.LoseReply = true;
            await Expect<TimeoutException>(() => dispatch.DispatchAsync(match.Id, order));
            var retry = new ArenaOrderDispatcher(repo, journal, clock);
            var receipts = await Task.WhenAll(retry.DispatchAsync(match.Id, order), retry.DispatchAsync(match.Id, order));
            Require(receipts[0].Equals(receipts[1]) && journal.Submits == 1, "Lost response must recover original durable receipt, even with concurrent retries.");
            await dispatch.PrepareAsync(match.Id, rejected);
            journal.Reject = true;
            var denied = await dispatch.DispatchAsync(match.Id, rejected);
            Require(denied.Record.Rejected is not null && journal.Submits == 2, "Durable rejection persisted, not settled.");
            journal.Reject = false;
            await dispatch.PrepareAsync(match.Id, mismatch);
            journal.WrongPage = true;
            await Expect<InvalidDataException>(() => dispatch.DispatchAsync(match.Id, mismatch));
            journal.WrongPage = false;
            await dispatch.DispatchAsync(match.Id, mismatch);
            Require(journal.Submits == 3, "Delivery mismatch must not resubmit.");
            await dispatch.PrepareAsync(match.Id, pending);
            await using (var db = new QuantDeskDbContext(options))
            {
                var suspended = await db.Utilisateurs.SingleAsync(u => u.Id == ids[1]); suspended.Suspendre(); await db.SaveChangesAsync();
            }
            await Expect<InvalidOperationException>(() => dispatch.DispatchAsync(match.Id, pending));
            clock.Now = running.Match.TradingEndsAtUtc!.Value;
            await Expect<InvalidOperationException>(() => dispatch.DispatchAsync(match.Id, pending));
            await Expect<InvalidOperationException>(() => dispatch.PrepareAsync(match.Id, never));
            await repo.UpdateAsync(match.Id, running.Version, m => m.BeginFinalization(clock.Now));
            var historical = await dispatch.DispatchAsync(match.Id, order);
            Require(historical.Equals(receipts[0]) && journal.Submits == 3, "Historical receipt lookup only after cutoff/finalizing.");
            await using (var c = new NpgsqlConnection(cs))
            {
                await c.OpenAsync();
                await using var cmd = new NpgsqlCommand("SELECT count(*) FROM qd_arena.dispatch_intents WHERE match_id=@match AND receipt IS NOT NULL", c);
                cmd.Parameters.AddWithValue("match", match.Id);
                Require(await cmd.ExecuteScalarAsync() is 3L, "Exactly three durable recorded decisions.");
            }
            await using (var db = new QuantDeskDbContext(options))
            {
                var holds = await db.EquityOrderReservations.AsNoTracking().Where(r => r.SessionId == match.SessionId).ToListAsync();
                Require(holds.Count == 5 && holds.All(h => h.Status == EquityReservationStatus.Active && h.FilledQuantity == 0), "All holds retained, including rejection and unknown outcome.");
                var accounts = await db.ComptesTrading.Where(a => ids.Contains(a.OwnerUserId)).ToListAsync();
                Require(accounts.Count == 3 && accounts.All(a => a.CashBalance == (a.AccountType == "Personal" ? 777m : 1000m)), "No settlement or personal cash effects.");
            }
            Console.WriteLine("PASS: dispatch provenance, scope/epoch fencing, concurrent retry, lost reply, durable rejection, delivery mismatch, suspension, cutoff and retained holds (journal double)");
        }
        finally
        {
            if (seeded)
            {
                await using var c = new NpgsqlConnection(cs); await c.OpenAsync();
                await using var tx = await c.BeginTransactionAsync();
                await using var cmd = new NpgsqlCommand("""
                    DELETE FROM qd_arena.dispatch_intents WHERE order_id IN (SELECT order_id FROM qd_arena.order_admissions WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.dispatch_journals WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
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
        Console.WriteLine("M13 ARENA PERSISTENT DISPATCH SMOKE PASSED - FIXTURE ACCOUNTS REMOVED");
    }
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static async Task Expect<T>(Func<Task> call) where T : Exception
    { try { await call(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
}
