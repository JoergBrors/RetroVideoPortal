using System.Security.Cryptography;
using RetroVideoPortal.Infrastructure.Workers;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class AgentDownloadTests
{
    [Fact]
    public void ListsOnlyKnownPlatformsWithHash()
    {
        var root = Directory.CreateTempSubdirectory("agents-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "win-x64"));
        File.WriteAllBytes(Path.Combine(root, "win-x64", "rvp-worker.exe"), [1, 2, 3]);
        Directory.CreateDirectory(Path.Combine(root, "evil"));
        File.WriteAllBytes(Path.Combine(root, "evil", "rvp-worker"), [9]);
        var agents = new AgentDownloads(root);
        File.WriteAllText(Path.Combine(root, "win-x64", "version.txt"), "1.1.1+abc1234\n");
        var package = Assert.Single(agents.List());
        Assert.Equal("1.1.1+abc1234", package.Version);
        Assert.Equal("win-x64", package.Rid);
        Assert.Equal("rvp-worker-win-x64.exe", package.FileName);
        Assert.Equal(Convert.ToHexString(SHA256.HashData([1, 2, 3])).ToLowerInvariant(), package.Sha256);
        File.WriteAllBytes(Path.Combine(root, "win-x64", "rvp-worker-tray.exe"), [4]);
        Assert.Equal("rvp-worker-tray-win-x64.exe", agents.Find("win-x64-tray")!.FileName);
        Assert.Equal(2, agents.List().Count);
        Assert.Null(agents.Find("evil"));
        Assert.Null(agents.Find("../win-x64"));
        Assert.Null(new AgentDownloads(Path.Combine(root, "missing")).Find("win-x64"));
    }

    [Fact]
    public void HashFollowsFileChanges()
    {
        var root = Directory.CreateTempSubdirectory("agents-").FullName;
        Directory.CreateDirectory(Path.Combine(root, "linux-x64"));
        var file = Path.Combine(root, "linux-x64", "rvp-worker");
        File.WriteAllBytes(file, [1]);
        var agents = new AgentDownloads(root);
        var first = agents.Find("linux-x64")!.Sha256;
        File.WriteAllBytes(file, [1, 2]);
        Assert.NotEqual(first, agents.Find("linux-x64")!.Sha256);
    }
}

public sealed class WorkerAdminTests
{
    [Fact]
    public async Task OnlyRevokedExternalWorkersCanBeDeleted()
    {
        var registry = new WorkerRegistry(new MemoryDocumentStore<RetroVideoPortal.Core.WorkerRecord>(), TimeProvider.System);
        var external = await registry.CreateAsync("x", TimeSpan.FromMinutes(5));
        var local = await registry.CreateAsync("l", TimeSpan.FromMinutes(5), isLocal: true);
        Assert.False(await registry.DeleteRevokedAsync(external.WorkerId));
        await registry.RevokeAsync(external.WorkerId);
        await registry.RevokeAsync(local.WorkerId);
        Assert.False(await registry.DeleteRevokedAsync(local.WorkerId));
        Assert.True(await registry.DeleteRevokedAsync(external.WorkerId));
        Assert.Single(await registry.ListAsync());
    }

    [Theory]
    [InlineData("http://192.168.0.1:11000", true)]
    [InlineData("https://blob.example.org", true)]
    [InlineData("http://localhost:11000", false)]
    [InlineData("http://azurite:10000", false)]
    [InlineData("http://user:pw@blob.example.org", false)]
    [InlineData("https://blob.example.org/?sig=1", false)]
    [InlineData("ftp://blob.example.org", false)]
    public void TransferAddressAcceptsOnlyReachableHosts(string value, bool valid) =>
        Assert.Equal(valid, RetroVideoPortal.Core.TransferAddress.Parse(value) is not null);
}
