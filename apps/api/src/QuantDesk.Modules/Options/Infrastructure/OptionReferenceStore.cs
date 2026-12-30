using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.Options.Domain;
using QuantDesk.Modules.Portfolio.Infrastructure.Services;

namespace QuantDesk.Modules.Options.Infrastructure;

/// <summary>Typed integration boundary for the external market adapter. No fixture implementation
/// or provider is registered in the API. Only an authenticated server adapter may call these methods;
/// it must validate scope ownership, instrument specifications, and quote provenance first.</summary>
public sealed record OptionMarketMark(Guid ScopeId, string InstrumentId, decimal Premium,
    DateTime ObservedAtUtc, DateTime MarketTimeUtc, string Source);
public static class OptionReferenceStore
{
    private static void RequireTransaction(QuantDeskDbContext db)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Existing transaction required.");
    }
    public static async Task BindVirtualAccountAsync(QuantDeskDbContext db, Guid ownerId,
        Guid accountId, Guid scopeId, CancellationToken ct = default)
    {
        RequireTransaction(db);
        if (scopeId == Guid.Empty) throw new ArgumentException("Market scope is required.");
        var account = await PortfolioReservationService.LockOwnedAccountAsync(db, ownerId, accountId, ct);
        if (account.AccountType is not ("Arena" or "ArenaLiquidity"))
            throw new InvalidOperationException("Only isolated virtual competition accounts are supported.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO qd_options.account_scopes(account_id,scope_id) VALUES ({accountId},{scopeId})
            ON CONFLICT(account_id) DO NOTHING
            """, ct);
        var actual = await db.Database.SqlQuery<Guid>($"""
            SELECT scope_id AS "Value" FROM qd_options.account_scopes WHERE account_id={accountId}
            """).SingleAsync(ct);
        if (actual != scopeId) throw new InvalidOperationException("Account already belongs to another options market.");
    }
    public static async Task RegisterContractAsync(QuantDeskDbContext db, OptionTerms t, CancellationToken ct = default)
    {
        RequireTransaction(db); OptionAccountingRules.ValidateTerms(t);
        if (t.ExpiresAtMarketUtc.Ticks % 10 != 0) throw new ArgumentException("Use microsecond precision for the financial clock.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO qd_options.contracts(scope_id,instrument_id,underlying_id,kind,strike,multiplier,expires_at_market_utc,currency)
            VALUES ({t.ScopeId},{t.InstrumentId},{t.UnderlyingId},{t.Kind.ToString()},{t.Strike},{t.Multiplier},{t.ExpiresAtMarketUtc},'USD')
            ON CONFLICT(scope_id,instrument_id) DO NOTHING
            """, ct);
        var same = await db.Database.SqlQuery<bool>($"""
            SELECT (underlying_id={t.UnderlyingId} AND kind={t.Kind.ToString()} AND strike={t.Strike}
                AND multiplier={t.Multiplier} AND expires_at_market_utc={t.ExpiresAtMarketUtc}) AS "Value"
            FROM qd_options.contracts WHERE scope_id={t.ScopeId} AND instrument_id={t.InstrumentId}
            """).SingleAsync(ct);
        if (!same) throw new InvalidOperationException("Contract identifier already has different immutable terms.");
    }
    /// <summary>Latest trusted mark only. Identical retry is harmless; stale/out-of-order input is
    /// rejected. Quotes are not execution or expiry confirmations.</summary>
    public static async Task StoreMarkAsync(QuantDeskDbContext db, OptionMarketMark mark, CancellationToken ct = default)
    {
        RequireTransaction(db);
        if (mark.ScopeId == Guid.Empty || string.IsNullOrWhiteSpace(mark.InstrumentId) ||
            string.IsNullOrWhiteSpace(mark.Source) || mark.Source.Length > 128 ||
            mark.ObservedAtUtc.Kind != DateTimeKind.Utc || mark.MarketTimeUtc.Kind != DateTimeKind.Utc ||
            mark.ObservedAtUtc.Ticks % 10 != 0 || mark.MarketTimeUtc.Ticks % 10 != 0 ||
            mark.ObservedAtUtc > DateTime.UtcNow)
            throw new ArgumentException("Invalid option mark provenance or time.");
        OptionAccountingRules.Notional(1,1,mark.Premium,true);
        var expiry = await db.Database.SqlQuery<DateTime>($"""
            SELECT expires_at_market_utc AS "Value" FROM qd_options.contracts
            WHERE scope_id={mark.ScopeId} AND instrument_id={mark.InstrumentId}
            """).SingleAsync(ct);
        if (mark.MarketTimeUtc >= expiry) throw new InvalidOperationException("An expired contract needs a settlement event, not a quote.");
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO qd_options.marks AS m(scope_id,instrument_id,premium,observed_at_utc,market_time_utc,source)
            VALUES ({mark.ScopeId},{mark.InstrumentId},{mark.Premium},{mark.ObservedAtUtc},{mark.MarketTimeUtc},{mark.Source})
            ON CONFLICT(scope_id,instrument_id) DO UPDATE SET premium=EXCLUDED.premium,observed_at_utc=EXCLUDED.observed_at_utc,
                market_time_utc=EXCLUDED.market_time_utc,source=EXCLUDED.source
            WHERE (m.observed_at_utc < EXCLUDED.observed_at_utc AND m.market_time_utc <= EXCLUDED.market_time_utc)
                OR (m.observed_at_utc = EXCLUDED.observed_at_utc AND m.market_time_utc = EXCLUDED.market_time_utc
                    AND m.premium = EXCLUDED.premium AND m.source = EXCLUDED.source)
            """, ct);
        if (count != 1) throw new InvalidOperationException("Out-of-order or conflicting option mark.");
    }
}
