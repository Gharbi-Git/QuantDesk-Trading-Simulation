using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Options.Domain;
using QuantDesk.Modules.Options.Infrastructure;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Portfolio.Infrastructure.Services;

namespace QuantDesk.IntegrationTests;
public sealed class OptionAccountingPersistenceTests
{
    // The only fixture authority. No equivalent service exists in the API.
    private sealed class FixtureAuthority(Guid owner, Guid account, Guid scope) : IOptionInstructionAuthority
    {
        public Task VerifyAsync(QuantDeskDbContext db, Guid ownerId, Guid accountId, OptionInstruction instruction, CancellationToken ct)
        {
            if (db.Database.GetDbConnection().Database != "quantdesk_test" || ownerId != owner || accountId != account || instruction.ScopeId != scope)
                throw new InvalidOperationException("Fixture authority is restricted to its own test account.");
            return Task.CompletedTask;
        }
    }
    [Fact] public async Task Durable_accounting_replay_reservations_marks_expiry_and_personal_isolation()
    {
        var raw=Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING") ?? throw new InvalidOperationException("QD_TEST_CONNECTION_STRING is required.");
        var cs=new NpgsqlConnectionStringBuilder(raw);
        if(cs.Database!="quantdesk_test" || cs.Host is not ("127.0.0.1" or "localhost" or "::1")) throw new InvalidOperationException("Local test database only.");
        var options=new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var owner=Guid.NewGuid(); var personal=CompteTrading.OpenPersonal(owner,10000m); var arena=CompteTrading.OpenPersonal(owner,10000m);
        var scope=Guid.NewGuid(); var instrument="fixture-"+scope.ToString("N"); var clock=new DateTime(2030,1,1,0,0,0,DateTimeKind.Utc);
        var terms=new OptionTerms(scope,instrument,"fixture-underlying",OptionKind.Call,100,100,clock.AddDays(30));
        var store=new OptionLedgerStore(new FixtureAuthority(owner,arena.Id,scope));
        OptionInstruction E(OptionEventKind kind,Guid? order=null,long qty=0,decimal price=0,DateTime? time=null)=>new(Guid.NewGuid(),scope,instrument,kind,time??clock,order,qty,price);
        async Task<bool> Apply(OptionInstruction e, bool commit=true)
        {
            await using var db=new QuantDeskDbContext(options); await using var tx=await db.Database.BeginTransactionAsync();
            var replay=await store.ApplyInTransactionAsync(db,owner,arena.Id,e);
            if(commit) await tx.CommitAsync(); else await tx.RollbackAsync();
            return replay;
        }
        var reader=new PortfolioSnapshotReader(options);
        await using var setup=new QuantDeskDbContext(options); await setup.Database.MigrateAsync();
        try
        {
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO utilisateurs (id,keycloak_subject,username,email,created_at_utc) VALUES ({owner},{"option-"+owner.ToString("N")},{"option_"+owner.ToString("N")},{"fixture@example.invalid"},{DateTime.UtcNow})");
            setup.ComptesTrading.Add(personal); await setup.SaveChangesAsync();
            // Fixture only: insert a second account using existing account model, change type before creating personal uniqueness conflict.
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO comptes_trading (\"Id\",owner_user_id,account_type,currency,cash_balance,version,created_at_utc) VALUES ({arena.Id},{owner},'Arena','USD',10000,0,{DateTime.UtcNow})");
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO portefeuilles (compte_trading_id) VALUES ({arena.Id})");
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO cash_journal (\"Id\",compte_trading_id,amount,event_key,created_at_utc) VALUES ({Guid.NewGuid()},{arena.Id},10000,{$"initial-funding:{arena.Id:D}"},{DateTime.UtcNow})");
            await using(var db=new QuantDeskDbContext(options))
            await using(var tx=await db.Database.BeginTransactionAsync())
            {
                await OptionReferenceStore.RegisterContractAsync(db,terms); await OptionReferenceStore.BindVirtualAccountAsync(db,owner,arena.Id,scope); await tx.CommitAsync();
            }
            var buy=Guid.NewGuid(); var reserve=E(OptionEventKind.ReserveBuy,buy,2,4);
            Assert.False(await Apply(reserve)); Assert.True(await Apply(reserve));
            var s=(await reader.ReadOwnedAsync(owner,arena.Id))!; Assert.Equal(800m,s.ReservedCash); Assert.Equal(9200m,s.AvailableCash); Assert.Empty(s.OptionPositions);
            var fill=E(OptionEventKind.Fill,buy,2,3);
            Assert.False(await Apply(fill,false)); Assert.Equal(10000m,(await reader.ReadOwnedAsync(owner,arena.Id))!.CashBalance);
            Assert.False(await Apply(fill)); Assert.True(await Apply(fill));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Apply(fill with {Price=3.1m}));
            s=(await reader.ReadOwnedAsync(owner,arena.Id))!; Assert.Equal(9400m,s.CashBalance); Assert.Equal(0m,s.ReservedCash); Assert.Null(s.Nav); Assert.Equal(2L,Assert.Single(s.OptionPositions).Quantity);
            await using(var db=new QuantDeskDbContext(options))
            await using(var tx=await db.Database.BeginTransactionAsync())
            {
                var now=DateTime.UtcNow; now=now.AddTicks(-(now.Ticks%10));
                await OptionReferenceStore.StoreMarkAsync(db,new(scope,instrument,4.5m,now,clock,"fixture-only")); await tx.CommitAsync();
            }
            s=(await reader.ReadOwnedAsync(owner,arena.Id))!; Assert.Equal(10300m,s.Nav); Assert.Equal(300m,s.UnrealizedPnl);
            // Existing stock reservations and option reservations consume the same available cash.
            var stockOrder=Guid.NewGuid(); var stock=new PortfolioReservationService(options);
            await stock.ReserveAsync(owner,stockOrder,arena.Id,scope,"fixture-stock",EquityReservationSide.Buy,90,100m);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Apply(E(OptionEventKind.ReserveBuy,Guid.NewGuid(),2,3)));
            await stock.ReleaseConfirmedAsync(owner,arena.Id,scope,stockOrder);
            var sellA=Guid.NewGuid(); var sellB=Guid.NewGuid();
            async Task<bool> TryReserve(Guid id)
            {
                try { await Apply(E(OptionEventKind.ReserveSell,id,2,5)); return true; }
                catch(InvalidOperationException) { return false; }
            }
            var race=await Task.WhenAll(TryReserve(sellA),TryReserve(sellB));
            Assert.Equal(1,race.Count(x=>x));
            await Apply(E(OptionEventKind.Release,race[0]?sellA:sellB));
            var sell=Guid.NewGuid(); await Apply(E(OptionEventKind.ReserveSell,sell,1,5));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Apply(E(OptionEventKind.ReserveSell,Guid.NewGuid(),2,5)));
            await Apply(E(OptionEventKind.Fill,sell,1,5));
            var expiry=E(OptionEventKind.Expire,price:110,time:terms.ExpiresAtMarketUtc);
            Assert.False(await Apply(expiry)); Assert.True(await Apply(expiry));
            s=(await reader.ReadOwnedAsync(owner,arena.Id))!; Assert.Equal(10900m,s.CashBalance); Assert.Equal(900m,s.RealizedPnl); Assert.Equal(10900m,s.Nav); Assert.True(Assert.Single(s.OptionPositions).Expired);
            var original=(await reader.ReadOwnedAsync(owner,personal.Id))!; Assert.Equal(10000m,original.CashBalance); Assert.Empty(original.OptionPositions);
            Assert.Null(await reader.ReadOwnedAsync(Guid.NewGuid(),arena.Id));
            await using var check=new QuantDeskDbContext(options); Assert.Equal(10900m,await check.CashJournal.Where(j=>j.CompteTradingId==arena.Id).SumAsync(j=>j.Amount));
        }
        finally
        {
            await using var db=new QuantDeskDbContext(options);
            await using var tx=await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.events WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.reservations WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.positions WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.marks WHERE scope_id={scope}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.contracts WHERE scope_id={scope}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.account_scopes WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM equity_order_reservations WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM comptes_trading WHERE owner_user_id={owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id={owner}");
            await tx.CommitAsync();
        }
    }
    // Configurable, one-shot demonstration using the actual repository and snapshot reader.
    // No API, market provider registration or production seed is involved.
    private sealed record SandboxInput
    {
        public string Kind { get; init; } = "Call";
        public decimal StartingCash { get; init; } = 10000m;
        public long Quantity { get; init; } = 2;
        public long SellQuantity { get; init; } = 1;
        public int Multiplier { get; init; } = 100;
        public decimal Strike { get; init; } = 100m;
        public decimal LimitPremium { get; init; } = 4m;
        public decimal Premium { get; init; } = 3m;
        public decimal Mark { get; init; } = 4.5m;
        public decimal SalePremium { get; init; } = 5m;
        public decimal SettlementPrice { get; init; } = 110m;
    }
    private sealed record SandboxRow(string Stage, decimal Cash, decimal ReservedCash,
        decimal AvailableCash, long Contracts, long ReservedContracts, decimal CostBasis,
        decimal? Mark, decimal? OptionValue, decimal? Equity, decimal RealizedPnl,
        decimal? UnrealizedPnl, bool Expired);

    [Fact]
    public async Task Configurable_sandbox_accounting_scenario()
    {
        var config = Environment.GetEnvironmentVariable("QD_OPTIONS_SANDBOX_INPUT");
        var reportPath = Environment.GetEnvironmentVariable("QD_OPTIONS_SANDBOX_REPORT");
        var input = string.IsNullOrEmpty(config) ? new SandboxInput() :
            JsonSerializer.Deserialize<SandboxInput>(config) ?? throw new InvalidOperationException("Invalid sandbox input.");
        if (input.Kind is not ("Call" or "Put") || input.Quantity is < 2 or > 100 ||
            input.SellQuantity < 1 || input.SellQuantity >= input.Quantity || input.Multiplier is < 1 or > 1000 ||
            input.StartingCash <= 0 || input.StartingCash > 100000000m || decimal.Round(input.StartingCash,2) != input.StartingCash ||
            new[] {input.Strike,input.Premium,input.LimitPremium,input.SalePremium}.Any(p => p <= 0 || p > 100000m || decimal.Round(p,4)!=p) ||
            new[] {input.Mark,input.SettlementPrice}.Any(p => p < 0 || p > 100000m || decimal.Round(p,4)!=p) ||
            input.LimitPremium < input.Premium || input.Quantity * (decimal)input.Multiplier * input.LimitPremium > input.StartingCash)
            throw new ArgumentException("Invalid sandbox scenario: check quantity, prices, precision and available funding.");
        var raw = Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING") ?? throw new InvalidOperationException("QD_TEST_CONNECTION_STRING is required.");
        var cs = new NpgsqlConnectionStringBuilder(raw);
        if (cs.Database != "quantdesk_test" || cs.Host is not ("127.0.0.1" or "localhost" or "::1"))
            throw new InvalidOperationException("Local test database only.");
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(cs.ConnectionString).Options;
        var owner = Guid.NewGuid(); var scope = Guid.NewGuid();
        var personal = CompteTrading.OpenPersonal(owner,input.StartingCash);
        var arena = CompteTrading.OpenPersonal(owner,input.StartingCash);
        var instrument = "sandbox-" + scope.ToString("N");
        var clock = new DateTime(2030,1,1,0,0,0,DateTimeKind.Utc);
        var terms = new OptionTerms(scope,instrument,"sandbox-underlying",Enum.Parse<OptionKind>(input.Kind),input.Strike,input.Multiplier,clock.AddDays(30));
        var ledger = new OptionLedgerStore(new FixtureAuthority(owner,arena.Id,scope));
        var reader = new PortfolioSnapshotReader(options);
        var rows = new List<SandboxRow>();
        OptionInstruction E(OptionEventKind kind, Guid? order=null,long qty=0,decimal price=0,DateTime? time=null) =>
            new(Guid.NewGuid(),scope,instrument,kind,time??clock,order,qty,price);
        async Task Apply(OptionInstruction instruction, bool replay=false)
        {
            await using var db = new QuantDeskDbContext(options);
            await using var tx = await db.Database.BeginTransactionAsync();
            Assert.Equal(replay,await ledger.ApplyInTransactionAsync(db,owner,arena.Id,instruction));
            await tx.CommitAsync();
        }
        async Task<SandboxRow> Read(string stage)
        {
            var s = await reader.ReadOwnedAsync(owner,arena.Id) ?? throw new InvalidOperationException("Missing sandbox account.");
            var p = s.OptionPositions.SingleOrDefault();
            var row = new SandboxRow(stage,s.CashBalance,s.ReservedCash,s.AvailableCash,p?.Quantity??0,p?.ReservedContracts??0,
                p?.CostBasis??0,p?.MarkPremium,s.OptionMarketValue,s.Nav,s.RealizedPnl,s.UnrealizedPnl,p?.Expired??false);
            rows.Add(row);
            return row;
        }
        decimal gross = input.Quantity * (decimal)input.Multiplier * input.Premium;
        decimal hold = input.Quantity * (decimal)input.Multiplier * input.LimitPremium;
        decimal soldBasis = input.SellQuantity * (decimal)input.Multiplier * input.Premium;
        decimal sale = input.SellQuantity * (decimal)input.Multiplier * input.SalePremium;
        long remaining = input.Quantity - input.SellQuantity;
        decimal payoff = remaining * (decimal)input.Multiplier * Math.Max(0m,input.Kind=="Call" ? input.SettlementPrice-input.Strike : input.Strike-input.SettlementPrice);
        decimal finalCash = input.StartingCash-gross+sale+payoff;
        await using var setup = new QuantDeskDbContext(options);
        await setup.Database.MigrateAsync();
        try
        {
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO utilisateurs (id,keycloak_subject,username,email,created_at_utc) VALUES ({owner},{"sandbox-"+owner.ToString("N")},{"sandbox_"+owner.ToString("N")},{owner.ToString("N")+"@example.invalid"},{DateTime.UtcNow})");
            setup.ComptesTrading.Add(personal); await setup.SaveChangesAsync();
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO comptes_trading (\"Id\",owner_user_id,account_type,currency,cash_balance,version,created_at_utc) VALUES ({arena.Id},{owner},'Arena','USD',{input.StartingCash},0,{DateTime.UtcNow})");
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO portefeuilles (compte_trading_id) VALUES ({arena.Id})");
            await setup.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO cash_journal (\"Id\",compte_trading_id,amount,event_key,created_at_utc) VALUES ({Guid.NewGuid()},{arena.Id},{input.StartingCash},{$"initial-funding:{arena.Id:D}"},{DateTime.UtcNow})");
            await using(var db=new QuantDeskDbContext(options))
            await using(var tx=await db.Database.BeginTransactionAsync())
            {
                await OptionReferenceStore.RegisterContractAsync(db,terms);
                await OptionReferenceStore.BindVirtualAccountAsync(db,owner,arena.Id,scope);
                await tx.CommitAsync();
            }
            var row = await Read("Initial funding");
            Assert.Equal(input.StartingCash,row.Cash); Assert.Equal(0L,row.Contracts);
            var order = Guid.NewGuid();
            await Apply(E(OptionEventKind.ReserveBuy,order,input.Quantity,input.LimitPremium));
            row = await Read("Buy reservation"); Assert.Equal(hold,row.ReservedCash); Assert.Equal(input.StartingCash-hold,row.AvailableCash);
            var fill = E(OptionEventKind.Fill,order,input.Quantity,input.Premium);
            await Apply(fill); await Apply(fill,true);
            row = await Read("Purchase confirmed; no mark");
            Assert.Equal(input.StartingCash-gross,row.Cash); Assert.Equal(input.Quantity,row.Contracts); Assert.Equal(gross,row.CostBasis); Assert.Equal(0m,row.ReservedCash); Assert.Null(row.Equity);
            await using(var db=new QuantDeskDbContext(options))
            await using(var tx=await db.Database.BeginTransactionAsync())
            {
                var now=DateTime.UtcNow; now=now.AddTicks(-(now.Ticks%10));
                await OptionReferenceStore.StoreMarkAsync(db,new(scope,instrument,input.Mark,now,clock,"sandbox-fixture-only"));
                await tx.CommitAsync();
            }
            row = await Read("Market mark received");
            var markValue=input.Quantity*(decimal)input.Multiplier*input.Mark;
            Assert.Equal(markValue,row.OptionValue); Assert.Equal(input.StartingCash-gross+markValue,row.Equity); Assert.Equal(markValue-gross,row.UnrealizedPnl);
            var sell = Guid.NewGuid();
            await Apply(E(OptionEventKind.ReserveSell,sell,input.SellQuantity,input.SalePremium));
            row = await Read("Sell reservation"); Assert.Equal(input.SellQuantity,row.ReservedContracts);
            await Apply(E(OptionEventKind.Fill,sell,input.SellQuantity,input.SalePremium));
            row = await Read("Sale confirmed (previous mark retained)");
            Assert.Equal(input.StartingCash-gross+sale,row.Cash); Assert.Equal(sale-soldBasis,row.RealizedPnl); Assert.Equal(remaining,row.Contracts); Assert.Equal(gross-soldBasis,row.CostBasis); Assert.Equal(0L,row.ReservedContracts);
            var expiry = E(OptionEventKind.Expire,price:input.SettlementPrice,time:terms.ExpiresAtMarketUtc);
            await Apply(expiry); await Apply(expiry,true);
            row = await Read("Expiration settled; replay ignored");
            Assert.Equal(finalCash,row.Cash); Assert.Equal(finalCash,row.Equity); Assert.Equal(finalCash-input.StartingCash,row.RealizedPnl); Assert.Equal(0L,row.Contracts); Assert.True(row.Expired);
            var original=await reader.ReadOwnedAsync(owner,personal.Id) ?? throw new InvalidOperationException("Missing personal fixture.");
            Assert.Equal(input.StartingCash,original.CashBalance); Assert.Empty(original.OptionPositions);
            Assert.Null(await reader.ReadOwnedAsync(Guid.NewGuid(),arena.Id));
            await using var check=new QuantDeskDbContext(options);
            Assert.Equal(finalCash,await check.CashJournal.Where(j=>j.CompteTradingId==arena.Id).SumAsync(j=>j.Amount));
        }
        finally
        {
            await using var db=new QuantDeskDbContext(options);
            await using var tx=await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.events WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.reservations WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.positions WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.marks WHERE scope_id={scope}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.contracts WHERE scope_id={scope}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM qd_options.account_scopes WHERE account_id={arena.Id}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM comptes_trading WHERE owner_user_id={owner}");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM utilisateurs WHERE id={owner}");
            await tx.CommitAsync();
        }
        // Only publish after assertions AND cleanup succeed. No report by default in CI.
        if (!string.IsNullOrWhiteSpace(reportPath))
            await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(new { Input=input, Rows=rows, FinalCash=rows[^1].Cash, RealizedPnl=rows[^1].RealizedPnl, PersonalIsolationPassed=true, JournalReconciled=true, CleanupCompleted=true },new JsonSerializerOptions { WriteIndented=true }));
    }
}
