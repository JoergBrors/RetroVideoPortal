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
        var package = Assert.Single(agents.List());
        Assert.Equal("win-x64", package.Rid);
        Assert.Equal("rvp-worker-win-x64.exe", package.FileName);
        Assert.Equal(Convert.ToHexString(SHA256.HashData([1, 2, 3])).ToLowerInvariant(), package.Sha256);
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
