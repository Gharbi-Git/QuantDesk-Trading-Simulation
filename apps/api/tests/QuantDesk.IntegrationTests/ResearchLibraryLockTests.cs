using System.Security.Cryptography;
using System.Text;
using QuantDesk.Api.Research;
using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using Xunit;

namespace QuantDesk.IntegrationTests;

public sealed class ResearchLibraryLockTests
{
    [Fact]
    public async Task OnlyDigestBoundApprovedLockExposesPins()
    {
        var root = Path.Combine(Path.GetTempPath(), "quantdesk-library-" + Guid.NewGuid().ToString("N"));
        var bytes = Encoding.UTF8.GetBytes(
            "{\"policy\":\"wheel-only-v1\",\"imageId\":\"sha256:" + new string('a', 64) +
            "\",\"pythonVersion\":\"3.12.16\",\"architecture\":\"amd64\",\"wheels\":[{\"name\":\"numpy\",\"version\":\"2.1.0\",\"filename\":\"numpy-2.1.0.whl\",\"sha256\":\"sha256:" +
            new string('b', 64) + "\"}]}");
        var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var environment = new ApprovedExecutionEnvironment("python-default", "python-core", "0.1.0", digest, "3.12.16");
        var directory = Path.Combine(root, digest[7..]);
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "lock.json");
            await File.WriteAllBytesAsync(path, bytes);
            var pins = await ResearchLibraryEndpoints.ReadApprovedLockAsync(root, environment, default);
            var pin = Assert.Single(Assert.IsType<ResearchLibraryEndpoints.PackagePin[]>(pins));
            Assert.Equal("numpy", pin.Name);
            Assert.Equal("2.1.0", pin.Version);
            Assert.Null(await ResearchLibraryEndpoints.ReadApprovedLockAsync(root, environment with { PythonVersion = "3.12.15" }, default));
            await File.AppendAllTextAsync(path, " ");
            Assert.Null(await ResearchLibraryEndpoints.ReadApprovedLockAsync(root, environment, default));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
