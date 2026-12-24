using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using QuantDesk.Modules.Infrastructure.Persistence;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.Execution;
using QuantDesk.Modules.StrategyRegistry.Domain.ValueObjects;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Archives;

namespace QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

/// <summary>Runs only inside the existing fenced settlement transaction.</summary>
internal static class ResearchNativeWorkspacePublication
{
    internal sealed record Receipt(string Status, string WorkingDirectory, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? RevisionId = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? CandidateExpiresAt = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? CaptureDigest = null);

    internal static async Task<Receipt> PublishAsync(QuantDeskDbContext db, ResearchExecution execution,
        WorkerNativeEvidence evidence, string cwd, DateTime now, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Native publication requires the settlement transaction.");
        if (evidence.WorkspaceTarHex is null) return new("UNAVAILABLE", cwd);
        var originalArchive = await db.SourceArchives.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == execution.ArchiveId && x.ProjectId == execution.ProjectId, ct);
        if (originalArchive is null || originalArchive.Digest != evidence.Record.SourceDigest)
            throw new InvalidOperationException("Admitted archive identity changed.");
        var reader = new ZipSourceArchiveReader();
        var original = reader.Read(originalArchive);
        WorkspaceSnapshot candidate;
        string captureDigest;
        try
        {
            candidate = NativeWorkspaceCapture.Decode(evidence.WorkspaceTarHex, original);
            captureDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(evidence.WorkspaceTarHex)));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or OverflowException or FormatException)
        {
            return new("REJECTED", cwd);
        }

        // Editor saves and native publication both acquire this lock before
        // allocating the next revision number, within their write transaction.
        var project = await db.ResearchProjects.FromSqlInterpolated(
            $"SELECT * FROM research_projects WHERE id = {execution.ProjectId} AND owner_user_id = {execution.OwnerUserId} AND deleted_at_utc IS NULL FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (project is null) return new("REJECTED", cwd);
        if (Equal(original, candidate))
            return new("UNCHANGED", cwd, execution.RevisionId.ToString("D"), CaptureDigest: captureDigest);
        var timestamp = now < project.UpdatedAtUtc ? project.UpdatedAtUtc : now;
        // Prove that the candidate is a valid durable source archive before
        // publishing or retaining it for conflict resolution.
        QuantDesk.Modules.StrategyRegistry.Domain.Entities.SourceArchive archive;
        try { archive = new ZipSourceArchiveWriter().Create(project.Id, candidate, timestamp); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or OverflowException)
        { return new("REJECTED", cwd); }

        if (project.CurrentRevisionId != execution.RevisionId)
        {
            try { _ = ResearchProjectZipCodec.Export(candidate); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            { return new("REJECTED", cwd); }
            return new("CONFLICT", cwd, null, ExecutionWire.Utc(now.AddHours(24)), captureDigest);
        }
        var version = project.Version;
        var revision = project.CreateNextRevision(execution.RevisionId, archive, timestamp);
        // Explicit ordering: FK archive -> revision -> project head.
        db.SourceArchives.Add(archive);
        await db.SaveChangesAsync(ct);
        db.WorkspaceRevisions.Add(revision);
        await db.SaveChangesAsync(ct);
        var changed = await db.ResearchProjects.Where(x => x.Id == project.Id && x.OwnerUserId == execution.OwnerUserId &&
            x.DeletedAtUtc == null && x.CurrentRevisionId == execution.RevisionId && x.Version == version)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.CurrentRevisionId, project.CurrentRevisionId)
                .SetProperty(x => x.CurrentRevisionNumber, project.CurrentRevisionNumber)
                .SetProperty(x => x.Version, project.Version)
                .SetProperty(x => x.UpdatedAtUtc, project.UpdatedAtUtc), ct);
        if (changed != 1) throw new InvalidOperationException("Project changed while its publication lock was held.");
        return new("PUBLISHED", cwd, revision.Id.ToString("D"), CaptureDigest: captureDigest);
    }

    internal static bool Equal(WorkspaceSnapshot left, WorkspaceSnapshot right)
    {
        return left.NodeCount == right.NodeCount && left.Nodes.All(node =>
            right.ContainsNode(node.Id) && right.GetNode(node.Id) is { } other &&
            other.Kind == node.Kind && other.IsBinary == node.IsBinary &&
            other.Name == node.Name && other.ParentId == node.ParentId && other.Content == node.Content);
    }

    internal static async Task<byte[]?> ConflictCandidateAsync(QuantDeskDbContext db, ResearchExecution execution,
        DateTime now, CancellationToken ct)
    {
        if (execution.State != "SUCCEEDED" || execution.ResultJson is null) return null;
        using var document = JsonDocument.Parse(execution.ResultJson);
        if (!document.RootElement.TryGetProperty("workspacePublication", out var publication) ||
            publication.GetProperty("status").GetString() != "CONFLICT" ||
            !publication.TryGetProperty("candidateExpiresAt", out var expires) ||
            expires.ValueKind != JsonValueKind.String || expires.GetDateTime() <= now) return null;
        var delivery = await db.ResearchWorkerDeliveries.AsNoTracking()
            .Where(x => x.Operation == "result" && x.Acknowledged &&
                db.ResearchExecutionAttempts.Any(a => a.Id == x.AttemptId && a.ExecutionId == execution.Id && a.OwnerUserId == execution.OwnerUserId))
            .SingleOrDefaultAsync(ct);
        if (delivery is null) return null;
        var originalArchive = await db.SourceArchives.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == execution.ArchiveId && x.ProjectId == execution.ProjectId, ct);
        if (originalArchive is null) return null;
        using var payload = JsonDocument.Parse(delivery.Payload);
        var evidence = WorkerNativeEvidence.Parse(payload.RootElement);
        if (evidence.WorkspaceTarHex is null || originalArchive.Digest != evidence.Record.SourceDigest) return null;
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(evidence.WorkspaceTarHex)));
        if (!publication.TryGetProperty("captureDigest", out var captured) || captured.GetString() != digest) return null;
        return ResearchProjectZipCodec.Export(NativeWorkspaceCapture.Decode(evidence.WorkspaceTarHex,
            new ZipSourceArchiveReader().Read(originalArchive)));
    }
}
