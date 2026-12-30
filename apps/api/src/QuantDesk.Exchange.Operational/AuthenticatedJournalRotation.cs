using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Npgsql;
using QuantDesk.Exchange.Outcomes.Client;
using V = QuantDesk.Contracts.V2.Exchange;

namespace QuantDesk.Exchange.Operational;

public sealed record RotationResult(Guid RetiredEpoch, long RetiredHead, Guid ActiveEpoch, string ArchivePath, string ArchiveSha256);

// Trusted local maintenance candidate. NOT an HTTP endpoint or production rotation service.
// Caller must stop old engine and all independent writers, protect the local files/executables,
// and keep the successor quiescent until this operation returns. Leases cover cooperating hosts/flows only.
public static class AuthenticatedJournalRotation
{
    public static async Task<RotationResult> RotateTestAsync(string connectionString, string oldJournal,
        Guid oldEpoch, long expectedHead, string archivePath, string nativeServer, string nativeVerifier,
        string tlsDirectory, int successorPort, Guid successorEpoch, CancellationToken ct = default)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (builder.Database != "quantdesk_test" || builder.Host is not ("127.0.0.1" or "localhost"))
            throw new InvalidOperationException("Local quantdesk_test required.");
        if (oldEpoch == Guid.Empty || successorEpoch == Guid.Empty || oldEpoch == successorEpoch || expectedHead is < 0 or > 2048)
            throw new ArgumentException("Distinct epochs and bounded head required.");
        builder.Pooling = false; builder.Multiplexing = false; builder.Timeout = 10; builder.CommandTimeout = 15;
        oldJournal = Path.GetFullPath(oldJournal); archivePath = Path.GetFullPath(archivePath);
        nativeServer = Path.GetFullPath(nativeServer); nativeVerifier = Path.GetFullPath(nativeVerifier);
        tlsDirectory = Path.GetFullPath(tlsDirectory);
        if (!File.Exists(oldJournal) || !File.Exists(nativeServer) || !File.Exists(nativeVerifier) || !Directory.Exists(tlsDirectory))
            throw new InvalidOperationException("Missing trusted maintenance input.");
        if (!Directory.Exists(Path.GetDirectoryName(archivePath))) throw new InvalidOperationException("Archive parent must exist.");
        var tls = OutcomeTlsOptions.FromDirectory(tlsDirectory);
        // No plaintext constructor or automatic transport fallback in this operation.
        using var successor = new OutcomeExchangeClient(tls, successorPort, successorEpoch);
        await using var conn = new NpgsqlConnection(builder.ConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var lease in new long[] { 6061204, 6061203 })
        {
            await using var q = new NpgsqlCommand("SELECT pg_try_advisory_xact_lock(@lease)", conn, tx);
            q.Parameters.AddWithValue("lease", lease);
            if (await q.ExecuteScalarAsync(ct) is not true) throw new InvalidOperationException("Operational host or flow still owns lease.");
        }
        await using (var q = new NpgsqlCommand("SET LOCAL lock_timeout='5s'; LOCK TABLE qd_exchange_v4.journal_binding, qd_exchange_v4.commands, public.equity_order_reservations IN SHARE ROW EXCLUSIVE MODE", conn, tx))
            await q.ExecuteNonQueryAsync(ct);
        var store = new OperationalCommandStore(conn, tx, 2);
        var binding = await store.GetBindingAsync(ct);
        if (binding.Epoch != oldEpoch || binding.ObservedHead != expectedHead || binding.Cursor != expectedHead)
            throw new InvalidOperationException("Active epoch or reconciled head mismatch.");
        await using (var q = new NpgsqlCommand("SELECT qd_exchange_v4.assert_retirement_ready(@epoch,@head)", conn, tx))
        {
            q.Parameters.AddWithValue("epoch", oldEpoch); q.Parameters.AddWithValue("head", expectedHead);
            await q.ExecuteNonQueryAsync(ct);
        }
        var initial = await successor.GetStatusAsync(ct);
        if (initial.HighWatermark != 0) throw new InvalidOperationException("Successor journal must be empty.");
        // Hold original file exclusively on Windows until commit; the native verifier and
        // replay server use a private proof copy. Never reopen or mutate the original.
        using var source = new FileStream(oldJournal, FileMode.Open, FileAccess.Read, FileShare.None);
        using var archive = new FileStream(archivePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        await source.CopyToAsync(archive, ct); archive.Flush(true);
        source.Position = 0; archive.Position = 0;
        var hash = Digest(archive);
        if (Digest(source) != hash) throw new InvalidDataException("Archive differs from source journal.");
        var proofDir = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(archivePath)!, ".qd-rotation-proof-" + Guid.NewGuid().ToString("N"))).FullName;
        var proofFile = Path.Combine(proofDir, "journal.v4");
        try
        {
            archive.Position = 0;
            using (var proof = new FileStream(proofFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await archive.CopyToAsync(proof, ct); proof.Flush(true); }
            if (DigestFile(proofFile) != hash) throw new InvalidDataException("Proof copy differs from archive.");
            await VerifyAsync(nativeVerifier, proofFile, oldEpoch, expectedHead, ct);
            // Authenticate replay of the exact verified snapshot and compare every durable
            // decision (including execution identity/time) with PostgreSQL, not just counts.
            await using (var replay = await ReplayServer.StartAsync(nativeServer, proofFile, oldEpoch, tlsDirectory, ct))
            {
                if ((await replay.Client.GetStatusAsync(ct)).HighWatermark != expectedHead)
                    throw new InvalidDataException("Replay head mismatch.");
                long after = 0;
                while (after < expectedHead)
                {
                    var page = await replay.Client.GetDeliveryBatchAsync(after, 64, ct);
                    if (page.HighWatermark != expectedHead || page.Records.Count == 0) throw new InvalidDataException("Replay delivery head mismatch.");
                    foreach (var record in page.Records)
                    {
                        ++after;
                        await using var q = new NpgsqlCommand("SELECT command_id,decision_payload FROM qd_exchange_v4.commands WHERE journal_epoch=@epoch AND decision_sequence=@seq", conn, tx);
                        q.Parameters.AddWithValue("epoch",oldEpoch); q.Parameters.AddWithValue("seq",after);
                        await using var r = await q.ExecuteReaderAsync(ct);
                        if (!await r.ReadAsync(ct) || r.GetGuid(0) != Guid.Parse(OutcomeWire.CommandId(record)) || r.IsDBNull(1) ||
                            !V.DecisionRecord.Parser.ParseFrom(r.GetFieldValue<byte[]>(1)).Equals(record))
                            throw new InvalidDataException("Archived decision differs from PostgreSQL.");
                    }
                }
                if ((await replay.Client.GetStatusAsync(ct)).HighWatermark != expectedHead) throw new InvalidDataException("Replay head changed.");
            }
            if (DigestFile(proofFile) != hash) throw new InvalidDataException("Verified replay copy changed.");
        }
        finally { Directory.Delete(proofDir, recursive: true); }
        archive.Position = 0; source.Position = 0;
        if (Digest(archive) != hash || Digest(source) != hash) throw new InvalidDataException("Archive or source changed.");
        var status = await successor.GetStatusAsync(ct);
        if (status.HighWatermark != 0) throw new InvalidOperationException("Successor journal must be empty.");
        await using (var q = new NpgsqlCommand("SELECT qd_exchange_v4.retire_and_activate_epoch(@old,@head,0::bigint,@hash,@new,@format,@healthy,@newhead)", conn, tx))
        {
            q.Parameters.AddWithValue("old",oldEpoch); q.Parameters.AddWithValue("head",expectedHead);
            q.Parameters.AddWithValue("hash",hash); q.Parameters.AddWithValue("new",successorEpoch);
            q.Parameters.AddWithValue("format",checked((int)status.JournalFormat)); q.Parameters.AddWithValue("healthy",status.Healthy); q.Parameters.AddWithValue("newhead",status.HighWatermark);
            await q.ExecuteNonQueryAsync(ct);
        }
        // Once created, archive is deliberately retained even on failure/ambiguous commit.
        // On commit exception, inspect active binding before any retry; never guess outcome.
        await tx.CommitAsync(ct);
        return new(oldEpoch, expectedHead, successorEpoch, archivePath, hash);
    }
    private static string Digest(Stream stream) => Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    private static string DigestFile(string path) { using var s = File.OpenRead(path); return Digest(s); }
    private static ProcessStartInfo Info(string exe, params string[] args)
    {
        var s = new ProcessStartInfo(exe) { UseShellExecute=false, RedirectStandardOutput=true, CreateNoWindow=true };
        foreach (var a in args) s.ArgumentList.Add(a);
        // Child verifier/engine has no need for the DB password.
        s.Environment.Remove("QD_TEST_CONNECTION_STRING");
        return s;
    }
    private static async Task StopAsync(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree:true); await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { p.Dispose(); }
    }
    private static async Task VerifyAsync(string exe,string file,Guid epoch,long head,CancellationToken ct)
    {
        var p = Process.Start(Info(exe,file,epoch.ToString("D"),head.ToString(CultureInfo.InvariantCulture))) ?? throw new InvalidOperationException("Verifier failed to start.");
        try
        {
            var output = await p.StandardOutput.ReadToEndAsync(ct).WaitAsync(TimeSpan.FromSeconds(30),ct);
            await p.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(30),ct);
            if (p.ExitCode != 0 || output.Trim() != "VERIFIED V4 DRAINED " + head.ToString(CultureInfo.InvariantCulture))
                throw new InvalidDataException("Native drained journal verification failed.");
        }
        finally { await StopAsync(p); }
    }
    private sealed class ReplayServer : IAsyncDisposable
    {
        private readonly Process process;
        public OutcomeExchangeClient Client { get; }
        private ReplayServer(Process p, OutcomeExchangeClient client) { process=p; Client=client; }
        public static async Task<ReplayServer> StartAsync(string exe,string file,Guid epoch,string tlsDirectory,CancellationToken ct)
        {
            var p = Process.Start(Info(exe,"--open-secure-journal",file,epoch.ToString("D"),tlsDirectory)) ?? throw new InvalidOperationException("Replay engine failed to start.");
            try
            {
                var line = await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20),ct);
                var match = Regex.Match(line ?? "", @"^MTLS V2 ONLY: authenticated exchange at 127\.0\.0\.1:(\d+); journal V4$");
                if (!match.Success || !int.TryParse(match.Groups[1].Value,out var port)) throw new InvalidDataException("Unexpected authenticated replay startup.");
                return new(p,new OutcomeExchangeClient(OutcomeTlsOptions.FromDirectory(tlsDirectory),port,epoch));
            }
            catch { await StopAsync(p); throw; }
        }
        public async ValueTask DisposeAsync() { try { Client.Dispose(); } finally { await StopAsync(process); } }
    }
}
