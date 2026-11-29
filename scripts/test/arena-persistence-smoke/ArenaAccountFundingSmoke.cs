using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Administration.Domain.Entities;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;

internal static class ArenaAccountFundingSmoke
{
    public static async Task RunAsync(string connectionString)
    {
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(connectionString).Options;
        var a = User(); var b = User(); var suspended = User(); suspended.Suspendre();
        var owners = new[] { a.Id, b.Id, suspended.Id };
        var repo = new ArenaMatchRepository(connectionString);
        var funding = new ArenaAccountProvisioningService(repo, TimeProvider.System);
        var rules = new ArenaRules("funding-review-v1", 10000.25m, TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(10));
        bool seeded = false;
        try
        {
            await using (var db = new QuantDeskDbContext(options))
            {
                db.Utilisateurs.AddRange(a,b,suspended);
                db.ComptesTrading.Add(CompteTrading.OpenPersonal(a.Id, 4321m));
                await db.SaveChangesAsync(); seeded = true;
            }
            async Task<ArenaMatchSnapshot> Fresh(ArenaMode mode, params ArenaCompetitor[] competitors)
            {
                var match = new ArenaMatch(Guid.NewGuid(),Guid.NewGuid(),mode,rules,DateTimeOffset.UtcNow);
                await repo.CreateAsync(match);
                return await repo.UpdateAsync(match.Id,0,m => { foreach(var c in competitors) m.Join(c,m.CreatedAtUtc); });
            }
            var match = await Fresh(ArenaMode.PvP,ArenaCompetitor.Human(a.Id),ArenaCompetitor.Human(b.Id));
            var id = match.Match.Id;
            await Expect<InvalidOperationException>(() => funding.FundHumanAsync(id,Guid.NewGuid(),match.Version));
            await Expect<ArenaConcurrencyException>(() => funding.FundHumanAsync(id,a.Id,0));
            var left = await funding.FundHumanAsync(id,a.Id,match.Version);
            var replay = await funding.FundHumanAsync(id,a.Id,match.Version);
            Require(left == replay,"Exact funding retry changed result.");
            var right = await funding.FundHumanAsync(id,b.Id,left.MatchVersion);
            Require(left.AccountId != right.AccountId && left.StartingCash == right.StartingCash && left.SessionId == right.SessionId,"Equal isolated funds.");
            var saved = (await repo.ReadAsync(id))!;
            Require(saved.Version == right.MatchVersion && saved.Match.State == ArenaMatchState.Waiting &&
                saved.Match.Participants.All(p => p.TradingAccountId.HasValue && !p.IsReady),"Funding must not start match or mark ready.");
            await using (var db = new QuantDeskDbContext(options))
            {
                var accounts = await db.ComptesTrading.AsNoTracking().Where(x => owners.Contains(x.OwnerUserId)).ToListAsync();
                Require(accounts.Count == 3 && accounts.Single(x=>x.AccountType=="Personal").CashBalance == 4321m,"Personal balance untouched.");
                foreach(var result in new[] {left,right})
                {
                    var account = accounts.Single(x=>x.Id==result.AccountId);
                    Require(account.AccountType=="Arena" && account.OwnerUserId==result.CompetitorId && account.Currency=="USD" && account.CashBalance==rules.StartingCash && account.Version==0,"M07 account.");
                    var journal = await db.CashJournal.Where(j=>j.CompteTradingId==account.Id).ToListAsync();
                    Require(journal.Count==1 && journal[0].Amount==rules.StartingCash && journal[0].EventKey==$"initial-funding:{account.Id:D}","Exactly one funding ledger entry.");
                    Require(await db.Portefeuilles.AnyAsync(p=>p.CompteTradingId==account.Id) && !await db.PositionsAction.AnyAsync(p=>p.CompteTradingId==account.Id),"Empty funded portfolio.");
                }
            }
            var other = await Fresh(ArenaMode.PvP,ArenaCompetitor.Human(a.Id));
            var parallel = await Task.WhenAll(funding.FundHumanAsync(other.Match.Id,a.Id,other.Version),
                new ArenaAccountProvisioningService(new ArenaMatchRepository(connectionString),TimeProvider.System).FundHumanAsync(other.Match.Id,a.Id,other.Version));
            Require(parallel[0]==parallel[1] && parallel[0].AccountId!=left.AccountId,"Concurrent funding and cross-match isolation.");
            var blocked = await Fresh(ArenaMode.PvP,ArenaCompetitor.Human(suspended.Id));
            await Expect<InvalidOperationException>(()=>funding.FundHumanAsync(blocked.Match.Id,suspended.Id,blocked.Version));
            var bot = ArenaCompetitor.Bot(Guid.NewGuid(),Guid.NewGuid());
            var botMatch = await Fresh(ArenaMode.PvBot,bot);
            await Expect<InvalidOperationException>(()=>funding.FundHumanAsync(botMatch.Match.Id,bot.Id,botMatch.Version));
            // Inject a late failure on this one test match, after M07 SaveChanges.
            // Only the ephemeral qd_arena schema is touched by the fault injector.
            var fail = await Fresh(ArenaMode.PvP,ArenaCompetitor.Human(b.Id));
            await using (var c = new NpgsqlConnection(connectionString))
            {
                await c.OpenAsync();
                await using var cmd = new NpgsqlCommand($"""
                    CREATE FUNCTION qd_arena.reject_test_funding() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN IF NEW.match_id = '{fail.Match.Id:D}'::uuid AND NEW.account_id IS NOT NULL THEN
                        RAISE EXCEPTION 'injected funding failure' USING ERRCODE='23514';
                    END IF; RETURN NEW; END; $$;
                    CREATE TRIGGER reject_test_funding BEFORE UPDATE OR INSERT ON qd_arena.arena_participants
                    FOR EACH ROW EXECUTE FUNCTION qd_arena.reject_test_funding();
                    """, c);
                await cmd.ExecuteNonQueryAsync();
            }
            try { await funding.FundHumanAsync(fail.Match.Id,b.Id,fail.Version); throw new Exception("Expected injected failure."); }
            catch(PostgresException e) when(e.SqlState=="23514" && e.MessageText=="injected funding failure") { }
            var unchanged = (await repo.ReadAsync(fail.Match.Id))!;
            Require(unchanged.Version==fail.Version && unchanged.Match.Participants.Single().TradingAccountId is null,"Failed attachment must roll back.");
            await using (var db = new QuantDeskDbContext(options))
            {
                Require(await db.ComptesTrading.CountAsync(x=>owners.Contains(x.OwnerUserId))==4,"No duplicate/orphan accounts.");
                var ids = db.ComptesTrading.Where(x=>owners.Contains(x.OwnerUserId)).Select(x=>x.Id);
                Require(await db.CashJournal.CountAsync(j=>ids.Contains(j.CompteTradingId))==4,"No duplicate/orphan funding journal.");
            }
            Console.WriteLine("PASS: equal M07 virtual funding, personal balance untouched, retry, concurrent funding, cross-match isolation, inactive and bot fencing, late transaction rollback");
        }
        finally
        {
            if(seeded)
            {
                // Exact fixture owners only; no blanket database/table cleanup.
                await using var c = new NpgsqlConnection(connectionString); await c.OpenAsync();
                await using var tx = await c.BeginTransactionAsync();
                await using var cmd = new NpgsqlCommand("""
                    DELETE FROM public.cash_journal WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.portefeuilles WHERE compte_trading_id IN (SELECT "Id" FROM public.comptes_trading WHERE owner_user_id=ANY(@owners));
                    DELETE FROM public.comptes_trading WHERE owner_user_id=ANY(@owners);
                    DELETE FROM public.utilisateurs WHERE id=ANY(@owners);
                    """,c,tx);
                cmd.Parameters.AddWithValue("owners",owners); await cmd.ExecuteNonQueryAsync(); await tx.CommitAsync();
            }
        }
        Console.WriteLine("M13 ARENA ACCOUNT FUNDING SMOKE PASSED - FIXTURE ACCOUNTS REMOVED");
    }
    private static Utilisateur User() => new() { KeycloakSubject=$"arena-funding-test-{Guid.NewGuid():N}",Username=$"arena-{Guid.NewGuid():N}" };
    private static void Require(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
    private static async Task Expect<T>(Func<Task> call) where T:Exception
    { try { await call(); } catch(T) { return; } throw new InvalidOperationException("Expected "+typeof(T).Name); }
}
