using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class TranscodeQueueTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (TranscodeJobQueue Queue, Clock Clock) Create()
    {
        var clock = new Clock();
        return (new(new MemoryDocumentStore<TranscodeJob>(), clock), clock);
    }

    [Fact]
    public async Task OnlyOneWorkerGetsAJobAndEnqueueIsIdempotent()
    {
        var (queue, _) = Create();
        var first = await queue.EnqueueAsync("v", "o", "v/version-001.mp4", "etag", "local");
        Assert.Equal(first.JobId, (await queue.EnqueueAsync("v", "o", "v/version-001.mp4", "etag", "local")).JobId);
        var claims = await Task.WhenAll(queue.ClaimAsync("a", "local"), queue.ClaimAsync("b", "local"));
        Assert.Single(claims, job => job is not null);
        Assert.Null(await queue.ClaimAsync("c", "azure:other"));
    }

    [Fact]
    public async Task ExpiredLeaseIsReassignedAndTheStaleWorkerIsRejected()
    {
        var (queue, clock) = Create();
        await queue.EnqueueAsync("v", "o", "blob", "etag", "local");
        var old = (await queue.ClaimAsync("a", "local"))!;
        clock.Now += TranscodeJobQueue.Lease + TimeSpan.FromSeconds(1);
        var next = (await queue.ClaimAsync("b", "local"))!;
        Assert.Equal(old.FencingToken + 1, next.FencingToken);
        Assert.NotEqual(old.OutputGeneration, next.OutputGeneration);
        Assert.Null(await queue.CompleteAsync(old.JobId, "a", old.FencingToken));
        Assert.Equal(TranscodeJobState.Completed, (await queue.CompleteAsync(next.JobId, "b", next.FencingToken))!.State);
    }

    [Fact]
    public async Task RetriesAreLimited()
    {
        var (queue, _) = Create();
        await queue.EnqueueAsync("v", "o", "blob", "etag", "local");
        TranscodeJob? last = null;
        while (await queue.ClaimAsync("a", "local") is { } job) last = await queue.FailAsync(job.JobId, "a", job.FencingToken, "x", retry: true);
        Assert.Equal((TranscodeJobState.Failed, TranscodeJobQueue.MaxAttempts), (last!.State, last.Attempt));
    }

    [Fact]
    public async Task RegistrationCodeWorksOnceAndRevocationIsImmediate()
    {
        var registry = new WorkerRegistry(new MemoryDocumentStore<WorkerRecord>(), new Clock());
        var ticket = await registry.CreateAsync("mac", TimeSpan.FromMinutes(10));
        Assert.Null(await registry.RegisterAsync(ticket.WorkerId, "falsch"));
        var credential = (await registry.RegisterAsync(ticket.WorkerId, ticket.Code))!;
        Assert.Null(await registry.RegisterAsync(ticket.WorkerId, ticket.Code));
        Assert.NotNull(await registry.AuthenticateAsync(credential.WorkerId, credential.Secret));
        await registry.RevokeAsync(credential.WorkerId);
        Assert.Null(await registry.AuthenticateAsync(credential.WorkerId, credential.Secret));
    }
}
