using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;
using RetroVideoPortal.Infrastructure.Workers;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class WorkerBootstrapTests
{
    private static readonly TimeSpan Validity = TimeSpan.FromMinutes(30);

    [Fact]
    public async Task PendingCodeIsKeptAndRevokedWorkerStaysRevoked()
    {
        var registry = new WorkerRegistry(new MemoryDocumentStore<WorkerRecord>(), TimeProvider.System);
        var ticket = (await registry.EnsureLocalAsync("Docker-Worker", codeStillAvailable: false, Validity))!;
        Assert.Null(await registry.EnsureLocalAsync("Docker-Worker", codeStillAvailable: true, Validity));
        var credential = (await registry.RegisterAsync(ticket.WorkerId, ticket.Code))!;
        await registry.HeartbeatAsync(credential.WorkerId, "linux-x64", "1", "libx264");
        Assert.Null(await registry.EnsureLocalAsync("Docker-Worker", codeStillAvailable: false, Validity));
        Assert.True((await registry.AuthenticateAsync(credential.WorkerId, credential.Secret))!.IsLocal);

        await registry.RevokeAsync(credential.WorkerId);
        Assert.Null(await registry.EnsureLocalAsync("Docker-Worker", codeStillAvailable: false, Validity));
    }

    [Fact]
    public async Task WmvGetsItsOwnPreferredMp4Job()
    {
        var queue = new TranscodeJobQueue(new MemoryDocumentStore<TranscodeJob>(), TimeProvider.System);
        await queue.EnqueueAsync("a", "o", "a.mp4", "\"1\"", "local");
        var wmv = await queue.EnqueueAsync("b", "o", "b.wmv", "2", "local");
        Assert.Equal("mp4", wmv.JobType);
        Assert.Equal(wmv.JobId, (await queue.EnqueueAsync("b", "o", "b.wmv", "\"2\"", "local")).JobId);
        Assert.Equal("b.wmv", (await queue.ClaimAsync("w", "local"))!.SourceBlob);
        Assert.Null(await queue.ClaimAsync("w", "local", jobTypes: ["mp4"]));
    }

    [Fact]
    public void EachGenerationGetsItsOwnContainer()
    {
        var first = HlsLayout.GenerationContainerFor("a.mp4", "job-1");
        Assert.NotEqual(first, HlsLayout.GenerationContainerFor("a.mp4", "job-2"));
        Assert.NotEqual(first, HlsLayout.ContainerFor("a.mp4"));
        Assert.Equal(HlsLayout.ContainerFor("a.mp4").Length, first.Length);
    }
}
