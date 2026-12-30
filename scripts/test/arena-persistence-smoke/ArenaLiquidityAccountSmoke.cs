using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

internal static class ArenaLiquidityAccountSmoke
{
    public static async Task RunAsync(string connectionString)
    {
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(connectionString).Options;
        var a = User(); var b = User(); var suspended = User(); suspended.Suspendre();
        var owners = new List<Guid> { a.Id,b.Id,suspended.Id };
        var matches = new List<Guid>();
        var repo = new ArenaMatchRepository(connectionString);
        var now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        var rules = new ArenaRules("maker-test",10000m,TimeSpan.Zero,TimeSpan.FromSeconds(1),TimeSpan.FromMinutes(1));
        var policy = new ArenaLiquidityFundingPolicy("maker-genesis-v1","AAPL",100000m,500,100m);
        var service = new ArenaLiquidityAccountService(repo,clock,policy);
        bool seeded=false;
        async Task<ArenaMatchSnapshot> Fresh(params ArenaCompetitor[] participants)
        {
            var m = new ArenaMatch(Guid.NewGuid(),Guid.NewGuid(),ArenaMode.PvP,rules,now);
            matches.Add(m.Id); await repo.CreateAsync(m);
            return await repo.UpdateAsync(m.Id,0,x=>{foreach(var p in participants)x.Join(p,now);});
        }
        async Task<(int Owners,int Accounts,int Positions,int Cash)> Counts()
        {
            // Only in the stopped-writers test harness. Used to detect orphan writes.
            await using var db = new QuantDeskDbContext(options);
            return (await db.Utilisateurs.CountAsync(),await db.ComptesTrading.CountAsync(),
                await db.PositionsAction.CountAsync(),await db.CashJournal.CountAsync());
        }
        try
        {
            await using(var db = new QuantDeskDbContext(options))
            {
                db.Utilisateurs.AddRange(a,b,suspended); db.ComptesTrading.Add(CompteTrading.OpenPersonal(a.Id,4321m));
                await db.SaveChangesAsync(); seeded=true;
            }
            var left=ArenaCompetitor.Human(a.Id); var right=ArenaCompetitor.Human(b.Id);
            var m=await Fresh(left,right);
            await Expect<ArenaConcurrencyException>(()=>service.ProvisionAsync(m.Match.Id,0));
            var genesis=await service.ProvisionAsync(m.Match.Id,m.Version);
            Require(genesis==await service.ProvisionAsync(m.Match.Id,m.Version),"Exact retry.");
            await Expect<InvalidOperationException>(()=>new ArenaLiquidityAccountService(repo,clock,policy with { OpeningQuantity=501 }).ProvisionAsync(m.Match.Id,m.Version));
            var saved=(await repo.ReadAsync(m.Match.Id))!;
            Require(saved.Version==m.Version && saved.Match.State==ArenaMatchState.Waiting && saved.Match.Participants.Count==2 &&
                saved.Match.Participants.All(p=>p.Competitor.Id!=genesis.OwnerId && p.TradingAccountId is null && !p.IsReady),"Separate from competitor funding/lifecycle.");
            await using(var db=new QuantDeskDbContext(options))
            {
                var account=await db.ComptesTrading.SingleAsync(x=>x.Id==genesis.AccountId);
                var owner=await db.Utilisateurs.SingleAsync(x=>x.Id==genesis.OwnerId);
                var position=await db.PositionsAction.SingleAsync(x=>x.CompteTradingId==genesis.AccountId);
                var journal=await db.CashJournal.SingleAsync(x=>x.CompteTradingId==genesis.AccountId);
                Require(account.OwnerUserId==owner.Id && owner.Status==UserStatus.Suspended && account.AccountType=="ArenaLiquidity" &&
                    account.CashBalance==100000m && account.Version==0 && journal.Amount==100000m && journal.EventKey==$"initial-funding:{account.Id:D}","System identity and cash genesis.");
                Require(position.InstrumentId=="AAPL" && position.Quantity==500 && position.CostBasis==50000m && position.RealizedPnl==0 && position.Version==0,"Inventory genesis, not a fill.");
                Require(!await db.EquityOrderReservations.AnyAsync(x=>x.AccountId==account.Id) && !await db.EquitySettlements.AnyAsync(x=>x.BuyerAccountId==account.Id || x.SellerAccountId==account.Id),"No trade side effects.");
                Require(await db.ComptesTrading.AnyAsync(x=>x.OwnerUserId==a.Id && x.AccountType=="Personal" && x.CashBalance==4321m),"Personal cash unchanged.");
            }
            var second=await Fresh(left,right);
            var race=await Task.WhenAll(service.ProvisionAsync(second.Match.Id,second.Version),
                new ArenaLiquidityAccountService(new ArenaMatchRepository(connectionString),clock,policy).ProvisionAsync(second.Match.Id,second.Version));
            Require(race[0]==race[1] && race[0].OwnerId!=genesis.OwnerId && race[0].AccountId!=genesis.AccountId,"Concurrent and cross-match isolation.");
            var one=await Fresh(left); await Expect<InvalidOperationException>(()=>service.ProvisionAsync(one.Match.Id,one.Version));
            var blocked=await Fresh(left,ArenaCompetitor.Human(suspended.Id));
            await Expect<InvalidOperationException>(()=>service.ProvisionAsync(blocked.Match.Id,blocked.Version));
            var expired=await Fresh(left,right);
            await Expect<InvalidOperationException>(()=>new ArenaLiquidityAccountService(repo,new FixedClock(now.AddMinutes(5)),policy).ProvisionAsync(expired.Match.Id,expired.Version));
            var cancelled=await Fresh(left,right);
            var cancel=await repo.UpdateAsync(cancelled.Match.Id,cancelled.Version,x=>x.CancelBeforeStart(now));
            await Expect<InvalidOperationException>(()=>service.ProvisionAsync(cancel.Match.Id,cancel.Version));
            // Failure AFTER SaveChanges: force binding insert to violate a check constraint.
            var fail=await Fresh(left,right); var before=await Counts();
            await using(var c=new NpgsqlConnection(connectionString))
            {
                await c.OpenAsync();
                await using var cmd=new NpgsqlCommand($"ALTER TABLE qd_arena.liquidity_accounts ADD CONSTRAINT smoke_maker_late_fail CHECK (match_id <> '{fail.Match.Id:D}'::uuid)",c);
                await cmd.ExecuteNonQueryAsync();
            }
            try { await Expect<PostgresException>(()=>service.ProvisionAsync(fail.Match.Id,fail.Version)); }
            finally
            {
                await using var c=new NpgsqlConnection(connectionString); await c.OpenAsync();
                await using var cmd=new NpgsqlCommand("ALTER TABLE qd_arena.liquidity_accounts DROP CONSTRAINT smoke_maker_late_fail",c); await cmd.ExecuteNonQueryAsync();
            }
            Require(before==await Counts(),"Late failure must roll back owner, account, portfolio, shares and cash journal.");
            await service.ProvisionAsync(fail.Match.Id,fail.Version);
            // Existing player readiness remains unchanged and maker is never an eligible participant.
            var activation=new ArenaPvpActivationService(repo,clock);
            var first=await activation.ConfirmAsync(m.Match.Id,a.Id,m.Version);
            var both=await activation.ConfirmAsync(m.Match.Id,b.Id,first.Snapshot.Version);
            Require(both.Snapshot.Match.State==ArenaMatchState.Warmup && both.Snapshot.Match.Participants.All(p=>p.IsReady && p.TradingAccountId!=genesis.AccountId),"Human activation remains independent.");
            await Expect<InvalidOperationException>(()=>service.ProvisionAsync(m.Match.Id,both.Snapshot.Version));
            try { ArenaPvpOrderPolicy.ResolveAccount(both.Snapshot.Match,genesis.OwnerId,m.Match.SessionId); throw new Exception("Maker must not be eligible for player orders."); } catch(InvalidOperationException) { }
            // A modified inventory cannot be silently repaired by a replay.
            await using(var c=new NpgsqlConnection(connectionString))
            {
                await c.OpenAsync(); await using var cmd=new NpgsqlCommand("UPDATE public.positions_action SET quantity=quantity+1 WHERE compte_trading_id=@id",c);
                cmd.Parameters.AddWithValue("id",race[0].AccountId); await cmd.ExecuteNonQueryAsync();
            }
            await Expect<InvalidOperationException>(()=>service.ProvisionAsync(second.Match.Id,second.Version));
            Console.WriteLine("PASS: dedicated maker identity, cash/inventory genesis, retries, concurrency, cross-match isolation, deadline, late rollback, player isolation and no trading");
        }
        finally
        {
            if(seeded)
            {
                await using var c=new NpgsqlConnection(connectionString); await c.OpenAsync(); await using var tx=await c.BeginTransactionAsync();
                // Only owners of this test's generated match IDs plus its exact fixture users.
                await using(var cmd=new NpgsqlCommand("DELETE FROM qd_arena.liquidity_accounts WHERE match_id=ANY(@matches) RETURNING owner_id",c,tx))
                {
                    cmd.Parameters.AddWithValue("matches",matches.ToArray()); await using var rd=await cmd.ExecuteReaderAsync();
                    while(await rd.ReadAsync()) owners.Add(rd.GetGuid(0));
                }
                await using var cleanup=new NpgsqlCommand("""
                    DELETE FROM public.positions_action WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.cash_journal WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.portefeuilles WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.comptes_trading WHERE owner_user_id=ANY(@owners);
                    DELETE FROM public.utilisateurs WHERE id=ANY(@owners);
                    """,c,tx);
                cleanup.Parameters.AddWithValue("owners",owners.ToArray()); await cleanup.ExecuteNonQueryAsync(); await tx.CommitAsync();
            }
        }
        Console.WriteLine("M13 ARENA LIQUIDITY ACCOUNT SMOKE PASSED - FIXTURE ACCOUNTS REMOVED");
    }
    private sealed class FixedClock(DateTimeOffset now):TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private static Utilisateur User()=>new(){KeycloakSubject=$"arena-maker-smoke-{Guid.NewGuid():N}",Username=$"arena-{Guid.NewGuid():N}"};
    private static void Require(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private static async Task Expect<T>(Func<Task> action) where T:Exception
    {try{await action();}catch(T){return;}throw new InvalidOperationException("Expected "+typeof(T).Name);}
}
