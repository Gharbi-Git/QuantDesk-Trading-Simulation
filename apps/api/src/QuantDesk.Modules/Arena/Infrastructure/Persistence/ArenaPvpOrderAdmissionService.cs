using Microsoft.EntityFrameworkCore;
using Npgsql;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Portfolio.Domain.Entities;
using QuantDesk.Modules.Portfolio.Infrastructure.Services;

namespace QuantDesk.Modules.Arena.Infrastructure.Persistence;

public sealed record ArenaOrderAdmission(Guid MatchId, Guid SessionId, Guid AccountId,
    DateTimeOffset AdmittedAtUtc, ReservationOutcome Reservation);

/// <summary>Local test only. Caller supplies authenticated internal user ID; account is derived
/// from the match. This reserves assets, but does not enqueue or send orders to any exchange.
/// All independent order/settlement writers must be stopped.</summary>
public sealed class ArenaPvpOrderAdmissionService
{
    private readonly ArenaMatchRepository _repository;
    private readonly TimeProvider _clock;
    private readonly HashSet<string> _instruments;
    public ArenaPvpOrderAdmissionService(ArenaMatchRepository repository, TimeProvider clock, IEnumerable<string> reviewedInstruments)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _instruments = new(StringComparer.Ordinal);
        foreach (var i in reviewedInstruments)
            if (string.IsNullOrWhiteSpace(i) || i.Length > 128 || i != i.Trim() || !_instruments.Add(i))
                throw new ArgumentException("Canonical unique instrument IDs required.");
        if (_instruments.Count == 0) throw new ArgumentException("Reviewed instrument allowlist required.");
    }

    public Task<ArenaOrderAdmission> ReserveAsync(Guid matchId, Guid userId, Guid sessionId, Guid orderId,
        string instrumentId, EquityReservationSide side, long quantity, decimal limitPrice, CancellationToken ct = default) =>
        ReserveCoreAsync(matchId,userId,sessionId,orderId,instrumentId,side,quantity,limitPrice,false,ct);

    // Trusted system caller only. Never expose this method through a player endpoint.
    public Task<ArenaOrderAdmission> ReserveLiquidityAsync(Guid matchId, Guid sessionId, Guid orderId,
        string instrumentId, EquityReservationSide side, long quantity, decimal limitPrice, CancellationToken ct = default) =>
        ReserveCoreAsync(matchId,Guid.Empty,sessionId,orderId,instrumentId,side,quantity,limitPrice,true,ct);

    private async Task<ArenaOrderAdmission> ReserveCoreAsync(Guid matchId,Guid userId,Guid sessionId,Guid orderId,
        string instrumentId,EquityReservationSide side,long quantity,decimal limitPrice,bool liquidity,CancellationToken ct)
    {
        if (matchId == Guid.Empty || !_instruments.Contains(instrumentId))
            throw new ArgumentException("Match ID and reviewed instrument required.");
        await using var c = await _repository.OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT id FROM qd_arena.arena_matches WHERE id=@id FOR UPDATE", c, tx))
        {
            cmd.Parameters.AddWithValue("id", matchId);
            if (await cmd.ExecuteScalarAsync(ct) is null) throw new KeyNotFoundException("Arena match not found.");
        }
        var snapshot = await ArenaMatchRepository.ReadCoreAsync(c, tx, matchId, ct) ?? throw new KeyNotFoundException("Arena match not found.");
        var match = snapshot.Match;
        var maker = await ArenaFinancialScope.ReadMakerAsync(c,tx,match,ct);
        ArenaFinancialScope.RequireInstrument(maker,instrumentId);
        if (sessionId != match.SessionId) throw new InvalidOperationException("Wrong session.");
        Guid accountId;
        if(liquidity)
        {
            if(maker is null) throw new InvalidOperationException("Funded maker required.");
            userId=maker.Owner; accountId=maker.Account;
            foreach(var p in match.Participants) ArenaPvpOrderPolicy.ResolveAccount(match,p.Competitor.Id,sessionId);
        }
        else accountId = ArenaPvpOrderPolicy.ResolveAccount(match, userId, sessionId);
        // Maker-enabled sessions only accept orders representable in the native journal.
        if(maker is not null && (quantity<=0 || limitPrice<=0 || limitPrice>ArenaLiquidityFundingPolicy.NativeMoneyMax/quantity))
            throw new ArgumentException("Order exceeds native monetary bounds.");
        var candidate = EquityOrderReservation.Create(orderId, accountId, sessionId, instrumentId, side, quantity, limitPrice);
        await using (var cmd = new NpgsqlCommand("SELECT count(*) FROM qd_arena.readiness_confirmations WHERE match_id=@id", c, tx))
        {
            cmd.Parameters.AddWithValue("id", matchId);
            if (await cmd.ExecuteScalarAsync(ct) is not 2L) throw new InvalidOperationException("Persisted readiness required.");
        }
        if(liquidity)
        {
            foreach(var p in match.Participants.OrderBy(p=>p.Competitor.Id))
            {
                await using var q=new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id FOR SHARE",c,tx);
                q.Parameters.AddWithValue("id",p.Competitor.Id);
                if(await q.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active paired players required.");
            }
            await ArenaFinancialScope.RequireMakerIdentityAsync(c,tx,maker!,ct);
        }
        else await using (var cmd = new NpgsqlCommand("SELECT status FROM public.utilisateurs WHERE id=@id FOR SHARE", c, tx))
        {
            cmd.Parameters.AddWithValue("id", userId);
            if (await cmd.ExecuteScalarAsync(ct) is not "Active") throw new InvalidOperationException("Active identity required.");
        }
        var options = new DbContextOptionsBuilder<QuantDeskDbContext>().UseNpgsql(c).Options;
        await using var db = new QuantDeskDbContext(options);
        await db.Database.UseTransactionAsync(tx, ct);
        var account = await PortfolioReservationService.LockOwnedAccountAsync(db, userId, accountId, ct);
        if (account.AccountType != (liquidity ? "ArenaLiquidity" : "Arena") || account.Currency != match.Rules.Currency)
            throw new InvalidOperationException("Arena account required.");
        Guid? admittedMatch = null, admittedUser = null;
        DateTimeOffset? admittedAt = null;
        await using (var cmd = new NpgsqlCommand("SELECT match_id,owner_id,admitted_ticks FROM qd_arena.order_admissions WHERE order_id=@id", c, tx))
        {
            cmd.Parameters.AddWithValue("id", orderId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                admittedMatch = r.GetGuid(0); admittedUser = r.GetGuid(1);
                admittedAt = new DateTimeOffset(r.GetInt64(2), TimeSpan.Zero);
            }
        }
        var prior = await db.EquityOrderReservations.AsNoTracking().SingleOrDefaultAsync(r => r.OrderId == orderId, ct);
        if (admittedAt.HasValue)
        {
            if (admittedMatch != matchId || admittedUser != userId || prior is null ||
                !PortfolioReservationService.SameRequest(prior, candidate) || match.StartedAtUtc is not DateTimeOffset started ||
                match.TradingEndsAtUtc is not DateTimeOffset end || admittedAt.Value < started || admittedAt.Value >= end)
                throw new InvalidOperationException("Order admission identity conflict.");
            // Historical read-only retry; no new reservation even after deadline.
            await tx.CommitAsync(ct);
            return new(matchId, sessionId, accountId, admittedAt.Value, PortfolioReservationService.Snapshot(prior, true));
        }
        if (prior is not null) throw new InvalidOperationException("Existing non-Arena reservation cannot be adopted.");
        ArenaPvpOrderPolicy.RequireOpen(match, _clock.GetUtcNow());
        await PortfolioReservationService.ReserveNewLockedAsync(db, account, candidate, ct);
        await db.SaveChangesAsync(ct);
        // Capture trusted admission time after account lock and financial writes, before durable admission.
        // The transaction may commit later; no dispatch permission follows from this timestamp.
        var now = _clock.GetUtcNow();
        ArenaPvpOrderPolicy.RequireOpen(match, now);
        await using (var cmd = new NpgsqlCommand("INSERT INTO qd_arena.order_admissions(order_id,match_id," + (liquidity ? "liquidity_owner_id" : "competitor_id") + ",admitted_ticks) VALUES (@order,@match,@user,@ticks)", c, tx))
        {
            cmd.Parameters.AddWithValue("order", orderId); cmd.Parameters.AddWithValue("match", matchId);
            cmd.Parameters.AddWithValue("user", userId); cmd.Parameters.AddWithValue("ticks", now.UtcTicks);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return new(matchId, sessionId, accountId, now, PortfolioReservationService.Snapshot(candidate, false));
    }
}
