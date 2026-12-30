using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Exchange.Client;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Exchange.Outcomes.Settlement;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using W = QuantDesk.Contracts.V1.Exchange;
using V = QuantDesk.Contracts.V2.Exchange;

internal static class ArenaSettlementSmoke
{
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class ExpiryTransport(Journal journal) : IArenaClosureTransport, IArenaExpiryTransport
    {
        public ArenaTransportScope Scope=>journal.Scope;
        public Guid JournalEpoch=>journal.JournalEpoch;
        public Task<V.CommandReceipt?> GetCommandReceiptAsync(Guid id,CancellationToken ct=default)=>journal.GetCommandReceiptAsync(id,ct);
        public Task<V.CommandReceipt> SubmitOrderAsync(Guid id,W.EquityLimitOrder order,CancellationToken ct=default)=>journal.SubmitOrderAsync(id,order,ct);
        public Task<V.DeliveryBatch> GetDeliveryBatchAsync(long after,uint maxCommands=64,CancellationToken ct=default)=>journal.GetDeliveryBatchAsync(after,maxCommands,ct);
        public Task<V.CommandReceipt> CancelOrderAsync(Guid id,W.BookKey book,Guid orderId,Guid accountId,CancellationToken ct=default)=>journal.CancelOrderAsync(id,book,orderId,accountId,ct);
        public Task<ArenaSeal> SealAsync(CancellationToken ct=default)=>journal.SealAsync(ct);
        public async Task<V.CommandReceipt> ExpireSubmissionAsync(Guid id,W.EquityLimitOrder order,CancellationToken ct=default)
        {
            var prior=await journal.GetCommandReceiptAsync(id,ct); if(prior is not null) return prior;
            var old=journal.Reject; journal.Reject=true;
            try { return await journal.SubmitOrderAsync(id,order,ct); } finally { journal.Reject=old; }
        }
    }
    private sealed class Journal(ArenaTransportScope scope, Guid? epoch = null) : IArenaMarketTransport, IArenaEarlyFreezeTransport
    {
        public ArenaTransportScope Scope { get; } = scope;
        public Guid JournalEpoch { get; } = epoch ?? Guid.NewGuid();
        public bool LoseRegisterReply { get; set; }
        public Task<V.CommandReceipt> RegisterBookAsync(Guid id,W.BookKey book,CancellationToken ct=default)
        {
            var record=new V.DecisionRecord { Accepted=new W.DeliveryRecord {CommandId=ExchangeWire.Id(id),CommandSequence=Receipts.Count+1,Registered=new W.RegisteredBook { Book=book.Clone() } } };
            var receipt=new V.CommandReceipt {JournalEpoch=ExchangeWire.Id(JournalEpoch),Record=record};
            Receipts.Add(receipt.Clone());
            if(LoseRegisterReply) { LoseRegisterReply=false; throw new TimeoutException("Injected lost registration reply."); }
            return Task.FromResult(receipt);
        }
        public bool Reject { get; set; }
        public bool RejectCancel { get; set; }
        public bool LoseCancelReply { get; set; }
        public bool LoseSubmitReply { get; set; }
        public int CancelCalls { get; private set; }
        public bool LoseSealReply { get; set; }
        public long? RequestedFreezeAt { get; set; }
        public long FrozenAt { get; private set; }
        public bool LoseFreezeReply { get; set; }
        public Task<long> FreezeAsync(CancellationToken ct=default)
        {
            if(FrozenAt==0 && RequestedFreezeAt.HasValue) FrozenAt=RequestedFreezeAt.Value;
            if(LoseFreezeReply) { LoseFreezeReply=false; throw new TimeoutException("Injected lost freeze reply."); }
            return Task.FromResult(FrozenAt==0?Scope.EndsAtMicros:FrozenAt);
        }
        private ArenaSeal? seal;
        private readonly Dictionary<string,long> open = new();
        public Task<ArenaSeal> SealAsync(CancellationToken ct = default)
        {
            if (open.Count != 0) throw new InvalidOperationException("Resting orders remain.");
            seal ??= new ArenaSeal(Receipts.Count, FrozenAt==0?Scope.EndsAtMicros:FrozenAt,FrozenAt);
            if (LoseSealReply) { LoseSealReply = false; throw new TimeoutException("Injected lost seal reply."); }
            return Task.FromResult(seal!);
        }
        public Task<V.CommandReceipt> CancelOrderAsync(Guid id, W.BookKey book, Guid orderId, Guid accountId, CancellationToken ct = default)
        {
            if (seal is not null) throw new InvalidOperationException("Journal sealed.");
            CancelCalls++;
            var cancel = new W.CancelledOrder { Book = book.Clone(), OrderId = ExchangeWire.Id(orderId), AccountId = ExchangeWire.Id(accountId) };
            var seq = Receipts.Count + 1;
            var record = RejectCancel
                ? new V.DecisionRecord { Rejected = new V.RejectedDecision { CommandId = ExchangeWire.Id(id), CommandSequence = seq, Reason = V.RejectionReason.DomainRejected, RejectedCancel = cancel } }
                : new V.DecisionRecord { Accepted = new W.DeliveryRecord { CommandId = ExchangeWire.Id(id), CommandSequence = seq, Cancelled = cancel } };
            var receipt = new V.CommandReceipt { JournalEpoch = ExchangeWire.Id(JournalEpoch), Record = record };
            Receipts.Add(receipt.Clone());
            if (!RejectCancel) open.Remove(cancel.OrderId);
            if (LoseCancelReply) { LoseCancelReply = false; throw new TimeoutException("Injected lost cancel reply."); }
            return Task.FromResult(receipt);
        }
        public W.EquityLimitOrder? Maker { get; set; }
        public long? FillTimeMicros { get; set; }
        public readonly List<V.CommandReceipt> Receipts = new();
        public Task<V.CommandReceipt?> GetCommandReceiptAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(Receipts.SingleOrDefault(r => OutcomeWire.CommandId(r.Record) == ExchangeWire.Id(id))?.Clone());
        public Task<V.CommandReceipt> SubmitOrderAsync(Guid id, W.EquityLimitOrder order, CancellationToken ct = default)
        {
            if (seal is not null) throw new InvalidOperationException("Journal sealed.");
            long seq = Receipts.Count + 1;
            var submission = new W.SubmittedOrder { Order = order.Clone(), State = W.OrderState.Accepted, OpenQuantity = order.Quantity };
            if (Maker is { } maker && !Reject)
            {
                submission.FilledQuantity = 1; submission.OpenQuantity = order.Quantity - 1;
                submission.State = submission.OpenQuantity == 0 ? W.OrderState.Filled : W.OrderState.PartiallyFilled;
                submission.Fills.Add(new W.EquityFill { ExecutionId = ExchangeWire.Id(FillId(JournalEpoch, seq)), Book = order.Book.Clone(),
                    BookExecutionSequence = Receipts.Sum(r=> (long)(r.Record.Accepted?.Submitted?.Fills.Count ?? 0)) + 1, BuyOrderId = order.Side==W.Side.Buy ? order.OrderId : maker.OrderId, SellOrderId = order.Side==W.Side.Sell ? order.OrderId : maker.OrderId,
                    BuyerAccountId = order.Side==W.Side.Buy ? order.AccountId : maker.AccountId, SellerAccountId = order.Side==W.Side.Sell ? order.AccountId : maker.AccountId, Quantity = 1,
                    ExecutionPriceUnits = maker.LimitPriceUnits, ExecutionTimeUtcUnixMicros = FillTimeMicros ?? Scope.StartsAtMicros });
            }
            var record = Reject
                ? new V.DecisionRecord { Rejected = new V.RejectedDecision { CommandId = ExchangeWire.Id(id), CommandSequence = seq, Reason = V.RejectionReason.DomainRejected, RejectedSubmit = order.Clone() } }
                : new V.DecisionRecord { Accepted = new W.DeliveryRecord { CommandId = ExchangeWire.Id(id), CommandSequence = seq, Submitted = submission } };
            var receipt = new V.CommandReceipt { JournalEpoch = ExchangeWire.Id(JournalEpoch), Record = record };
            if (!Reject)
            {
                if (submission.OpenQuantity > 0) open[order.OrderId] = submission.OpenQuantity;
                if (Maker is { } m && open.TryGetValue(m.OrderId, out var remaining))
                {
                    if (remaining == 1) open.Remove(m.OrderId); else open[m.OrderId] = remaining - 1;
                }
            }
            Receipts.Add(receipt.Clone());
            if (LoseSubmitReply) { LoseSubmitReply = false; throw new TimeoutException("Injected lost submit reply."); }
            return Task.FromResult(receipt);
        }
        public Task<V.DeliveryBatch> GetDeliveryBatchAsync(long after, uint maxCommands = 64, CancellationToken ct = default)
        {
            var batch = new V.DeliveryBatch { JournalEpoch = ExchangeWire.Id(JournalEpoch), HighWatermark = Receipts.Count };
            foreach (var r in Receipts.Skip(checked((int)after)).Take((int)maxCommands)) batch.Records.Add(r.Record.Clone());
            return Task.FromResult(batch);
        }
        private static Guid FillId(Guid epoch, long seq)
        {
            Span<byte> input = stackalloc byte[32]; input.Clear();
            epoch.ToByteArray(bigEndian: true).AsSpan().CopyTo(input);
            BinaryPrimitives.WriteInt64BigEndian(input[16..24], seq);
            var hash = SHA1.HashData(input); hash[6] = (byte)((hash[6] & 15) | 0x50); hash[8] = (byte)((hash[8] & 63) | 0x80);
            return new Guid(hash.AsSpan(0,16), bigEndian: true);
        }
    }
    public static async Task RunAsync(string cs, bool cancellation = false, bool closure = false, bool liquidity = false, bool refresh = false, bool blockedRefresh = false, bool marketRunner = false, bool scoreTrade = false, string? forfeitReason = null)
    {
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs).Options;
        var users = Enumerable.Range(0, 2).Select(_ => new Utilisateur { KeycloakSubject = $"arena-settle-{Guid.NewGuid():N}", Username = $"arena-{Guid.NewGuid():N}" }).ToArray();
        var ids = users.Select(u => u.Id).ToArray();
        var clock = new ManualClock(new DateTimeOffset(2026,11,29,12,0,0,TimeSpan.Zero).AddTicks(7));
        var repo = new ArenaMatchRepository(cs);
        var activation = new ArenaPvpActivationService(repo, clock);
        var admission = new ArenaPvpOrderAdmissionService(repo, clock, new[] { "AAPL" });
        var rules = new ArenaRules("settlement-review-v1", 1000m, TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        bool seeded = false;
        ArenaLiquidityGenesis? genesis = null;
        try
        {
            await using (var db = new QuantDeskDbContext(options))
            {
                db.Utilisateurs.AddRange(users); db.ProfilsJoueurs.AddRange(ids.Select(x=>ProfilJoueur.Create(x,"s_"+x.ToString("N")[..16]))); db.ComptesTrading.Add(CompteTrading.OpenPersonal(ids[0], 777m));
                await db.SaveChangesAsync(); seeded = true;
            }
            var match = new ArenaMatch(Guid.NewGuid(), Guid.NewGuid(), ArenaMode.PvP, rules, clock.Now);
            await repo.CreateAsync(match);
            var paired = await repo.UpdateAsync(match.Id, 0, m => { m.Join(ArenaCompetitor.Human(ids[0]), clock.Now); m.Join(ArenaCompetitor.Human(ids[1]), clock.Now); });
            if(liquidity || refresh || blockedRefresh || marketRunner) genesis=await new ArenaLiquidityAccountService(repo,clock,new("maker-finance-v1","AAPL",10000m,20,90m)).ProvisionAsync(match.Id,paired.Version);
            var first = await activation.ConfirmAsync(match.Id, ids[0], paired.Version);
            var warm = await activation.ConfirmAsync(match.Id, ids[1], first.Snapshot.Version);
            var countdown = await activation.AdvanceAsync(match.Id, warm.Snapshot.Version, ArenaMatchState.Countdown);
            Journal? preparedJournal = null;
            ArenaMatchSnapshot running;
            if (marketRunner && scoreTrade)
            {
                var preparedRunner = new ArenaMarketRunner(cs, clock, RunnerPolicy());
                var launch = await preparedRunner.PrepareBeforeStartAsync(match.Id);
                Require(await preparedRunner.PrepareBeforeStartAsync(match.Id) == launch &&
                    (await repo.ReadAsync(match.Id))?.Match.State == ArenaMatchState.Countdown, "Prepared launch must not activate trading.");
                var readyJournal = new Journal(launch.Scope, launch.JournalEpoch) { LoseRegisterReply = true };
                preparedJournal = readyJournal;
                await Expect<InvalidOperationException>(() => preparedRunner.StartPreparedAsync(match.Id, readyJournal));
                await Expect<InvalidOperationException>(() => preparedRunner.StepAsync(match.Id, readyJournal));
                await Expect<TimeoutException>(() => preparedRunner.RegisterBeforeStartAsync(match.Id, readyJournal));
                Require(readyJournal.Receipts.Count == 1, "Pre-start registration lost reply persisted.");
                await preparedRunner.RegisterBeforeStartAsync(match.Id, readyJournal);
                await preparedRunner.RegisterBeforeStartAsync(match.Id, readyJournal);
                Require(readyJournal.Receipts.Count == 1, "Pre-start registration retry cannot duplicate book.");
                clock.Now = countdown.Match.CountdownEndsAtUtc!.Value;
                await Expect<InvalidOperationException>(() => activation.AdvanceAsync(match.Id, countdown.Version, ArenaMatchState.Running));
                await Expect<InvalidOperationException>(() => preparedRunner.RegisterBeforeStartAsync(match.Id, readyJournal));
                await Expect<InvalidOperationException>(() => preparedRunner.StartPreparedAsync(match.Id, new Journal(launch.Scope, launch.JournalEpoch)));
                running = await preparedRunner.StartPreparedAsync(match.Id, readyJournal);
                Require(running.Match.StartedAtUtc == countdown.Match.CountdownEndsAtUtc &&
                    running.Match.TradingEndsAtUtc == countdown.Match.CountdownEndsAtUtc!.Value.Add(rules.TradingDuration), "Exact scheduled trading window.");
                Console.WriteLine("PASS: pre-start journal binding, lost registration reply, early/legacy start fencing, missing journal and exact scheduled window (journal double)");
            }
            else
            {
                clock.Now = countdown.Match.CountdownEndsAtUtc!.Value;
                running = await activation.AdvanceAsync(match.Id, countdown.Version, ArenaMatchState.Running);
            }
            var scope = ArenaOrderDispatcher.ScopeFor(running.Match);
            Require(ExchangeWire.ToUtc(scope.StartsAtMicros) >= running.Match.StartedAtUtc!.Value && ExchangeWire.ToUtc(scope.EndsAtMicros) <= running.Match.TradingEndsAtUtc!.Value, "Conservative scope.");
            clock.Now = ExchangeWire.ToUtc(scope.StartsAtMicros);
            if(genesis is not null) scope=scope with {LiquidityAccountId=genesis.AccountId,LiquidityInstrumentId=genesis.Policy.InstrumentId};
            var journal = new Journal(scope);
            var dispatch = new ArenaOrderDispatcher(repo, journal, clock);
            var buyer = running.Match.Participants.Single(p => p.Competitor.Id == ids[0]).TradingAccountId!.Value;
            var seller = running.Match.Participants.Single(p => p.Competitor.Id == ids[1]).TradingAccountId!.Value;
            // Test-only inventory fixture; not an Arena opening capital policy.
            if(!liquidity && !marketRunner)
            await using (var db = new QuantDeskDbContext(options))
            {
                db.PositionsAction.Add(PositionAction.OpenWithBuy(seller, "AAPL", 2, 80m)); await db.SaveChangesAsync();
            }
            if (marketRunner && genesis is not null)
            {
                await RunMarketRunnerAsync(cs,repo,running,clock,genesis,scoreTrade,preparedJournal,forfeitReason);
            }
            else if (blockedRefresh && genesis is not null)
            {
                await RunBlockedRefreshAsync(cs,options,admission,running,clock,journal,dispatch,genesis);
            }
            else if (refresh && genesis is not null)
            {
                await RunRefreshAsync(cs,options,repo,admission,running,clock,journal,dispatch,genesis);
            }
            else if (genesis is not null)
            {
                await RunLiquidityAsync(cs,options,repo,admission,running,clock,journal,dispatch,ids,genesis,buyer,seller);
            }
            else if (closure)
            {
                await RunClosureAsync(cs, options, repo, admission, running, clock, journal, dispatch, ids, buyer, seller);
            }
            else if (cancellation)
            {
                await RunCancellationAsync(cs, options, repo, admission, running, clock, journal, dispatch, ids, buyer, seller);
            }
            else
            {
            var sell = Guid.NewGuid(); var buy = Guid.NewGuid(); var denied = Guid.NewGuid(); var unknown = Guid.NewGuid(); var preparedUnknown = Guid.NewGuid();
            await admission.ReserveAsync(match.Id, ids[1], match.SessionId, sell, "AAPL", EquityReservationSide.Sell, 2, 90m);
            await admission.ReserveAsync(match.Id, ids[0], match.SessionId, buy, "AAPL", EquityReservationSide.Buy, 1, 100m);
            await admission.ReserveAsync(match.Id, ids[0], match.SessionId, denied, "AAPL", EquityReservationSide.Buy, 1, 100m);
            await admission.ReserveAsync(match.Id, ids[0], match.SessionId, unknown, "AAPL", EquityReservationSide.Buy, 1, 100m);
            await admission.ReserveAsync(match.Id, ids[0], match.SessionId, preparedUnknown, "AAPL", EquityReservationSide.Buy, 1, 100m);
            await dispatch.PrepareAsync(match.Id, sell);
            var makerReceipt = await dispatch.DispatchAsync(match.Id, sell);
            journal.Maker = makerReceipt.Record.Accepted.Submitted.Order;
            await dispatch.PrepareAsync(match.Id, buy); await dispatch.DispatchAsync(match.Id, buy);
            journal.Reject = true;
            await dispatch.PrepareAsync(match.Id, denied); await dispatch.DispatchAsync(match.Id, denied);
            await dispatch.PrepareAsync(match.Id, preparedUnknown); // no RPC
            // Historical fills must settle after trading closes.
            clock.Now = running.Match.TradingEndsAtUtc!.Value;
            await repo.UpdateAsync(match.Id, running.Version, m => m.BeginFinalization(clock.Now));
            var consumer = new ArenaDeliveryConsumer(cs, journal);
            var firstProgress = await consumer.ProcessNextAsync(match.Id);
            Require(firstProgress.LastCommandSequence == 1, "Maker reconciled before fill.");
            // Force checkpoint failure AFTER M07 fill commits. Retrying must not debit twice.
            await using var sql = new NpgsqlConnection(cs); await sql.OpenAsync();
            async Task Exec(string query) { await using var cmd = new NpgsqlCommand(query, sql); await cmd.ExecuteNonQueryAsync(); }
            await Exec("""
                CREATE FUNCTION qd_arena.fail_settlement_checkpoint() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'forced checkpoint failure'; END; $$;
                CREATE TRIGGER fail_settlement_checkpoint BEFORE UPDATE ON qd_arena.settlement_checkpoints FOR EACH ROW EXECUTE FUNCTION qd_arena.fail_settlement_checkpoint();
                """);
            try { await Expect<PostgresException>(() => consumer.ProcessNextAsync(match.Id)); }
            finally { await Exec("DROP TRIGGER fail_settlement_checkpoint ON qd_arena.settlement_checkpoints; DROP FUNCTION qd_arena.fail_settlement_checkpoint();"); }
            await using (var db = new QuantDeskDbContext(options))
                Require(await db.EquitySettlements.CountAsync(e => e.SessionId == match.SessionId) == 1, "Fill committed before checkpoint failure.");
            // Two concurrent consumers must serialize and advance exactly two commands.
            var progress = await Task.WhenAll(consumer.ProcessNextAsync(match.Id), new ArenaDeliveryConsumer(cs, journal).ProcessNextAsync(match.Id));
            Require(progress.Select(x => x.LastCommandSequence).Order().SequenceEqual(new long[] { 2, 3 }), "Serialized replay then rejection.");
            Require(!(await consumer.ProcessNextAsync(match.Id)).AppliedCommand, "Empty page is a no-op.");
            await using (var db = new QuantDeskDbContext(options))
            {
                var holds = await db.EquityOrderReservations.AsNoTracking().Where(h => h.SessionId == match.SessionId).ToDictionaryAsync(h => h.OrderId);
                Require(holds[buy].Status == EquityReservationStatus.Filled && holds[sell].FilledQuantity == 1 && holds[sell].ReservedShares == 1, "Full buy and partial sell.");
                Require(holds[denied].Status == EquityReservationStatus.Released && holds[unknown].Status == EquityReservationStatus.Active, "Only confirmed rejection releases hold.");
                var accounts = await db.ComptesTrading.AsNoTracking().Where(a => ids.Contains(a.OwnerUserId)).ToListAsync();
                Require(accounts.Single(a => a.Id == buyer).CashBalance == 910m && accounts.Single(a => a.Id == seller).CashBalance == 1090m && accounts.Single(a => a.AccountType == "Personal").CashBalance == 777m, "Cash conservation and personal isolation.");
                var positions = await db.PositionsAction.AsNoTracking().Where(p => p.CompteTradingId == buyer || p.CompteTradingId == seller).ToListAsync();
                Require(positions.Single(p => p.CompteTradingId == buyer).Quantity == 1 && positions.Single(p => p.CompteTradingId == seller).Quantity == 1, "Share conservation.");
                Require(await db.EquitySettlements.CountAsync(e => e.SessionId == match.SessionId) == 1, "Exactly one settlement receipt.");
            }
            await Expect<InvalidOperationException>(() => new ArenaClosureCoordinator(cs, journal, clock).CloseAsync(match.Id));
            await using (var db = new QuantDeskDbContext(options))
                Require((await db.EquityOrderReservations.AsNoTracking().SingleAsync(h => h.OrderId == preparedUnknown)).Status == EquityReservationStatus.Active, "Absent prepared submission retains hold and blocks closure.");
            // Engine rejection without durable dispatch authorization must not move cursor or release anything.
            await journal.SubmitOrderAsync(unknown, ExchangeWire.CreateOrder(match.SessionId, "AAPL", unknown, buyer, W.Side.Buy, 100m, 1));
            await Expect<InvalidOperationException>(() => consumer.ProcessNextAsync(match.Id));
            await Expect<InvalidOperationException>(() => new ArenaDeliveryConsumer(cs, new Journal(scope)).ProcessNextAsync(match.Id));
            await using (var cursorCheck = new NpgsqlCommand("SELECT last_command_sequence FROM qd_arena.settlement_checkpoints WHERE match_id=@match", sql))
            {
                cursorCheck.Parameters.AddWithValue("match", match.Id);
                Require(await cursorCheck.ExecuteScalarAsync() is 3L, "Unverified decision must not advance cursor.");
            }
            await using (var db = new QuantDeskDbContext(options))
                Require((await db.EquityOrderReservations.AsNoTracking().SingleAsync(h => h.OrderId == unknown)).Status == EquityReservationStatus.Active, "Unknown outcome retains hold.");
            Console.WriteLine("PASS: ordered Arena fills, partial hold, durable rejection, crash/replay, concurrent checkpoint, unknown decision and personal isolation (journal double)");
            }
        }
        finally
        {
            if (seeded)
            {
                await using var c = new NpgsqlConnection(cs); await c.OpenAsync();
                await using var tx = await c.BeginTransactionAsync();
                await using var cmd = new NpgsqlCommand("""
                    DELETE FROM qd_arena.rematch_intents WHERE source_match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.private_room_tickets WHERE request_id IN (SELECT request_id FROM qd_arena.matchmaking_tickets WHERE user_id=ANY(@owners));
                    DELETE FROM qd_arena.matchmaking_tickets WHERE user_id=ANY(@owners);
                    DELETE FROM qd_arena.match_forfeits WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.match_completions WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.risk_results WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.final_results WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.cancellation_intents WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.settlement_checkpoints WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM public.equity_trade_settlements WHERE buyer_account_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.positions_action WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM qd_arena.dispatch_intents WHERE order_id IN (SELECT order_id FROM qd_arena.order_admissions WHERE owner_id=ANY(@owners));
                    DELETE FROM qd_arena.market_launches WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.dispatch_journals WHERE match_id IN (SELECT match_id FROM qd_arena.arena_participants WHERE competitor_id=ANY(@owners));
                    DELETE FROM qd_arena.order_admissions WHERE owner_id=ANY(@owners);
                    DELETE FROM qd_arena.market_cycles WHERE match_id IN (SELECT match_id FROM qd_arena.liquidity_accounts WHERE owner_id=ANY(@owners));
                    DELETE FROM qd_arena.liquidity_accounts WHERE owner_id=ANY(@owners);
                    DELETE FROM public.equity_order_reservations WHERE account_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.cash_journal WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.portefeuilles WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.comptes_trading WHERE owner_user_id=ANY(@owners);
                    DELETE FROM public.utilisateurs WHERE id=ANY(@owners);
                    """, c, tx);
                cmd.Parameters.AddWithValue("owners", genesis is null ? ids : ids.Append(genesis.OwnerId).ToArray()); await cmd.ExecuteNonQueryAsync(); await tx.CommitAsync();
            }
        }
        Console.WriteLine(marketRunner ? "M13 ARENA MARKET RUNNER SMOKE PASSED - FIXTURE ACCOUNTS REMOVED" : blockedRefresh ? "M13 ARENA BLOCKED QUOTE REFRESH SMOKE PASSED - FIXTURE ACCOUNTS REMOVED" : refresh ? "M13 ARENA QUOTE REFRESH SMOKE PASSED - FIXTURE ACCOUNTS REMOVED" : liquidity ? "M13 ARENA LIQUIDITY FINANCE SMOKE PASSED - FIXTURE ACCOUNTS REMOVED" : closure ? "M13 ARENA SEALED CLOSURE SMOKE PASSED - FIXTURE ACCOUNTS REMOVED" : cancellation ? "M13 ARENA CANCELLATION AND TERMINAL SMOKE PASSED - FIXTURE ACCOUNTS REMOVED" : "M13 ARENA ORDERED SETTLEMENT SMOKE PASSED - FIXTURE ACCOUNTS REMOVED");
    }
    private static async Task RunBlockedRefreshAsync(string cs, DbContextOptions<QuantDeskDbContext> options,
        ArenaPvpOrderAdmissionService admission, ArenaMatchSnapshot running, ManualClock clock, Journal journal,
        ArenaOrderDispatcher dispatch, ArenaLiquidityGenesis maker)
    {
        var match=running.Match;
        var policy=new ArenaMarketPolicy(100,9000,8900,9100,3,42,2,3,2,2,2,20,40,10,2);
        var plan=await new ArenaMarketPlanStore(cs,journal,clock,policy).PlanCurrentAsync(match.Id);
        var q=plan.Quotes[0];
        await admission.ReserveLiquidityAsync(match.Id,match.SessionId,q.OrderId,"AAPL",q.Quote.Side,q.Quote.Quantity,q.Quote.LimitPrice);
        await dispatch.PrepareAsync(match.Id,q.OrderId);
        clock.Now=clock.Now.AddSeconds(2);
        var refresh=new ArenaQuoteRefreshCoordinator(cs,journal,clock,policy);
        await Expect<InvalidOperationException>(()=>refresh.RefreshAsync(match.Id));
        await using var db=new QuantDeskDbContext(options);
        Require(journal.Receipts.Count==0 && (await db.EquityOrderReservations.SingleAsync(h=>h.OrderId==q.OrderId)).Status==EquityReservationStatus.Active,"Stale prepared order with no durable receipt is neither sent nor released.");
        Console.WriteLine("PASS: stale prepared quote without durable receipt blocks replacement and retains hold (journal double)");
        var recover=new ArenaQuoteRefreshCoordinator(cs,new ExpiryTransport(journal),clock,policy);
        var refreshed=await recover.RefreshAsync(match.Id);
        Require(refreshed.Step==1 && journal.Receipts[0].Record.Rejected?.RejectedSubmit?.OrderId==q.OrderId.ToString("D"),"Expired maker decision is journaled with original payload.");
        await using var after=new QuantDeskDbContext(options);
        Require((await after.EquityOrderReservations.SingleAsync(h=>h.OrderId==q.OrderId)).Status==EquityReservationStatus.Released,"Only ordered rejection releases the stale hold.");
        Console.WriteLine("PASS: stale prepared quote durably expired, hold reconciled and replacement resumed (journal double)");
        var pending=Guid.NewGuid(); var player=match.Participants.First().Competitor.Id;
        await admission.ReserveAsync(match.Id,player,match.SessionId,pending,"AAPL",EquityReservationSide.Buy,1,90m);
        await dispatch.PrepareAsync(match.Id,pending);
        clock.Now=match.TradingEndsAtUtc!.Value;
        var repo=new ArenaMatchRepository(cs);
        var snapshot=await repo.ReadAsync(match.Id) ?? throw new InvalidOperationException("Fixture match missing.");
        await repo.UpdateAsync(match.Id,snapshot.Version,m=>m.BeginFinalization(clock.Now));
        var closed=await new ArenaClosureCoordinator(cs,new ExpiryTransport(journal),clock).CloseAsync(match.Id);
        Require(closed.FinancialState.ReadyForScoring && journal.Receipts.Single(r=>OutcomeWire.CommandId(r.Record)==pending.ToString("D")).Record.Rejected is not null,"Missing terminal participant submission rejected before seal.");
        Console.WriteLine("PASS: absent prepared participant submission durably expired and terminal closure sealed (journal double)");
    }
    private static ArenaMarketPolicy RunnerPolicy() => new(100,9000,8900,9100,3,42,2,3,2,2,2,20,40,10,2);

    private static async Task RunMarketRunnerAsync(string cs,ArenaMatchRepository repo,ArenaMatchSnapshot running,ManualClock clock,ArenaLiquidityGenesis maker,bool scoreTrade,Journal? preparedJournal,string? forfeitReason)
    {
        var id=running.Match.Id;
        var policy=RunnerPolicy();
        var runner=new ArenaMarketRunner(cs,clock,policy);
        await Expect<InvalidOperationException>(()=>new ArenaMarketRunner(cs,clock,policy with {Levels=32,IntervalSeconds=1}).PrepareAsync(id));
        var launch=await runner.PrepareAsync(id);
        Require(await runner.PrepareAsync(id)==launch && launch.Scope.LiquidityAccountId==maker.AccountId,"Durable maker launch.");
        await Expect<InvalidOperationException>(()=>new ArenaMarketRunner(cs,clock,policy with {Seed=99}).PrepareAsync(id));
        await Expect<InvalidOperationException>(()=>runner.StepAsync(id,new Journal(launch.Scope)));
        var journal=preparedJournal ?? new Journal(launch.Scope,launch.JournalEpoch) {LoseRegisterReply=true};
        if (preparedJournal is null) await Expect<TimeoutException>(()=>runner.StepAsync(id,journal));
        Require(journal.Receipts.Count==1,"Registration persisted in exchange before lost reply.");
        await Expect<InvalidOperationException>(()=>new ArenaCompletionStore(cs,journal,clock).CompleteAsync(id));
        var first=await runner.StepAsync(id,journal);
        Require(first.Refresh?.Step==0 && first.Refresh.ReconciledSequence==5 && journal.Receipts.Count==5,"Initial registration reconciled and ladder submitted.");
        Require((await runner.StepAsync(id,journal))==first,"Same tick retry.");
        await Expect<InvalidOperationException>(()=>runner.StepAsync(id,new Journal(launch.Scope,launch.JournalEpoch)));
        clock.Now=clock.Now.AddSeconds(4);
        var next=await runner.StepAsync(id,journal);
        Require(next.Refresh?.Step==2 && next.Refresh.ReconciledSequence==13,"Skipped tick and replacement.");
        await Expect<InvalidOperationException>(()=>new ArenaFinalResultStore(cs,journal,clock).ScoreAsync(id));
        decimal paid=0m;
        if(scoreTrade)
        {
            // Cross one of the currently resting maker asks with a funded participant.
            journal.Maker=journal.Receipts.Where(r=>OutcomeWire.Sequence(r.Record)>9)
                .Select(r=>r.Record.Accepted?.Submitted?.Order).First(o=>o?.Side==W.Side.Sell)!;
            paid=journal.Maker.LimitPriceUnits/10000m;
            journal.FillTimeMicros=launch.Scope.StartsAtMicros+4_000_000;
            var user=running.Match.Participants.OrderBy(p=>p.Slot).First().Competitor.Id;
            var order=Guid.NewGuid();
            var live = new ArenaLiveTradingService(cs,id,clock,(scope,epoch) =>
            {
                Require(scope==launch.Scope && epoch==launch.JournalEpoch,"Live service derives exact launch scope.");
                return journal;
            });
            var other=running.Match.Participants.Single(p=>p.Competitor.Id!=user).Competitor.Id;
            await Expect<KeyNotFoundException>(()=>live.OrdersAsync(Guid.NewGuid(),id,default));
            await Expect<KeyNotFoundException>(()=>live.OrdersAsync(user,Guid.NewGuid(),default));
            Require((await live.MarketAsync(user,id,default))?.Step==2,"Participant sees latest planned reference tick.");
            // A real PostgreSQL transaction holds the same per-match advisory lock.
            // The pre-admission timeout must leave no order, no hold and no receipt.
            await using (var blocker = new NpgsqlConnection(cs))
            {
                await blocker.OpenAsync();
                await using var blockingTx = await blocker.BeginTransactionAsync();
                await using var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))", blocker, blockingTx);
                lockCommand.Parameters.AddWithValue("key", $"qd-arena-market-run:{id:D}");
                await lockCommand.ExecuteNonQueryAsync();
                bool timedOut = false;
                try { await live.SubmitAsync(user,id,order,"Buy",1,paid,default); }
                catch (InvalidOperationException ex) when (ex.Message == "Market busy; retry same command." && ex.InnerException is PostgresException { SqlState: "55P03" })
                { timedOut = true; }
                Require(timedOut && (await live.OrdersAsync(user,id,default)).Count==0 &&
                    (await live.PortfolioAsync(user,id,default)).ReservedCash==0m && journal.Receipts.Count==13,
                    "Lock timeout cannot admit or reserve an order.");
                await blockingTx.CommitAsync();
            }
            Console.WriteLine("PASS: real PostgreSQL market lock timeout before admission; same-ID retry follows (journal double)");
            journal.LoseSubmitReply=true;
            await Expect<TimeoutException>(()=>live.SubmitAsync(user,id,order,"Buy",1,paid,default));
            var pending=(await live.OrdersAsync(user,id,default)).Single();
            Require(pending.SubmissionState=="PendingDecision" && pending.ReservationStatus=="Active","Lost response retains hold and pending decision.");
            await Expect<InvalidOperationException>(()=>live.SubmitAsync(user,id,order,"Buy",2,paid,default));
            var decision=await live.SubmitAsync(user,id,order,"Buy",1,paid,default);
            Require(decision.Decision=="Accepted" && decision.Reconciled && journal.Receipts.Count==14,"Player purchase recovered and reconciled once.");
            journal.Maker=null;
            var portfolio=await live.PortfolioAsync(user,id,default);
            Require(portfolio.CashBalance==1000m-paid && portfolio.Positions.Single().Quantity==1,"Player portfolio reads settled assets.");
            Require((await live.OrdersAsync(other,id,default)).Count==0,"Opponent order privacy.");
            var resting=Guid.NewGuid(); var cancel=Guid.NewGuid();
            Require((await live.SubmitAsync(user,id,resting,"Buy",1,1m,default)).Reconciled,"Resting buy accepted.");
            await Expect<KeyNotFoundException>(()=>live.CancelAsync(other,id,resting,cancel,default));
            journal.LoseCancelReply=true;
            await Expect<TimeoutException>(()=>live.CancelAsync(user,id,resting,cancel,default));
            Require((await live.OrdersAsync(user,id,default)).Single(o=>o.OrderId==resting).ReservationStatus=="Active","Unknown cancel retains reservation.");
            var cancelled=await live.CancelAsync(user,id,resting,cancel,default);
            var row=(await live.OrdersAsync(user,id,default)).Single(o=>o.OrderId==resting);
            Require(cancelled.Reconciled && row.ReservationStatus=="Released" && row.CancellationState=="Accepted" && journal.Receipts.Count==16,"Cancel retry releases hold once.");
            Require((await live.PortfolioAsync(user,id,default)).ReservedCash==0m,"Cancelled order restores available cash.");
            Console.WriteLine("PASS: live trading service, lost submit/cancel reply, own portfolio, order privacy and reconciled holds (journal double)");
        }
        ArenaForfeit? expectedForfeit=null;
        if(forfeitReason is not null)
        {
            var firstOwner=running.Match.Participants.OrderBy(p=>p.Slot).First().Competitor.Id;
            var otherOwner=running.Match.Participants.Single(p=>p.Competitor.Id!=firstOwner).Competitor.Id;
            var store=new ArenaForfeitStore(cs,clock);
            await Expect<KeyNotFoundException>(()=>store.SurrenderAsync(id,Guid.NewGuid()));
            if(forfeitReason=="Surrender") expectedForfeit=await store.SurrenderAsync(id,firstOwner);
            else
            {
                var tracker=new ArenaContactTracker();
                var started=running.Match.StartedAtUtc!.Value;
                tracker.Observe(id,1,started);tracker.Observe(id,2,started);
                tracker.Observe(id,2,started.AddSeconds(20));clock.Now=started.AddSeconds(29);tracker.Observe(id,2,clock.Now);
                var frozen=await new ArenaMarketRunner(cs,clock,policy,tracker.AbandonedSlot).StepAsync(id,journal);
                Require(frozen.Refresh is null && frozen.Closure is null,"Abandonment freezes without premature native seal.");
                expectedForfeit=await store.ReadAsync(id);
            }
            Require(expectedForfeit is not null && expectedForfeit.ForfeiterId==firstOwner && expectedForfeit.Reason==forfeitReason,"Durable correct forfeiter and reason.");
            Require(await store.SurrenderAsync(id,otherOwner)==expectedForfeit,"First adjudication cannot be reversed by a retry or the other participant.");
            var head=journal.Receipts.Count;
            var frozenRunner=new ArenaMarketRunner(cs,clock,policy);
            var live=new ArenaLiveTradingService(cs,id,clock,(_,_)=>journal);
            await Expect<InvalidOperationException>(()=>live.SubmitAsync(firstOwner,id,Guid.NewGuid(),"Buy",1,1m,default));
            await Expect<InvalidOperationException>(()=>live.SubmitAsync(otherOwner,id,Guid.NewGuid(),"Buy",1,1m,default));
            Require((await frozenRunner.StepAsync(id,journal)).Refresh is null && journal.Receipts.Count==head,"Forfeiture fences both players and maker; no new native commands.");
            Console.WriteLine($"PASS: {forfeitReason} persists, first decision wins, both players and maker fenced (journal double)");
        }
        long finalSequence=scoreTrade ? 20L : 17L;
        if(expectedForfeit is not null)
        {
            var micros=(clock.Now.UtcTicks-DateTimeOffset.UnixEpoch.UtcTicks)/10;
            journal.RequestedFreezeAt=(micros/1000+1)*1000;
            journal.LoseFreezeReply=true;
            await Expect<TimeoutException>(()=>runner.StepAsync(id,journal));
            Require(journal.FrozenAt==journal.RequestedFreezeAt && (await repo.ReadAsync(id))!.Match.State==ArenaMatchState.Running,"Lost freeze acknowledgement leaves durable cutoff and recoverable database state.");
            clock.Now=ExchangeWire.ToUtc(journal.FrozenAt).AddMilliseconds(1);
        }
        else clock.Now=running.Match.TradingEndsAtUtc!.Value;
        var close=await runner.StepAsync(id,journal);
        var closed=close.Closure ?? throw new InvalidOperationException("Automatic finalization returned no closure.");
        Require(closed.FinancialState.ReadyForScoring && closed.Seal.HighWatermark==finalSequence,"Automatic finalization and seal.");
        Require((await repo.ReadAsync(id))!.Match.State==ArenaMatchState.Finalizing,"Scoring remains separate.");
        Require((await runner.StepAsync(id,journal)).Closure?.Seal==closed.Seal,"Restart returns same durable seal.");
        Console.WriteLine("PASS: durable market launch, registration lost reply, budget/epoch/policy fencing, skipped tick and automatic closure (journal double)");
        var scoring = new ArenaFinalResultStore(cs,journal,clock);
        await Expect<InvalidOperationException>(()=>new ArenaFinalResultStore(cs,new Journal(launch.Scope),clock).ScoreAsync(id));
        var result=await scoring.ScoreAsync(id);
        var effectiveEnd=ExchangeWire.ToUtc(journal.FrozenAt==0?launch.Scope.EndsAtMicros:journal.FrozenAt);
        int finalStep=policy.StepAt(ExchangeWire.ToUtc(launch.Scope.StartsAtMicros),effectiveEnd,effectiveEnd.AddTicks(-1));
        if(expectedForfeit is not null) Require(result.TradingEndTicks==effectiveEnd.UtcTicks && effectiveEnd<running.Match.TradingEndsAtUtc!.Value && closed.Seal.FrozenAtMicros==journal.FrozenAt,"Early settlement uses durable native cutoff, not scheduled end.");
        Require(result.MarkStep==finalStep && result.MarkUnits==policy.ReferenceAt(finalStep) && finalStep>=2,"Scheduled final mark, not last refreshed tick.");
        if(scoreTrade)
        {
            var gain=result.MarkUnits/10000m-paid;
            Require((expectedForfeit is not null || gain>0) && result.WinnerId==ArenaFinalScoring.Winner(result.First,result.Second) && result.First.Cash==1000m-paid && result.First.Shares==1 &&
                result.First.RealizedPnl==0m && result.First.UnrealizedPnl==gain && result.First.TotalPnl==gain &&
                result.First.FinalEquity==1000m+gain && result.First.ReturnFraction==gain/1000m && result.Second.FinalEquity==1000m,"Settled purchase valued at scheduled final mark, winner and P&L.");
        }
        else Require(result.WinnerId is null && result.First.FinalEquity==1000m && result.Second.FinalEquity==1000m && result.First.TotalPnl==0 && result.Second.TotalPnl==0,"Cash-only no-trade draw.");
        Require(result.First.AccountId!=maker.AccountId && result.Second.AccountId!=maker.AccountId && result.FinalSequence==finalSequence,"Maker excluded; exact sealed head.");
        var retries=await Task.WhenAll(scoring.ScoreAsync(id),scoring.ScoreAsync(id));
        Require(retries.All(r=>r==result),"Concurrent exact score retry.");
        await using(var sql=new NpgsqlConnection(cs))
        {
            await sql.OpenAsync();
            await using var q=new NpgsqlCommand("SELECT count(*) FROM qd_arena.final_results WHERE match_id=@id",sql);
            q.Parameters.AddWithValue("id",id);
            Require(await q.ExecuteScalarAsync() is 1L,"One durable final result.");
        }
        Console.WriteLine(scoreTrade ? "PASS: settled purchase, final mark, unrealized P&L and winner (journal double)" : "PASS: final scheduled mark, no-trade draw, maker exclusion, sealed head and concurrent immutable result retry (journal double)");
        Console.WriteLine("M13 ARENA FINAL RESULT SMOKE PASSED");
        var analytics=new ArenaRiskResultStore(cs,journal,clock);
        var risk=await analytics.CalculateAsync(id);
        Require(risk.FinalSequence==finalSequence && risk.ExecutionCount==(scoreTrade?1:0) && risk.Players.Length==2,"Sealed risk scope and execution count.");
        var firstRisk=risk.Players[0]; var secondRisk=risk.Players[1];
        Require(firstRisk.Points.Length==finalStep+2 && firstRisk.Points[0].Equity==1000m &&
            firstRisk.Points[^1].Equity==result.First.FinalEquity && firstRisk.Metrics.TotalReturn==result.First.ReturnFraction &&
            secondRisk.Points.All(p=>p.Equity==1000m) && secondRisk.Metrics.PeriodSharpe is null,"Exact final reconciliation and flat opponent.");
        if(scoreTrade) Require(firstRisk.Points[2].Shares==0 && firstRisk.Points[3].Shares==1,"Execution at exact interval boundary enters next sample.");
        else Require(firstRisk.Points.All(p=>p.Equity==1000m) && firstRisk.Metrics.MaximumDrawdown==0 && firstRisk.Metrics.PeriodSharpe is null,"No-trade risk curve.");
        var riskRetries=await Task.WhenAll(analytics.CalculateAsync(id),analytics.CalculateAsync(id));
        Require(riskRetries.All(r=>System.Text.Json.JsonSerializer.Serialize(r)==System.Text.Json.JsonSerializer.Serialize(risk)),"Immutable risk retry.");
        if(scoreTrade)
        {
            var fill=journal.Receipts.SelectMany(r=>r.Record.Accepted?.Submitted?.Fills.AsEnumerable() ?? Enumerable.Empty<W.EquityFill>()).Single();
            var price=fill.ExecutionPriceUnits;
            // Mutated journal data must fail even when the sealed head is unchanged.
            fill.ExecutionPriceUnits=price-1;
            try { await Expect<InvalidDataException>(()=>analytics.CalculateAsync(id)); }
            finally { fill.ExecutionPriceUnits=price; }
        }
        Console.WriteLine("PASS: sealed equity replay, execution-time sampling, final mark, flat risk and immutable retry (journal double)");
        Console.WriteLine("M13 ARENA RISK ANALYTICS SMOKE PASSED");
        var history=new ArenaCompletedHistory(cs);
        var owner=result.First.CompetitorId;
        Require(await history.GetAsync(owner,id) is null && (await history.ListAsync(owner)).Entries.Count==0,"Uncompleted result not published.");
        var completion=new ArenaCompletionStore(cs,journal,clock);
        var priorVersion=(await repo.ReadAsync(id))!.Version;
        async Task Sql(string sql)
        {
            await using var conn=new NpgsqlConnection(cs); await conn.OpenAsync();
            await using var cmd=new NpgsqlCommand(sql,conn); await cmd.ExecuteNonQueryAsync();
        }
        await Sql("""
            CREATE FUNCTION qd_arena.fail_completion() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF NEW.state=7 THEN RAISE EXCEPTION 'forced completion failure'; END IF; RETURN NEW; END; $$;
            CREATE TRIGGER fail_completion BEFORE UPDATE ON qd_arena.arena_matches FOR EACH ROW EXECUTE FUNCTION qd_arena.fail_completion();
            """);
        try { await Expect<PostgresException>(()=>completion.CompleteAsync(id)); }
        finally { await Sql("DROP TRIGGER fail_completion ON qd_arena.arena_matches; DROP FUNCTION qd_arena.fail_completion();"); }
        Require((await repo.ReadAsync(id))!.Match.State==ArenaMatchState.Finalizing && await history.GetAsync(owner,id) is null,"Completion evidence and state rollback together.");
        clock.Now=clock.Now.AddTicks(17);
        var completions=await Task.WhenAll(completion.CompleteAsync(id),completion.CompleteAsync(id));
        var completed=completions[0]; var persisted=(await repo.ReadAsync(id))!;
        Require(persisted.Match.State==ArenaMatchState.Completed && persisted.Match.CompletedAtUtc==clock.Now && persisted.Version==priorVersion+1 && !persisted.Match.IsTradingWindowOpen(clock.Now),"Exact completion round trip and one version increment.");
        Require(completions.All(x=>System.Text.Json.JsonSerializer.Serialize(x)==System.Text.Json.JsonSerializer.Serialize(completed)),"Concurrent completion idempotency.");
        Require(completed.Final==result && completed.Risk.FinalSequence==finalSequence,"Existing result preserved.");
        await Expect<InvalidOperationException>(()=>repo.UpdateAsync(id,persisted.Version,_=>{}));
        await Expect<InvalidOperationException>(()=>new ArenaCompletionStore(cs,new Journal(launch.Scope),clock).CompleteAsync(id));
        var read=await history.GetAsync(owner,id); var list=await history.ListAsync(owner,1);
        Require(read?.Final==result && list.Entries.Count==1 && list.Entries[0].OpponentId==result.Second.CompetitorId && list.Entries[0].WinnerId==completed.CompetitiveWinner && list.Next is null,"Historical result and participant summary.");
        Require(completed.Forfeit==expectedForfeit && read?.Forfeit==expectedForfeit && list.Entries[0].ForfeitureReason==expectedForfeit?.Reason,"Forfeiture remains durable through completion and history.");
        if(expectedForfeit is not null) Require(completed.CompetitiveWinner==result.Second.CompetitorId && completed.Final==result,"Competitive result overrides equity winner without altering financial result.");
        Require((await history.ListAsync(owner,1,new ArenaHistoryCursor(completed.CompletedTicks,id))).Entries.Count==0,"Exclusive history cursor.");
        Require(await history.GetAsync(maker.OwnerId,id) is null && (await history.ListAsync(maker.OwnerId)).Entries.Count==0 && await history.GetAsync(Guid.NewGuid(),id) is null,"Maker and outsider excluded.");
        var activityReader=new ArenaActivityReader(cs);
        var activity=await activityReader.ReadAsync(owner,id) ?? throw new InvalidOperationException("Missing completed activity.");
        var otherActivity=await activityReader.ReadAsync(result.Second.CompetitorId,id) ?? throw new InvalidOperationException("Missing opponent activity.");
        Require(activity.Completed && activity.Checkpoint==finalSequence && activity.Prints.Length==(scoreTrade?1:0) && activity.Orders.Length==(scoreTrade?2:0),"Completed activity contains exactly settled prints and own admissions.");
        Require(otherActivity.Orders.Length==0 && otherActivity.Prints.All(p=>p.YourSide is null && p.YourOrderId is null),"Anonymous public tape never exposes counterparty identity or order ID.");
        if(scoreTrade) Require(activity.Prints.Single().YourSide=="Buy" && activity.Prints.Single().Quantity==1 && activity.Prints.Single().Price==paid && activity.Prints.Single().AtUtc==ExchangeWire.ToUtc(launch.Scope.StartsAtMicros+4_000_000) && activity.Orders.Any(o=>o.CancellationDecision=="Accepted"),"Verified fill timestamp, quantity, price and cancellation outcome.");
        Require(await activityReader.ReadAsync(Guid.NewGuid(),id) is null && await activityReader.ReadAsync(maker.OwnerId,id) is null,"Activity owner fencing.");
        if(expectedForfeit is not null)
        {
            Require(activity.EndsAtUtc==effectiveEnd && firstRisk.Points[^1].UtcTicks==effectiveEnd.UtcTicks && clock.Now<running.Match.TradingEndsAtUtc!.Value,"Early completion and replay end at native cutoff.");
            var profiles=new ArenaOpponentProfileStore(repo);
            var opponent=result.Second.CompetitorId;
            Require(await profiles.ReadAsync(id,Guid.NewGuid()) is null && await profiles.AvatarAsync(id,Guid.NewGuid()) is null,"Outsider profile fenced.");
            Require((await profiles.VisibilityAsync(opponent))==new ArenaProfileVisibility(false,false) && (await profiles.ReadAsync(id,owner))?.Career is null,"Profile private by default.");
            await profiles.VisibilityAsync(opponent,new(false,true));
            Require((await profiles.ReadAsync(id,owner))?.Career==new ArenaOpponentCareer(1,1,0,0),"Opt-in career counts competitive forfeiture win.");
            await profiles.VisibilityAsync(opponent,new(false,false));
            Require((await profiles.ReadAsync(id,owner))?.Career is null && await profiles.AvatarAsync(id,owner) is null,"Revocation hides future profile reads.");
            var rematches=new ArenaMatchmakingService(repo,clock,new[]{running.Match.Rules});
            await Expect<KeyNotFoundException>(()=>rematches.RematchAsync(id,Guid.NewGuid(),true));
            var invitation=await rematches.RematchAsync(id,owner,true);
            Require(invitation.State=="Pending" && invitation.NextMatchId is null && invitation.YourAccepted,"One consent never creates a match.");
            var discovered=await new ArenaMatchmakingService(repo,clock,new[]{running.Match.Rules}).SocialInboxAsync(opponent);
            Require(discovered.Invitations.Any(x=>x.Kind=="Rematch"&&x.Id==id&&x.Incoming&&x.State=="Pending"),"Incoming rematch discoverable without retained ticket.");
            Require((await rematches.SocialInboxAsync(Guid.NewGuid())).Invitations.Count==0,"Rematch inbox outsider privacy.");
            if(forfeitReason=="Surrender")
            {
                var paired=await rematches.RematchAsync(id,opponent,true);
                Require(paired.State=="Created" && paired.NextMatchId.HasValue && paired.NextTicket is not null,"Both consent to one rematch.");
                var newMatch=(await repo.ReadAsync(paired.NextMatchId!.Value))!.Match;
                Require(newMatch.Rules.Version==running.Match.Rules.Version && newMatch.Rules.StartingCash==running.Match.Rules.StartingCash && newMatch.Rules.TradingDuration==running.Match.Rules.TradingDuration && newMatch.Rules.WarmupDuration==running.Match.Rules.WarmupDuration && newMatch.Rules.CountdownDuration==running.Match.Rules.CountdownDuration && newMatch.Participants.All(p=>p.TradingAccountId is null),"Same rules; no automatic funding.");
                Require((await rematches.RematchAsync(id,owner,true)).NextMatchId==paired.NextMatchId,"Idempotent rematch recovery.");
            }
            else Require((await rematches.RematchAsync(id,opponent,false)).State=="Declined" && (await rematches.RematchAsync(id,owner,true)).NextMatchId is null,"Decline prevents pairing.");
            Console.WriteLine($"PASS: {forfeitReason} early settlement, replay cutoff, profile privacy and rematch consent (journal double)");
        }
        Console.WriteLine("PASS: participant-scoped activity, exact execution time, anonymous tape and order outcomes (journal double)");
        Console.WriteLine("PASS: atomic completion, rollback, exact UTC, concurrent retry, terminal fencing and participant history (journal double)");
        Console.WriteLine("M13 ARENA COMPLETION SMOKE PASSED");
    }
    private static async Task RunRefreshAsync(string cs, DbContextOptions<QuantDeskDbContext> options,
        ArenaMatchRepository repo, ArenaPvpOrderAdmissionService admission, ArenaMatchSnapshot running,
        ManualClock clock, Journal journal, ArenaOrderDispatcher dispatch, ArenaLiquidityGenesis maker)
    {
        var match = running.Match;
        var policy = new ArenaMarketPolicy(100,9000,8900,9100,3,42,2,3,2,2,2,20,40,10,2);
        var planner = new ArenaMarketPlanStore(cs,journal,clock,policy);
        var refresh = new ArenaQuoteRefreshCoordinator(cs,journal,clock,policy);
        async Task<List<EquityOrderReservation>> Holds()
        {
            await using var db = new QuantDeskDbContext(options);
            return await db.EquityOrderReservations.AsNoTracking().Where(h=>h.AccountId==maker.AccountId).ToListAsync();
        }
        var initial = await planner.PlanCurrentAsync(match.Id);
        // A process dies after reserve but before Prepare. On the next tick this quote must
        // be released without transmitting it to the exchange.
        var abandoned = initial.Quotes[0];
        await admission.ReserveLiquidityAsync(match.Id,match.SessionId,abandoned.OrderId,"AAPL",abandoned.Quote.Side,abandoned.Quote.Quantity,abandoned.Quote.LimitPrice);
        clock.Now = clock.Now.AddSeconds(2);
        journal.LoseSubmitReply = true;
        await Expect<TimeoutException>(()=>refresh.RefreshAsync(match.Id));
        Require(journal.Receipts.Count==1 && (await Holds()).Single(h=>h.OrderId==abandoned.OrderId).Status==EquityReservationStatus.Released,"Stale unprepared hold released; lost submit reply retains current hold.");
        var first = await refresh.RefreshAsync(match.Id);
        var firstPlan = await planner.PlanCurrentAsync(match.Id);
        Require(first.Step==1 && first.Planned==4 && first.ReconciledSequence==4 && journal.Receipts.Count==4,"Lost reply recovered; every planned quote submitted once.");
        Require((await Holds()).Count(h=>h.Status==EquityReservationStatus.Active)==4,"First ladder fully reserved.");
        Require((await refresh.RefreshAsync(match.Id))==first && journal.Receipts.Count==4,"Same-tick retry does not replenish or duplicate.");
        await Expect<InvalidOperationException>(()=>new ArenaQuoteRefreshCoordinator(cs,journal,clock,policy with { Seed=43 }).RefreshAsync(match.Id));
        // Force a concurrent refresh guard conflict without racing a shared test double.
        await using (var c = new NpgsqlConnection(cs))
        {
            await c.OpenAsync(); await using var tx=await c.BeginTransactionAsync();
            await using var q=new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))",c,tx);
            q.Parameters.AddWithValue("key",$"qd-arena-refresh:{match.Id:D}"); await q.ExecuteNonQueryAsync();
            await Expect<InvalidOperationException>(()=>refresh.RefreshAsync(match.Id));
        }
        clock.Now = clock.Now.AddSeconds(2);
        journal.LoseCancelReply=true;
        await Expect<TimeoutException>(()=>refresh.RefreshAsync(match.Id));
        Require(journal.CancelCalls==1 && (await Holds()).Count(h=>h.Status==EquityReservationStatus.Active)==4,"Lost cancel acknowledgement cannot release cash or shares prematurely.");
        var second = await refresh.RefreshAsync(match.Id);
        var secondPlan = await planner.PlanCurrentAsync(match.Id);
        var holds = await Holds();
        Require(second.Step==2 && second.ReconciledSequence==12 && journal.CancelCalls==4 && journal.Receipts.Count==12,"All old cancels recovered before next ladder.");
        Require(firstPlan.Quotes.All(q=>holds.Single(h=>h.OrderId==q.OrderId).Status==EquityReservationStatus.Released) && secondPlan.Quotes.All(q=>holds.Single(h=>h.OrderId==q.OrderId).Status==EquityReservationStatus.Active),"Replacement holds do not overlap old ladder.");
        clock.Now=clock.Now.AddSeconds(2);
        var third = await refresh.RefreshAsync(match.Id);
        Require(third.Step==3 && third.ReconciledSequence==20,"Third ladder replaces second.");
        clock.Now = match.TradingEndsAtUtc!.Value;
        await Expect<InvalidOperationException>(()=>refresh.RefreshAsync(match.Id));
        await repo.UpdateAsync(match.Id,running.Version,m=>m.BeginFinalization(clock.Now));
        var closed = await new ArenaClosureCoordinator(cs,journal,clock).CloseAsync(match.Id);
        Require(closed.FinancialState.ReadyForScoring && closed.Seal.HighWatermark==24 && (await Holds()).All(h=>h.Status!=EquityReservationStatus.Active),"Quote ladder safely drained at expiry.");
        await using (var db = new QuantDeskDbContext(options))
        {
            Require((await db.ComptesTrading.SingleAsync(a=>a.Id==maker.AccountId)).CashBalance==10000m &&
                (await db.PositionsAction.SingleAsync(p=>p.CompteTradingId==maker.AccountId)).Quantity==20,"Unfilled refresh cannot create money or inventory.");
        }
        Console.WriteLine("PASS: quote refresh, stale unprepared release, lost submit/cancel replies, same-tick retry, policy/lease fencing and terminal cleanup (journal double)");
    }
    private static async Task RunLiquidityAsync(string cs,DbContextOptions<QuantDeskDbContext> options,
        ArenaMatchRepository repo,ArenaPvpOrderAdmissionService admission,ArenaMatchSnapshot running,ManualClock clock,
        Journal journal,ArenaOrderDispatcher dispatch,Guid[] ids,ArenaLiquidityGenesis maker,Guid first,Guid second)
    {
        var match=running.Match;
        Task<ArenaOrderAdmission> Quote(Guid order,EquityReservationSide side,long quantity,decimal price=90m) =>
            admission.ReserveLiquidityAsync(match.Id,match.SessionId,order,"AAPL",side,quantity,price);
        await Expect<InvalidOperationException>(()=>admission.ReserveAsync(match.Id,maker.OwnerId,match.SessionId,Guid.NewGuid(),"AAPL",EquityReservationSide.Sell,1,90m));
        await Expect<InvalidOperationException>(()=>Quote(Guid.NewGuid(),EquityReservationSide.Sell,21));
        await Expect<InvalidOperationException>(()=>Quote(Guid.NewGuid(),EquityReservationSide.Buy,112));
        await Expect<InvalidOperationException>(()=>new ArenaPvpOrderAdmissionService(repo,clock,new[]{"MSFT"}).ReserveAsync(match.Id,ids[0],match.SessionId,Guid.NewGuid(),"MSFT",EquityReservationSide.Buy,1,90m));
        var marketPolicy=new ArenaMarketPolicy(100,9000,8900,9100,3,42,2,3,2,3,2,20,40,10,2);
        var market=new ArenaMarketPlanStore(cs,journal,clock,marketPolicy);
        var plans=await Task.WhenAll(market.PlanCurrentAsync(match.Id),market.PlanCurrentAsync(match.Id));
        Require(plans[0].Step==0 && plans[0].ReferenceUnits==900000 && plans[0].Shares==20 && plans[0].CashUnits==100000000 && plans[0].Quotes.Length==6 && plans[0].Quotes.SequenceEqual(plans[1].Quotes),"Stable initial quote plan and no duplicate IDs.");
        await Expect<InvalidOperationException>(()=>new ArenaMarketPlanStore(cs,journal,clock,marketPolicy with {Seed=43}).PlanCurrentAsync(match.Id));
        await Expect<InvalidOperationException>(()=>new ArenaMarketPlanStore(cs,new Journal(journal.Scope),clock,marketPolicy).PlanCurrentAsync(match.Id));
        Require(journal.Receipts.Count==0,"Planning cannot submit.");
        clock.Now=clock.Now.AddSeconds(2);
        var nextPlan=await market.PlanCurrentAsync(match.Id);
        Require(nextPlan.Step==1 && nextPlan.ReferenceUnits==marketPolicy.ReferenceAt(1) && !nextPlan.Quotes.Select(q=>q.OrderId).Intersect(plans[0].Quotes.Select(q=>q.OrderId)).Any(),"Next tick has a new reference and distinct quote IDs.");
        clock.Now=clock.Now.AddSeconds(-1);
        await Expect<InvalidOperationException>(()=>market.PlanCurrentAsync(match.Id));
        clock.Now=clock.Now.AddSeconds(3);
        var sell=Guid.NewGuid();
        var duplicate=await Task.WhenAll(Quote(sell,EquityReservationSide.Sell,3),Quote(sell,EquityReservationSide.Sell,3));
        Require(duplicate.All(x=>x.AccountId==maker.AccountId && x.Reservation.ReservedShares==3) && duplicate.Count(x=>x.Reservation.AlreadyApplied)==1,"One maker hold on concurrent retry.");
        await Expect<InvalidOperationException>(()=>Quote(sell,EquityReservationSide.Sell,4));
        await Expect<InvalidOperationException>(()=>market.PlanCurrentAsync(match.Id));
        Console.WriteLine("PASS: durable market plans, immutable policy, journal binding, concurrent retry and old-hold fencing (journal double)");
        await Expect<InvalidOperationException>(()=>Quote(Guid.NewGuid(),EquityReservationSide.Sell,18));
        var failed=Guid.NewGuid();
        await using(var sql=new NpgsqlConnection(cs))
        {
            await sql.OpenAsync();
            async Task Exec(string text) { await using var q=new NpgsqlCommand(text,sql); await q.ExecuteNonQueryAsync(); }
            await Exec($"ALTER TABLE qd_arena.order_admissions ADD CONSTRAINT smoke_maker_admission_fail CHECK (order_id <> '{failed:D}'::uuid)");
            try { await Expect<PostgresException>(()=>Quote(failed,EquityReservationSide.Buy,1)); }
            finally { await Exec("ALTER TABLE qd_arena.order_admissions DROP CONSTRAINT smoke_maker_admission_fail"); }
        }
        await using(var db=new QuantDeskDbContext(options))
        {
            Require(!await db.EquityOrderReservations.AnyAsync(h=>h.OrderId==failed),"Late admission failure leaves no hold.");
            Require((await db.ComptesTrading.SingleAsync(a=>a.Id==maker.AccountId)).Version==1,"Late failure preserves maker account version.");
        }

        await Expect<InvalidOperationException>(()=>new ArenaOrderDispatcher(repo,new Journal(ArenaOrderDispatcher.ScopeFor(match)),clock).PrepareAsync(match.Id,sell));
        await Expect<InvalidOperationException>(()=>new ArenaOrderDispatcher(repo,new Journal(journal.Scope with {LiquidityAccountId=Guid.NewGuid()}),clock).PrepareAsync(match.Id,sell));
        await dispatch.PrepareAsync(match.Id,sell);
        journal.Maker=(await dispatch.DispatchAsync(match.Id,sell)).Record.Accepted.Submitted.Order;
        var consumer=new ArenaDeliveryConsumer(cs,journal);
        Require((await consumer.ProcessNextAsync(match.Id)).LastCommandSequence==1,"Maker submission reconciled.");
        foreach(var user in ids)
        {
            var buy=Guid.NewGuid();
            await admission.ReserveAsync(match.Id,user,match.SessionId,buy,"AAPL",EquityReservationSide.Buy,1,100m);
            await dispatch.PrepareAsync(match.Id,buy); await dispatch.DispatchAsync(match.Id,buy);
            Require((await consumer.ProcessNextAsync(match.Id)).AppliedCommand,"Player fill reconciled.");
        }
        journal.Maker=null;
        var bid=Guid.NewGuid(); await Quote(bid,EquityReservationSide.Buy,1,80m);
        await dispatch.PrepareAsync(match.Id,bid);
        journal.Maker=(await dispatch.DispatchAsync(match.Id,bid)).Record.Accepted.Submitted.Order;
        Require((await consumer.ProcessNextAsync(match.Id)).LastCommandSequence==4,"Maker bid reconciled.");
        var resale=Guid.NewGuid();
        await admission.ReserveAsync(match.Id,ids[0],match.SessionId,resale,"AAPL",EquityReservationSide.Sell,1,80m);
        await dispatch.PrepareAsync(match.Id,resale); await dispatch.DispatchAsync(match.Id,resale);
        Require((await consumer.ProcessNextAsync(match.Id)).LastCommandSequence==5,"Player resale to maker reconciled.");
        journal.Maker=null;
        var unused=Guid.NewGuid(); await Quote(unused,EquityReservationSide.Buy,1,80m);
        await using(var db=new QuantDeskDbContext(options))
        {
            var accounts=await db.ComptesTrading.AsNoTracking().Where(a=>a.Id==first || a.Id==second || a.Id==maker.AccountId).ToListAsync();
            Require(accounts.Count==3 && accounts.Single(a=>a.Id==first).CashBalance==990m && accounts.Single(a=>a.Id==second).CashBalance==910m && accounts.Single(a=>a.Id==maker.AccountId).CashBalance==10100m,"Three-account cash conservation.");
            var positions=await db.PositionsAction.AsNoTracking().Where(p=>p.CompteTradingId==first || p.CompteTradingId==second || p.CompteTradingId==maker.AccountId).ToListAsync();
            Require(positions.Single(p=>p.CompteTradingId==maker.AccountId).Quantity==19 && positions.Single(p=>p.CompteTradingId==second).Quantity==1 && positions.Where(p=>p.CompteTradingId==first).Sum(p=>p.Quantity)==0,"Both initially cash-only players acquire shares, one resells; inventory conserved.");
            Require(await db.EquitySettlements.CountAsync(e=>e.SessionId==match.SessionId)==3,"Three unique settlements.");
            Require(await db.ComptesTrading.AnyAsync(a=>a.OwnerUserId==ids[0] && a.AccountType=="Personal" && a.CashBalance==777m),"Personal isolation.");
        }
        var cancellation=new ArenaCancellationDispatcher(cs,journal);
        await Expect<InvalidOperationException>(()=>cancellation.PrepareAsync(match.Id,ids[0],sell,Guid.NewGuid()));
        clock.Now=match.TradingEndsAtUtc!.Value;
        await Expect<InvalidOperationException>(()=>Quote(Guid.NewGuid(),EquityReservationSide.Buy,1));
        await repo.UpdateAsync(match.Id,running.Version,m=>m.BeginFinalization(clock.Now));
        var report=await new ArenaClosureCoordinator(cs,journal,clock).CloseAsync(match.Id);
        Require(report.FinancialState.ReadyForScoring && report.Seal.HighWatermark==6 && report.FinancialState.ReleasedUnprepared==1,"Maker holds drained and journal sealed.");
        await using(var db=new QuantDeskDbContext(options))
        {
            var holds=await db.EquityOrderReservations.AsNoTracking().Where(h=>h.AccountId==maker.AccountId).ToListAsync();
            Require(holds.Count==3 && holds.Single(h=>h.OrderId==bid).Status==EquityReservationStatus.Filled && holds.Where(h=>h.OrderId!=bid).All(h=>h.Status==EquityReservationStatus.Released) && holds.Single(h=>h.OrderId==sell).FilledQuantity==2,"Maker remainder released, historical fills retained.");
        }
        Console.WriteLine("PASS: maker admission, identity/scope fencing, cash/share limits, both players buy and one resells, three-account conservation and terminal maker cleanup (journal double)");
    }

    private static async Task RunClosureAsync(string cs, DbContextOptions<QuantDeskDbContext> options,
        ArenaMatchRepository repo, ArenaPvpOrderAdmissionService admission, ArenaMatchSnapshot running,
        ManualClock clock, Journal journal, ArenaOrderDispatcher dispatch, Guid[] ids, Guid buyer, Guid seller)
    {
        var match = running.Match;
        var sell = Guid.NewGuid(); var buy = Guid.NewGuid(); var resting = Guid.NewGuid(); var never = Guid.NewGuid();
        await admission.ReserveAsync(match.Id, ids[1], match.SessionId, sell, "AAPL", EquityReservationSide.Sell, 2, 90m);
        await admission.ReserveAsync(match.Id, ids[0], match.SessionId, buy, "AAPL", EquityReservationSide.Buy, 1, 100m);
        await admission.ReserveAsync(match.Id, ids[0], match.SessionId, resting, "AAPL", EquityReservationSide.Buy, 1, 80m);
        await admission.ReserveAsync(match.Id, ids[0], match.SessionId, never, "AAPL", EquityReservationSide.Buy, 1, 80m);
        await dispatch.PrepareAsync(match.Id, sell);
        journal.Maker = (await dispatch.DispatchAsync(match.Id, sell)).Record.Accepted.Submitted.Order;
        await dispatch.PrepareAsync(match.Id, buy); await dispatch.DispatchAsync(match.Id, buy);
        journal.Maker = null;
        await dispatch.PrepareAsync(match.Id, resting); await dispatch.DispatchAsync(match.Id, resting);
        var close = new ArenaClosureCoordinator(cs, journal, clock);
        await Expect<InvalidOperationException>(() => close.CloseAsync(match.Id));
        clock.Now = match.TradingEndsAtUtc!.Value;
        await repo.UpdateAsync(match.Id, running.Version, m => m.BeginFinalization(clock.Now));
        journal.LoseCancelReply = true;
        await Expect<TimeoutException>(() => close.CloseAsync(match.Id));
        Require(journal.CancelCalls == 1, "First automatic cancel reached journal.");
        journal.LoseSealReply = true;
        await Expect<TimeoutException>(() => close.CloseAsync(match.Id));
        var report = await close.CloseAsync(match.Id);
        Require(report.Seal.HighWatermark == 5 && report.FinancialState.ReadyForScoring && report.FinancialState.ReconciledSequence == 5, "Seal matches financial checkpoint.");
        Require(journal.CancelCalls == 2 && (await close.CloseAsync(match.Id)).Seal == report.Seal, "Recovery neither re-cancels nor changes seal.");
        await using (var db = new QuantDeskDbContext(options))
        {
            var holds = await db.EquityOrderReservations.AsNoTracking().Where(h => h.SessionId == match.SessionId).ToDictionaryAsync(h => h.OrderId);
            Require(holds[buy].Status == EquityReservationStatus.Filled && holds[sell].Status == EquityReservationStatus.Released && holds[sell].FilledQuantity == 1 && holds[resting].Status == EquityReservationStatus.Released && holds[never].Status == EquityReservationStatus.Released, "All remaining holds drained.");
            var accounts = await db.ComptesTrading.AsNoTracking().Where(a => ids.Contains(a.OwnerUserId)).ToListAsync();
            Require(accounts.Single(a => a.Id == buyer).CashBalance == 910m && accounts.Single(a => a.Id == seller).CashBalance == 1090m && accounts.Single(a => a.AccountType == "Personal").CashBalance == 777m, "Closure preserves financial effects.");
        }
        await Expect<InvalidOperationException>(() => journal.CancelOrderAsync(Guid.NewGuid(), journal.Receipts[0].Record.Accepted.Submitted.Order.Book, sell, seller));
        Console.WriteLine("PASS: automatic drain, lost cancel and seal replies, exact checkpoint, idempotent closure and financial isolation (journal double)");
    }

    private static async Task RunCancellationAsync(string cs, DbContextOptions<QuantDeskDbContext> options,
        ArenaMatchRepository repo, ArenaPvpOrderAdmissionService admission,
        ArenaMatchSnapshot running, ManualClock clock, Journal journal, ArenaOrderDispatcher dispatch, Guid[] ids, Guid buyer, Guid seller)
    {
        var match = running.Match;
        var sell = Guid.NewGuid(); var buy = Guid.NewGuid(); var resting = Guid.NewGuid(); var neverSent = Guid.NewGuid();
        await admission.ReserveAsync(match.Id, ids[1], match.SessionId, sell, "AAPL", EquityReservationSide.Sell, 2, 90m);
        await admission.ReserveAsync(match.Id, ids[0], match.SessionId, buy, "AAPL", EquityReservationSide.Buy, 1, 100m);
        await admission.ReserveAsync(match.Id, ids[0], match.SessionId, resting, "AAPL", EquityReservationSide.Buy, 1, 80m);
        await admission.ReserveAsync(match.Id, ids[0], match.SessionId, neverSent, "AAPL", EquityReservationSide.Buy, 1, 80m);
        await dispatch.PrepareAsync(match.Id, sell);
        journal.Maker = (await dispatch.DispatchAsync(match.Id, sell)).Record.Accepted.Submitted.Order;
        await dispatch.PrepareAsync(match.Id, buy); await dispatch.DispatchAsync(match.Id, buy);
        journal.Maker = null;
        await dispatch.PrepareAsync(match.Id, resting); await dispatch.DispatchAsync(match.Id, resting);
        var cancel = new ArenaCancellationDispatcher(cs, journal);
        var consumer = new ArenaDeliveryConsumer(cs, journal);
        var terminal = new ArenaTerminalReconciliation(cs, journal, clock);
        // Buyer is already filled at the engine, but the hold is still active until reconciliation.
        var rejectedCancel = Guid.NewGuid();
        await cancel.PrepareAsync(match.Id, ids[0], buy, rejectedCancel);
        journal.RejectCancel = true;
        Require((await cancel.DispatchAsync(match.Id, rejectedCancel)).Record.Rejected is not null, "Durable rejected cancel.");
        journal.RejectCancel = false;
        var command = Guid.NewGuid();
        await Expect<InvalidOperationException>(() => terminal.ReconcileAsync(match.Id));
        await Expect<InvalidOperationException>(() => cancel.PrepareAsync(match.Id, ids[0], sell, command));
        await Expect<ArgumentException>(() => cancel.PrepareAsync(match.Id, ids[1], sell, sell));
        await Expect<InvalidOperationException>(() => cancel.DispatchAsync(match.Id, command));
        await cancel.PrepareAsync(match.Id, ids[1], sell, command);
        await cancel.PrepareAsync(match.Id, ids[1], sell, command);
        await Expect<InvalidOperationException>(() => cancel.PrepareAsync(match.Id, ids[1], sell, Guid.NewGuid()));
        clock.Now = match.TradingEndsAtUtc!.Value;
        await repo.UpdateAsync(match.Id, running.Version, m => m.BeginFinalization(clock.Now));
        journal.LoseCancelReply = true;
        await Expect<TimeoutException>(() => cancel.DispatchAsync(match.Id, command));
        for (int i = 1; i <= 4; i++) Require((await consumer.ProcessNextAsync(match.Id)).LastCommandSequence == i, "Earlier submissions and rejected cancellation reconcile first.");
        await Expect<InvalidOperationException>(() => consumer.ProcessNextAsync(match.Id));
        await Expect<InvalidOperationException>(() => terminal.ReconcileAsync(match.Id));
        async Task<EquityOrderReservation> Hold(Guid id)
        {
            await using var db = new QuantDeskDbContext(options);
            return await db.EquityOrderReservations.AsNoTracking().SingleAsync(h => h.OrderId == id);
        }
        Require((await Hold(sell)).ReservedShares == 1 && (await Hold(buy)).Status == EquityReservationStatus.Filled, "Unknown cancel retains partial hold; rejected cancellation preserves completed fill.");
        var receipts = await Task.WhenAll(cancel.DispatchAsync(match.Id, command), new ArenaCancellationDispatcher(cs, journal).DispatchAsync(match.Id, command));
        Require(receipts[0].Equals(receipts[1]) && journal.CancelCalls == 2, "Lost reply recovered without another cancel.");
        Require((await Hold(sell)).ReservedShares == 1, "Dispatch receipt alone never releases.");
        await using var sql = new NpgsqlConnection(cs); await sql.OpenAsync();
        async Task Exec(string query) { await using var q = new NpgsqlCommand(query, sql); await q.ExecuteNonQueryAsync(); }
        await Exec("""
            CREATE FUNCTION qd_arena.fail_cancel_checkpoint() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'forced cancel checkpoint failure'; END; $$;
            CREATE TRIGGER fail_cancel_checkpoint BEFORE UPDATE ON qd_arena.settlement_checkpoints FOR EACH ROW EXECUTE FUNCTION qd_arena.fail_cancel_checkpoint();
            """);
        try { await Expect<PostgresException>(() => consumer.ProcessNextAsync(match.Id)); }
        finally { await Exec("DROP TRIGGER fail_cancel_checkpoint ON qd_arena.settlement_checkpoints; DROP FUNCTION qd_arena.fail_cancel_checkpoint();"); }
        var released = await Hold(sell);
        Require(released.Status == EquityReservationStatus.Released && released.FilledQuantity == 1 && released.ReservedShares == 0, "Only remaining shares released.");
        Require((await consumer.ProcessNextAsync(match.Id)).LastCommandSequence == 5 && (await Hold(sell)).Version == released.Version, "Cancel checkpoint replay idempotent.");
        var close = await terminal.ReconcileAsync(match.Id);
        Require(!close.ReadyForScoring && close.OutstandingOrders == 1 && close.ReleasedUnprepared == 1 && (await Hold(neverSent)).Status == EquityReservationStatus.Released, "Never-prepared hold releases only after journal drains; open order blocks scoring.");
        var next = Guid.NewGuid();
        await cancel.PrepareAsync(match.Id, ids[0], resting, next);
        await Expect<InvalidOperationException>(() => terminal.ReconcileAsync(match.Id)); // pending cancellation even with empty journal
        await cancel.DispatchAsync(match.Id, next);
        Require((await Hold(resting)).Status == EquityReservationStatus.Active, "Cash remains held before consumer.");
        Require((await consumer.ProcessNextAsync(match.Id)).LastCommandSequence == 6, "Cash cancellation ordered.");
        close = await terminal.ReconcileAsync(match.Id);
        Require(close.ReadyForScoring && close.OutstandingOrders == 0 && close.ReleasedUnprepared == 0 && (await Hold(resting)).ReservedCash == 0, "All holds drained; repeat close read safe.");
        Require((await terminal.ReconcileAsync(match.Id)).ReadyForScoring, "Idempotent terminal gate.");
        await using (var db = new QuantDeskDbContext(options))
        {
            var accounts = await db.ComptesTrading.AsNoTracking().Where(a => ids.Contains(a.OwnerUserId)).ToListAsync();
            Require(accounts.Single(a => a.Id == buyer).CashBalance == 910m && accounts.Single(a => a.Id == seller).CashBalance == 1090m && accounts.Single(a => a.AccountType == "Personal").CashBalance == 777m, "Cancel never moves cash or personal balance.");
        }
        // A direct unknown cancellation in the isolated journal must fail closed even after a prior readiness report.
        await journal.CancelOrderAsync(Guid.NewGuid(), journal.Receipts[0].Record.Accepted.Submitted.Order.Book, sell, seller);
        await Expect<InvalidOperationException>(() => consumer.ProcessNextAsync(match.Id));
        await Expect<InvalidOperationException>(() => terminal.ReconcileAsync(match.Id));
        Console.WriteLine("PASS: durable cancellation, wrong owner, lost reply, partial fill, cash release, checkpoint replay, terminal hold drain and unknown decision (journal double)");
    }
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    private static async Task Expect<T>(Func<Task> call) where T : Exception
    { try { await call(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
}
