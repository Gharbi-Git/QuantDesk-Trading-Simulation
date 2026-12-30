using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Portfolio.Domain.Rules;

namespace QuantDesk.Modules.Simulation;

public sealed record SimulationCase(string Id, string Name, string Objective, int Steps, long MaxMoveTicks, int TargetShares);
public sealed record SimulationCommand(Guid RequestId, long ExpectedVersion, string Action, string? Side = null,
    long? Quantity = null, decimal? Price = null, string? Policy = null, Guid? OrderId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? ClockSeconds = null);
public sealed record SimOrder(Guid Id, Guid Owner, string Side, decimal Price, long Quantity, long Filled, string Policy, bool Cancelled, int Step)
{
    public long Open => Cancelled ? 0 : Quantity - Filled;
    public string Status => Cancelled ? "Cancelled" : Filled == Quantity ? "Filled" : Filled > 0 ? "Partially filled" : "Working";
}
public sealed record SimFill(Guid BuyOrder, Guid SellOrder, long Quantity, decimal Price, int Step);
public sealed record SimNativeFill(Guid MakerOrder, long Quantity, decimal Price);
public sealed record SimObservation(int Step, decimal Price);
public sealed record SimCandle(int Step, decimal Open, decimal High, decimal Low, decimal Close, long Volume);
public sealed record SimAccount(decimal Cash, decimal ReservedCash, decimal AvailableCash, long Shares, long ReservedShares,
    long AvailableShares, decimal CostBasis, decimal AverageCost, decimal RealizedPnl, decimal UnrealizedPnl, decimal Equity,
    decimal TotalPnl, long PeakShares, long BoughtShares, decimal? AverageBuyPrice, long SoldShares);
public sealed record SimDepth(decimal Price, long Quantity);
public sealed record SimTape(long Sequence, int Step, decimal Price, long Quantity);
public sealed record SimOwnFill(long Sequence, int Step, string Side, decimal Price, long Quantity, Guid OrderId);
public sealed record SimulationView(Guid Id, string CaseId, string Name, string Objective, string Mode, int Seed, string State,
    long Version, int Step, int TotalSteps, int SimulatedMinutes, bool IsHost, int Participants, decimal Reference,
    decimal StartingCash, SimAccount Account, SimDepth[] Bids, SimDepth[] Asks, SimOrder[] Orders, SimTape[] Tape, SimOwnFill[] Executions,
    SimObservation[] History, int TargetShares, string Instrument, string Currency, int SecondsPerStep, DateTimeOffset? NextStepUtc, string ModelVersion, SimCandle[] Candles);
public interface ISimulationMatcher
{
    Task<IReadOnlyList<SimNativeFill>> MatchAsync(IReadOnlyList<SimOrder> resting, SimOrder incoming, CancellationToken ct);
}

// Bounded, isolated equity case engine. The native adapter is a pure computation, not a second ledger.
// Database transaction is the sole commit boundary. No personal/competition account can be referenced.
public sealed class SimulationSession
{
    public const decimal OpeningCash = 10_000m;
    public const decimal MakerCash = 100_000m;
    public const long MakerShares = 500;
    public const string Instrument = "SIM-EQ";
    public const int MaxOrders = 900;
    public static readonly Guid Maker = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
    public static IReadOnlyList<SimulationCase> Cases { get; } = Array.AsReadOnly(new SimulationCase[] {
        new("directional", "Directional trading", "Manage a long-only equity portfolio. Compare final equity with initial cash.", 30, 60, 0),
        new("inventory", "Inventory management", "Manage exposure during a more volatile market. Review peak inventory and final P&L.", 30, 150, 25),
        new("execution", "Execution challenge", "Acquire 30 shares; compare completion and average buy price with the opening reference (100 USD).", 30, 90, 30)
    });
    public Guid Id { get; set; }
    public Guid Host { get; set; }
    public string CaseId { get; set; } = "";
    public string Mode { get; set; } = "";
    public int Seed { get; set; }
    public string ModelVersion { get; set; } = "bounded-walk-v1";
    public string State { get; set; } = "Waiting";
    public long Version { get; set; }
    public int Step { get; set; }
    // Missing JSON fields from the original foundation retain the original financial semantics.
    public decimal InitialCash { get; set; } = OpeningCash;
    public int? ConfiguredSteps { get; set; }
    public int SecondsPerStep { get; set; }
    // Creation settings are immutable for idempotent creation retries. Runtime clock changes are separate.
    public int? ClockSecondsOverride { get; set; }
    public int EffectiveClockSeconds => ClockSecondsOverride ?? SecondsPerStep;
    // Legacy snapshots conservatively treat the loaded revision as the last interactive revision.
    public long? LastInteractiveVersion { get; set; }
    public long InteractiveFence => LastInteractiveVersion ?? Version;
    public bool CanUseClockUpdatedVersion(SimulationCommand command) =>
        command.ExpectedVersion >= InteractiveFence && command.ExpectedVersion < Version &&
        command.Action is ("order" or "cancel" or "cancel-all" or "pause" or "finish" or "clock");
    public DateTimeOffset? NextStepUtc { get; set; }
    public int TotalSteps => ConfiguredSteps ?? Definition.Steps;
    public List<Guid> Members { get; set; } = [];
    public List<SimOrder> Orders { get; set; } = [];
    public List<SimFill> Fills { get; set; } = [];
    public SimulationCase Definition => Cases.Single(c => c.Id == CaseId);
    private ArenaMarketPolicy Market => new(100, 10000, 5000, 15000, Definition.MaxMoveTicks, (ulong)Seed, 60,
        5, 2, 2, 20, MakerShares, 1000, 25, 2);
    public decimal Reference => ReferenceAt(Step);
    public decimal ReferenceAt(int step)
    {
        if (ModelVersion == "bounded-walk-v1") return Market.ReferenceAt(step) / 10000m;
        // Explicit versioned PRNG; one increment represents one trading minute.
        // Use log-price OU for positive mean-reverting prices, and GBM otherwise.
        const double dt = 1d / (252d * 390d);
        const double theta = 8d;
        double sigma = CaseId == "inventory" ? .60 : .30;
        double log = Math.Log(100d), center = log;
        ulong state = (ulong)Seed;
        double Uniform()
        {
            unchecked
            {
                ulong z = (state += 0x9e3779b97f4a7c15UL);
                z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
                z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
                z ^= z >> 31;
                return ((z >> 11) + .5) / 9007199254740992d;
            }
        }
        for (int i=0;i<step;i++)
        {
            double z = Math.Sqrt(-2*Math.Log(Uniform())) * Math.Cos(2*Math.PI*Uniform());
            if (ModelVersion == "gbm-v1") log += (.05-sigma*sigma/2)*dt + sigma*Math.Sqrt(dt)*z;
            else if (ModelVersion == "log-ou-v1")
            {
                double decay = Math.Exp(-theta*dt);
                log = center + (log-center)*decay + sigma*Math.Sqrt((1-decay*decay)/(2*theta))*z;
            }
            else throw new InvalidOperationException("Unknown price model.");
        }
        // Price domain of the existing cent-based exchange; bound is a safety fence, not model calibration.
        return decimal.Round((decimal)Math.Clamp(Math.Exp(log),.10,9999.90),2,MidpointRounding.AwayFromZero);
    }
    private void Schedule(DateTimeOffset now) => NextStepUtc = State == "Running" && EffectiveClockSeconds > 0
        ? now.ToUniversalTime().AddSeconds(EffectiveClockSeconds) : null;
    public static bool ValidConfiguration(decimal cash,int steps,int seconds,string model) =>
        cash >= 100m && cash <= 1_000_000m && decimal.Round(cash,2)==cash && steps is >= 5 and <= 60 &&
        seconds is (0 or 5 or 10 or 15 or 30 or 60) && model is ("bounded-walk-v1" or "gbm-v1" or "log-ou-v1");
    public static SimulationSession Create(Guid id, Guid owner, string caseId, string mode, int seed, decimal? initialCash = null, int? totalSteps = null, int secondsPerStep = 0, string model = "bounded-walk-v1")
    {
        if (id == Guid.Empty || owner == Guid.Empty || owner == Maker || seed < 0 || !Cases.Any(c => c.Id == caseId) || mode is not ("Solo" or "Shared"))
            throw new ArgumentException("Invalid simulation configuration.");
        var cash = initialCash ?? OpeningCash;
        var steps = totalSteps ?? Cases.Single(c=>c.Id==caseId).Steps;
        if (!ValidConfiguration(cash,steps,secondsPerStep,model)) throw new ArgumentException("Invalid capital, duration, clock or model configuration.");
        return new() { Id = id, Host = owner, CaseId = caseId, Mode = mode, Seed = seed, Members = [owner],
            InitialCash = cash, ConfiguredSteps = totalSteps, SecondsPerStep = secondsPerStep, ModelVersion = model };
    }
    public void Join(Guid owner)
    {
        if (Members.Contains(owner)) return;
        if (owner == Guid.Empty || owner == Maker || Mode != "Shared" || State != "Waiting" || Members.Count >= 2)
            throw new InvalidOperationException("This session cannot accept another participant.");
        Members.Add(owner); Version++; LastInteractiveVersion = Version;
    }
    public async Task ApplyAsync(Guid actor, SimulationCommand cmd, ISimulationMatcher matcher, CancellationToken ct, DateTimeOffset? now = null, bool clockTick = false)
    {
        if (!Members.Contains(actor)) throw new KeyNotFoundException();
        if (cmd.RequestId == Guid.Empty || cmd.ExpectedVersion != Version) throw new InvalidOperationException("Session changed. Refresh before submitting another command.");
        if (State == "Completed") throw new InvalidOperationException("Session is completed.");
        var instant = now ?? DateTimeOffset.UtcNow;
        var previousFence = InteractiveFence;
        if (clockTick && (cmd.Action != "advance" || State != "Running" || EffectiveClockSeconds == 0 || NextStepUtc is not { } due || due > instant))
            throw new InvalidOperationException("Automatic clock is not due.");
        switch (cmd.Action)
        {
            case "start":
                HostOnly(actor); Require("Waiting");
                if (Mode == "Shared" && Members.Count != 2) throw new InvalidOperationException("Wait for the second participant.");
                State = "Running"; Schedule(instant); await RefreshMaker(matcher, ct); Schedule(now ?? DateTimeOffset.UtcNow); break;
            case "pause": HostOnly(actor); Require("Running"); State = "Paused"; Schedule(instant); break;
            case "resume": HostOnly(actor); Require("Paused"); State = "Running"; Schedule(instant); break;
            case "clock":
                HostOnly(actor);
                if (State is not ("Running" or "Paused")) throw new InvalidOperationException("Start the session before changing the clock.");
                if (cmd.ClockSeconds is not int seconds || seconds is not (0 or 5 or 10 or 15 or 30 or 60))
                    throw new ArgumentException("Select a supported clock interval.");
                ClockSecondsOverride = seconds; Schedule(instant); break;
            case "advance":
                HostOnly(actor);
                if (State is not ("Running" or "Paused")) throw new InvalidOperationException("Start the session before advancing.");
                if (State == "Running" && EffectiveClockSeconds > 0 && !clockTick) throw new InvalidOperationException("Automatic clock is active. Pause or switch to manual.");
                Step++;
                if (Step == TotalSteps) Complete();
                else { await RefreshMaker(matcher, ct); Schedule(now ?? DateTimeOffset.UtcNow); }
                break;
            case "finish": HostOnly(actor); Complete(); break;
            case "order":
                Require("Running");
                if (cmd.Side is not ("Buy" or "Sell") || cmd.Quantity is not long qty || qty is < 1 or > 1000 ||
                    cmd.Price is not decimal price || price is < 0.01m or > 10000m || decimal.Round(price, 2) != price ||
                    cmd.Policy is not ("Limit" or "ProtectedMarket")) throw new ArgumentException("Use a positive quantity and cent-precision limit or protection price.");
                await Submit(new(Guid.NewGuid(), actor, cmd.Side, price, qty, 0, cmd.Policy, false, Step), matcher, ct); break;
            case "cancel":
                if (State is not ("Running" or "Paused")) throw new InvalidOperationException("No working session.");
                var i = Orders.FindIndex(o => o.Id == cmd.OrderId && o.Owner == actor && o.Open > 0);
                if (i < 0) throw new InvalidOperationException("Working order not found.");
                Orders[i] = Orders[i] with { Cancelled = true }; break;
            case "cancel-all":
                if (State is not ("Running" or "Paused")) throw new InvalidOperationException("No working session.");
                CancelAll(actor); break;
            default: throw new ArgumentException("Unknown simulation command.");
        }
        Version++; LastInteractiveVersion = clockTick ? previousFence : Version; Validate();
    }
    private void Require(string state) { if (State != state) throw new InvalidOperationException($"Session must be {state}."); }
    private void HostOnly(Guid actor) { if (actor != Host) throw new InvalidOperationException("Only the session host controls the clock."); }
    private void CancelAll(Guid actor) { for (int i=0;i<Orders.Count;i++) if (Orders[i].Owner==actor && Orders[i].Open>0) Orders[i]=Orders[i] with { Cancelled=true }; }
    private void Complete() { foreach(var actor in Members.Append(Maker)) CancelAll(actor); State="Completed"; NextStepUtc=null; }
    private async Task RefreshMaker(ISimulationMatcher matcher, CancellationToken ct)
    {
        CancelAll(Maker);
        var a=Account(Maker);
        var policy = ModelVersion == "bounded-walk-v1" ? Market : Market with {
            InitialTicks = checked((long)(Reference*100m)), MinTicks = 1, MaxTicks = 999990 };
        var quotes=policy.Plan(ModelVersion=="bounded-walk-v1"?Step:0, checked((long)(a.AvailableCash*10000m)), a.Shares, a.AvailableShares);
        foreach(var q in quotes)
            await Submit(new(Guid.NewGuid(),Maker,q.Side==EquityReservationSide.Buy?"Buy":"Sell",q.LimitPrice,q.Quantity,0,"Limit",false,Step),matcher,ct);
    }
    private async Task Submit(SimOrder incoming, ISimulationMatcher matcher, CancellationToken ct)
    {
        // Reserve room for maker refreshes through the last step, even after a busy session.
        if (Orders.Count >= MaxOrders || (incoming.Owner != Maker && Orders.Count >= MaxOrders-4*(TotalSteps-Step+1)))
            throw new InvalidOperationException("Session order capacity reached. Advance or finish the session.");
        var a=Account(incoming.Owner);
        if (incoming.Side=="Buy" ? !EquityReservationRules.CanReserveBuy(a.Cash,a.ReservedCash,incoming.Quantity,incoming.Price)
            : !EquityReservationRules.CanReserveSell(a.Shares,a.ReservedShares,incoming.Quantity))
            throw new InvalidOperationException("Insufficient available cash or shares; short selling is disabled.");
        var resting=Orders.Where(o=>o.Open>0).ToArray();
        var fills=await matcher.MatchAsync(resting,incoming,ct);
        // Validate the entire returned plan before updating the transaction-local aggregate.
        long filled=0; var seen=new HashSet<Guid>();
        foreach(var fill in fills)
        {
            var maker=resting.SingleOrDefault(o=>o.Id==fill.MakerOrder) ?? throw new IOException("Native response references unknown order.");
            if(!seen.Add(maker.Id) || maker.Owner==incoming.Owner || maker.Side==incoming.Side || fill.Quantity<=0 || fill.Quantity>maker.Open ||
                fill.Price!=maker.Price || (incoming.Side=="Buy"?fill.Price>incoming.Price:fill.Price<incoming.Price) || fill.Quantity>incoming.Quantity-filled)
                throw new IOException("Native execution plan is invalid.");
            filled+=fill.Quantity;
        }
        // Confirm native price-time output using resting sequence and compatible liquidity. This is a
        // verification fence, not an alternative execution engine. Empty or skipped fills fail closed.
        var compatible=resting.Where(o=>o.Side!=incoming.Side && (incoming.Side=="Buy"?o.Price<=incoming.Price:o.Price>=incoming.Price));
        var ranked=(incoming.Side=="Buy"?compatible.OrderBy(o=>o.Price):compatible.OrderByDescending(o=>o.Price)).ToArray();
        long remaining=incoming.Quantity; int next=0;
        foreach(var maker in ranked)
        {
            if(remaining==0) break;
            if(maker.Owner==incoming.Owner) throw new IOException("Native self-trade fence was violated.");
            long quantity=Math.Min(remaining,maker.Open);
            if(next>=fills.Count || fills[next].MakerOrder!=maker.Id || fills[next].Quantity!=quantity)
                throw new IOException("Native price-time plan is incomplete.");
            next++; remaining-=quantity;
        }
        if(next!=fills.Count) throw new IOException("Unexpected native executions.");
        foreach(var fill in fills)
        {
            int i=Orders.FindIndex(o=>o.Id==fill.MakerOrder); var maker=Orders[i];
            Orders[i]=maker with { Filled=maker.Filled+fill.Quantity };
            Fills.Add(new(incoming.Side=="Buy"?incoming.Id:maker.Id,incoming.Side=="Sell"?incoming.Id:maker.Id,fill.Quantity,fill.Price,Step));
        }
        Orders.Add(incoming with { Filled=filled, Cancelled=incoming.Policy=="ProtectedMarket" && filled<incoming.Quantity });
        Validate();
    }
    public SimAccount Account(Guid owner)
    {
        if(owner!=Maker && !Members.Contains(owner)) throw new KeyNotFoundException();
        var maker=owner==Maker; var cash=maker?MakerCash:InitialCash;
        PositionAction? position=maker?PositionAction.OpenArenaInventory(owner,Instrument,MakerShares,100m):null;
        var map=Orders.ToDictionary(o=>o.Id); long peak=position?.Quantity??0, bought=0,sold=0; decimal buyCost=0;
        foreach(var f in Fills)
        {
            var buy=map[f.BuyOrder]; var sell=map[f.SellOrder];
            if(buy.Owner==owner) { cash-=f.Quantity*f.Price; bought+=f.Quantity; buyCost+=f.Quantity*f.Price;
                if(position is null) position=PositionAction.OpenWithBuy(owner,Instrument,f.Quantity,f.Price); else position.Buy(f.Quantity,f.Price); }
            if(sell.Owner==owner) { cash+=f.Quantity*f.Price; sold+=f.Quantity; (position??throw new InvalidOperationException("Missing position.")).Sell(f.Quantity,f.Price); }
            peak=Math.Max(peak,position?.Quantity??0);
        }
        var shares=position?.Quantity??0; var basis=position?.CostBasis??0m; var realized=position?.RealizedPnl??0m;
        var reserved=Orders.Where(o=>o.Owner==owner&&o.Open>0&&o.Side=="Buy").Sum(o=>EquityReservationRules.RequiredBuyCash(o.Open,o.Price));
        var reservedShares=Orders.Where(o=>o.Owner==owner&&o.Side=="Sell").Sum(o=>o.Open);
        var equity=cash+shares*Reference; var unrealized=shares*Reference-basis;
        var total=equity-(maker?MakerCash+MakerShares*100m:InitialCash);
        if(total!=realized+unrealized) throw new InvalidOperationException("P&L reconciliation failed.");
        return new(cash,reserved,EquityReservationRules.AvailableCash(cash,reserved),shares,reservedShares,
            EquityReservationRules.AvailableShares(shares,reservedShares),basis,position?.AverageAcquisitionCost??0m,realized,unrealized,equity,total,peak,bought,bought>0?buyCost/bought:null,sold);
    }
    public void Validate()
    {
        if(Id==Guid.Empty||Host==Guid.Empty||Members.Count is <1 or >2||Members[0]!=Host||Members.Contains(Maker)||Members.Distinct().Count()!=Members.Count||
            State is not ("Waiting" or "Running" or "Paused" or "Completed")||Step<0||Step>TotalSteps||Orders.Count>MaxOrders||Version<0||
            !ValidConfiguration(InitialCash,TotalSteps,SecondsPerStep,ModelVersion) || !ValidConfiguration(InitialCash,TotalSteps,EffectiveClockSeconds,ModelVersion) || (LastInteractiveVersion is long fence && (fence<0 || fence>Version)) || (NextStepUtc.HasValue != (State=="Running" && EffectiveClockSeconds>0)) || (NextStepUtc.HasValue && NextStepUtc.Value.Offset!=TimeSpan.Zero) || Mode is not ("Solo" or "Shared") || (Mode=="Solo"&&Members.Count!=1) || Seed<0 || (Step==TotalSteps&&State!="Completed"))
            throw new InvalidOperationException("Invalid simulation state.");
        var map=Orders.ToDictionary(o=>o.Id); var filled=new Dictionary<Guid,long>();
        foreach(var f in Fills)
        {
            var b=map[f.BuyOrder]; var s=map[f.SellOrder];
            if(b.Side!="Buy"||s.Side!="Sell"||b.Owner==s.Owner||f.Quantity<=0||f.Price<=0||f.Price>b.Price||f.Price<s.Price||f.Step<Math.Max(b.Step,s.Step)||f.Step>Step)
                throw new InvalidOperationException("Invalid persisted fill.");
            filled[b.Id]=filled.GetValueOrDefault(b.Id)+f.Quantity; filled[s.Id]=filled.GetValueOrDefault(s.Id)+f.Quantity;
        }
        foreach(var o in Orders)
            if(o.Id==Guid.Empty||(!Members.Contains(o.Owner)&&o.Owner!=Maker)||o.Side is not ("Buy" or "Sell")||o.Price<=0||o.Price>10000||decimal.Round(o.Price,2)!=o.Price||
                o.Quantity is <1 or >1000||o.Filled<0||o.Filled>o.Quantity||filled.GetValueOrDefault(o.Id)!=o.Filled||o.Step<0||o.Step>Step||
                o.Policy is not ("Limit" or "ProtectedMarket")||(o.Policy=="ProtectedMarket"&&o.Open>0)||(State=="Completed"&&o.Open>0))
                throw new InvalidOperationException("Invalid persisted order.");
        var bids=Orders.Where(o=>o.Open>0&&o.Side=="Buy").Select(o=>o.Price).DefaultIfEmpty(0).Max();
        var asks=Orders.Where(o=>o.Open>0&&o.Side=="Sell").Select(o=>o.Price).DefaultIfEmpty(decimal.MaxValue).Min();
        if(bids>=asks) throw new InvalidOperationException("Crossed persisted book.");
        var accounts=Members.Append(Maker).Select(Account).ToArray();
        if(accounts.Sum(a=>a.Cash)!=MakerCash+Members.Count*InitialCash||accounts.Sum(a=>a.Shares)!=MakerShares)
            throw new InvalidOperationException("Session conservation failed.");
    }
    public SimulationView View(Guid owner)
    {
        var bids=Orders.Where(o=>o.Open>0&&o.Side=="Buy").GroupBy(o=>o.Price).OrderByDescending(g=>g.Key).Select(g=>new SimDepth(g.Key,g.Sum(o=>o.Open))).ToArray();
        var asks=Orders.Where(o=>o.Open>0&&o.Side=="Sell").GroupBy(o=>o.Price).OrderBy(g=>g.Key).Select(g=>new SimDepth(g.Key,g.Sum(o=>o.Open))).ToArray();
        var own=Orders.Where(o=>o.Owner==owner).ToDictionary(o=>o.Id);
        var executions=Fills.Select((f,i)=>(Fill:f,Sequence:i+1)).Where(x=>own.ContainsKey(x.Fill.BuyOrder)||own.ContainsKey(x.Fill.SellOrder))
            .Select(x=>new SimOwnFill(x.Sequence,x.Fill.Step,own.ContainsKey(x.Fill.BuyOrder)?"Buy":"Sell",x.Fill.Price,x.Fill.Quantity,own.ContainsKey(x.Fill.BuyOrder)?x.Fill.BuyOrder:x.Fill.SellOrder)).Reverse().ToArray();
        // All public prints are safe to expose to members; no owner IDs or private orders.
        // Each validated match exhausts at least one order, so the tape is bounded by MaxOrders.
        return new(Id,CaseId,Definition.Name,Definition.Objective,Mode,Seed,State,Version,Step,TotalSteps,Step,owner==Host,Members.Count,Reference,
            InitialCash,Account(owner),bids,asks,Orders.Where(o=>o.Owner==owner).Reverse().ToArray(),Fills.Select((f,i)=>new SimTape(i+1,f.Step,f.Price,f.Quantity)).Reverse().ToArray(),executions,
            Enumerable.Range(0,Step+1).Select(i=>new SimObservation(i,ReferenceAt(i))).ToArray(),Definition.TargetShares,Instrument,"USD",EffectiveClockSeconds,NextStepUtc,ModelVersion,
            Fills.GroupBy(f=>f.Step).OrderBy(g=>g.Key).Select(g=>new SimCandle(g.Key,g.First().Price,g.Max(f=>f.Price),g.Min(f=>f.Price),g.Last().Price,g.Sum(f=>f.Quantity))).ToArray());
    }
}
