using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;
using QuantDesk.Exchange.Outcomes.Client;
using QuantDesk.Modules.Arena.Application;
using QuantDesk.Modules.Arena.Domain;
using QuantDesk.Modules.Arena.Infrastructure.Persistence;

namespace QuantDesk.Exchange.Outcomes.Settlement;

/// <summary>Trusted, explicitly invoked quantdesk_test lifecycle candidate. Owns one
/// native process per match while the invocation runs. No shared database, HTTP
/// registration, automatic crash recovery, certificate generation or hosted worker.
/// The operator supplies a private persistent journal directory and trusted TLS files.</summary>
public sealed class ArenaLocalCompetitionSupervisor(string connectionString, ArenaMarketPolicy marketPolicy,
    ArenaLiquidityFundingPolicy fundingPolicy, string executable, string tlsDirectory, string journalDirectory,
    bool allowSharedExecution = false, Action<int, ArenaMarketLaunch>? onConnected = null, Action? onDisconnected = null,
    Func<Guid,DateTimeOffset,DateTimeOffset,int?>? abandonedSlot = null)
{
    private readonly ArenaMatchRepository repository = new(connectionString, allowSharedLobby: allowSharedExecution);
    private readonly TimeProvider clock = TimeProvider.System;

    public async Task<ArenaCompletedResult> RunAsync(Guid matchId, Guid owner, long expectedVersion,
        long firstRoomVersion, long secondRoomVersion, CancellationToken ct = default)
    {
        marketPolicy.Validate(); fundingPolicy.Validate();
        if (marketPolicy.ReferenceAt(0) / 10000m != fundingPolicy.OpeningPrice)
            throw new InvalidOperationException("Market policy and funded genesis differ.");
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable) ||
            !Path.IsPathFullyQualified(tlsDirectory) || !Path.IsPathFullyQualified(journalDirectory) ||
            !Directory.Exists(journalDirectory)) throw new InvalidOperationException("Trusted executable, TLS and persistent journal paths required.");
        foreach (var file in new[] { "server-ca.pem", "client-ca.pem", "server.pem", "server-key.pem", "backend.pem", "backend-key.pem" })
            if (!File.Exists(Path.Combine(tlsDirectory, file))) throw new InvalidOperationException("TLS material missing.");
        // Session advisory lock stays held across native launch and all phases. It
        // is independent of the per-tick lock used by trading and quote refresh.
        await using var lease = await repository.OpenAsync(ct);
        await using (var gate = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended(@key,0))", lease))
        {
            gate.Parameters.AddWithValue("key", $"qd-arena-supervisor:{matchId:D}");
            if (await gate.ExecuteScalarAsync(ct) is not true) throw new InvalidOperationException("Competition supervisor already active.");
        }
        try
        {
            var snapshot = await repository.ReadAsync(matchId, ct) ?? throw new KeyNotFoundException("Match not found.");
            if (snapshot.Match.Mode != ArenaMode.PvP || !snapshot.Match.Participants.Any(p => p.Competitor.Kind == ArenaCompetitorKind.Human && p.Competitor.Id == owner))
                throw new KeyNotFoundException("Match not found.");
            var rules = snapshot.Match.Rules;
            // Validate the command bound before provisioning any virtual balances.
            long ticks = 1L + marketPolicy.StepAt(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.Add(rules.TradingDuration), DateTimeOffset.UnixEpoch.Add(rules.TradingDuration).AddTicks(-1));
            if (1 + 4L * marketPolicy.Levels * ticks + 256 > 2048) throw new InvalidOperationException("Market journal budget exceeded.");
            if (snapshot.Match.State == ArenaMatchState.Completed)
                return await new ArenaCompletedHistory(connectionString, allowSharedExecution).GetAsync(owner, matchId, ct) ?? throw new InvalidOperationException("Completed result missing.");
            var activation = new ArenaPvpActivationService(repository, clock, fundingPolicy, allowSharedExecution);
            if (snapshot.Match.State == ArenaMatchState.Waiting)
                snapshot = (await activation.StartFromRoomAsync(matchId, owner, expectedVersion, firstRoomVersion, secondRoomVersion, ct)).Snapshot;
            if (snapshot.Match.State == ArenaMatchState.Warmup)
            {
                await WaitUntilAsync(snapshot.Match.WarmupEndsAtUtc!.Value, ct);
                snapshot = await activation.AdvanceAsync(matchId, snapshot.Version, ArenaMatchState.Countdown, ct);
            }
            var runner = new ArenaMarketRunner(connectionString, clock, marketPolicy, abandonedSlot);
            var preparing = snapshot.Match.State == ArenaMatchState.Countdown;
            if (!preparing && snapshot.Match.State is not (ArenaMatchState.Running or ArenaMatchState.Finalizing))
                throw new InvalidOperationException("Match is not eligible for supervised execution.");
            bool previouslyPrepared;
            await using (var cmd = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM qd_arena.market_launches WHERE match_id=@id)", lease))
            {
                cmd.Parameters.AddWithValue("id", matchId);
                previouslyPrepared = await cmd.ExecuteScalarAsync(ct) is true;
            }
            if (!preparing && !previouslyPrepared) throw new InvalidOperationException("Running match has no persisted launch; refusing new journal.");
            var launch = preparing ? await runner.PrepareBeforeStartAsync(matchId, ct) : await runner.PrepareAsync(matchId, ct);
            var journal = Path.Combine(journalDirectory, $"{matchId:N}-{launch.JournalEpoch:N}.journal");
            // Missing previously prepared journal is never replaced. A crash between
            // persistence and native creation requires explicit recovery review.
            if (previouslyPrepared != File.Exists(journal)) throw new InvalidOperationException("Journal existence disagrees with persisted launch.");
            var info = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable)! };
            foreach (var arg in launch.EngineArguments(!previouslyPrepared, journal, tlsDirectory)) info.ArgumentList.Add(arg);
            using var child = Process.Start(info) ?? throw new InvalidOperationException("Native exchange did not start.");
            try
            {
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(ct);
                startup.CancelAfter(TimeSpan.FromSeconds(20));
                var line = await child.StandardOutput.ReadLineAsync(startup.Token);
                var parsed = Regex.Match(line ?? "", @"^MTLS ARENA ONLY: authenticated exchange at 127\.0\.0\.1:(\d+); journal Arena2$");
                if (!parsed.Success || !int.TryParse(parsed.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
                    throw new InvalidOperationException("Unexpected native startup response.");
                using var exchange = new ArenaExchangeClient(OutcomeTlsOptions.FromDirectory(tlsDirectory), port, launch.JournalEpoch, launch.Scope, TimeSpan.FromSeconds(3));
                _ = await exchange.GetStatusAsync(ct); // validates authenticated scope and journal epoch
                if (preparing)
                {
                    await runner.RegisterBeforeStartAsync(matchId, exchange, ct);
                    await WaitUntilAsync(snapshot.Match.CountdownEndsAtUtc!.Value, ct);
                    await runner.StartPreparedAsync(matchId, exchange, ct);
                }
                onConnected?.Invoke(port, launch);
                await runner.RunAsync(matchId, exchange, ct);
                return await new ArenaCompletionStore(connectionString, exchange, clock).CompleteAsync(matchId, ct);
            }
            finally
            {
                onDisconnected?.Invoke();
                // Stop only the child owned by this invocation; retain journal and DB.
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
        catch (Exception) when (allowSharedExecution && !ct.IsCancellationRequested)
        {
            // We still own the per-match supervisor lease. No player or maker
            // orders may be admitted before Running. Retain pristine virtual
            // account genesis and any registration journal for audit, never refund
            // into personal accounts or fabricate a completed result.
            var current = await repository.ReadAsync(matchId, ct);
            if (current is not null && current.Match.State is (ArenaMatchState.Warmup or ArenaMatchState.Countdown))
            {
                await using var check = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM qd_arena.order_admissions WHERE match_id=@id)", lease);
                check.Parameters.AddWithValue("id", matchId);
                if (await check.ExecuteScalarAsync(ct) is false)
                    await repository.UpdateAsync(matchId, current.Version, m => m.CancelBeforeStart(clock.GetUtcNow()), ct);
            }
            throw;
        }
        finally
        {
            await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended(@key,0))", lease);
            release.Parameters.AddWithValue("key", $"qd-arena-supervisor:{matchId:D}");
            await release.ExecuteScalarAsync(CancellationToken.None);
        }
    }

    private async Task WaitUntilAsync(DateTimeOffset target, CancellationToken ct)
    {
        var delay = target - clock.GetUtcNow();
        if (delay > TimeSpan.Zero) await Task.Delay(delay, clock, ct);
    }
}
