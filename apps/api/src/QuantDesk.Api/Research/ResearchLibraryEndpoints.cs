using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;

namespace QuantDesk.Api.Research;

public static class ResearchLibraryEndpoints
{
    public sealed record PackagePin(string Name, string Version);
    private const int MaxLockBytes = 256 * 1024;

    public static IEndpointRouteBuilder MapResearchLibraryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/research/execution-environments", async (
            HttpContext context, IReadOnlyList<ApprovedExecutionEnvironment> environments,
            ResearchAssignmentAcceptanceOptions assignment, IConfiguration configuration,
            IWebHostEnvironment host, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!Guid.TryParse(context.User.FindFirst("quantdesk_user_id")?.Value, out var owner) || owner == Guid.Empty)
                return Results.Json(ExecutionWire.Error(401, "AUTHENTICATION_REQUIRED", "Authentication required.").Body, statusCode: 401);

            if (environments.Count > 64)
                return Results.Json(ExecutionWire.Error(503, "CAPACITY_UNAVAILABLE", "Environment catalog exceeds capacity.").Body, statusCode: 503);

            var root = configuration["ResearchExecution:EnvironmentLockDirectory"];
            if (string.IsNullOrWhiteSpace(root) && host.IsDevelopment())
                root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuantDesk", "dependency-cache");
            var profiles = new List<object>();
            foreach (var profile in environments.OrderBy(e => e.ProfileId, StringComparer.Ordinal))
            {
                var pins = await ReadApprovedLockAsync(root, profile, ct);
                profiles.Add(new
                {
                    profile.ProfileId, profile.EnvironmentId, profile.Version, profile.Digest, profile.PythonVersion,
                    inventoryStatus = pins is null ? "UNAVAILABLE" : "VERIFIED_LOCK",
                    dispatchConfigured = host.IsDevelopment()
                        && configuration.GetValue<bool>("ResearchExecution:EnableAdmissionAcceptance")
                        && assignment.Enabled && assignment.EnvironmentDigest == profile.Digest,
                    packages = pins ?? Array.Empty<PackagePin>()
                });
            }
            return Results.Json(new { catalogVersion = "1.0", profiles });
        }).RequireAuthorization("PlayerOnly");
        return app;
    }

    // Only trusted server configuration supplies the root. The caller cannot choose a file.
    // A verified lock is an approved inventory, not a proof that a worker has mounted it.
    public static async Task<PackagePin[]?> ReadApprovedLockAsync(
        string? root, ApprovedExecutionEnvironment profile, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || !ExecutionWire.Digest(profile.Digest))
            return null;
        try
        {
            var path = Path.Combine(root, profile.Digest[7..], "lock.json");
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 4096, useAsync: true);
            if (stream.Length is < 1 or > MaxLockBytes) return null;
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, ct);
            if (stream.ReadByte() != -1) return null;
            var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!string.Equals(digest, profile.Digest, StringComparison.Ordinal)) return null;
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            var lockFile = doc.RootElement;
            if (!ExactFields(lockFile, "policy", "imageId", "pythonVersion", "architecture", "wheels")
                || lockFile.GetProperty("policy").GetString() != "wheel-only-v1"
                || lockFile.GetProperty("pythonVersion").GetString() != profile.PythonVersion
                || !ExecutionWire.Digest(lockFile.GetProperty("imageId").GetString())
                || lockFile.GetProperty("architecture").GetString() is not ("amd64" or "arm64")) return null;

            var wheels = lockFile.GetProperty("wheels");
            if (wheels.ValueKind != JsonValueKind.Array || wheels.GetArrayLength() is < 1 or > 64) return null;
            var pins = new List<PackagePin>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var wheel in wheels.EnumerateArray())
            {
                if (!ExactFields(wheel, "name", "version", "filename", "sha256")) return null;
                var name = wheel.GetProperty("name").GetString();
                var version = wheel.GetProperty("version").GetString();
                var filename = wheel.GetProperty("filename").GetString();
                if (name is null || name.Length > 128 || !Regex.IsMatch(name, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")
                    || version is null || !Regex.IsMatch(version, @"\A[A-Za-z0-9][A-Za-z0-9.+!_-]{0,127}\z")
                    || filename is null || !Regex.IsMatch(filename, @"\A[A-Za-z0-9_.+-]{1,236}\.whl\z")
                    || !ExecutionWire.Digest(wheel.GetProperty("sha256").GetString()) || !names.Add(name))
                    return null;
                pins.Add(new(name, version));
            }
            return pins.OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static bool ExactFields(JsonElement element, params string[] fields)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        var expected = new HashSet<string>(fields, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!expected.Remove(property.Name)) return false;
        return expected.Count == 0;
    }
}
