using Microsoft.Extensions.Configuration;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class SchedulingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static WorkerRecord Worker(string id, bool local = false, string encoders = "libx264", double score = 0) =>
        new(id.PadRight(32, '0'), id, Now, Encoders: encoders, IsLocal: local, BenchmarkScore: score, LastHeartbeatUtc: Now);
    private static TranscodeJob Job(int waitedSeconds = 5, string pinned = "") =>
        new("j".PadRight(32, '0'), "v", "o", "a.mp4", "e", "local", Now.AddSeconds(-waitedSeconds), PinnedWorkerId: pinned);
    private static bool May(SchedulingStrategy s, WorkerRecord who, TranscodeJob job, params WorkerRecord[] online) =>
        Scheduling.MayClaim(s, who, online.Append(who).DistinctBy(w => w.WorkerId).ToList(), job, Now);

    [Fact]
    public void LocalAndRemoteOnlyFilterByKind()
    {
        Assert.True(May(SchedulingStrategy.LocalOnly, Worker("l", local: true), Job()));
        Assert.False(May(SchedulingStrategy.LocalOnly, Worker("r"), Job()));
        Assert.True(May(SchedulingStrategy.RemoteOnly, Worker("r"), Job()));
        Assert.False(May(SchedulingStrategy.RemoteOnly, Worker("l", local: true), Job()));
    }

    [Fact]
    public void HardwareWorkerIsPreferredButCpuWorkerTakesOverAfterTheGracePeriod()
    {
        var gpu = Worker("gpu", encoders: "libx264,h264_nvenc");
        var cpu = Worker("cpu", local: true);
        Assert.True(May(SchedulingStrategy.HardwareFirst, gpu, Job(), cpu));
        Assert.False(May(SchedulingStrategy.HardwareFirst, cpu, Job(waitedSeconds: 10), gpu));
        Assert.True(May(SchedulingStrategy.HardwareFirst, cpu, Job(waitedSeconds: 90), gpu));
        Assert.True(May(SchedulingStrategy.HardwareFirst, cpu, Job(waitedSeconds: 1)), "ohne Hardware-Worker nimmt die CPU sofort");
    }

    [Fact]
    public void FastestUsesMeasuredScoresOnly()
    {
        var fast = Worker("fast", score: 4.2);
        var slow = Worker("slow", score: 1.1);
        Assert.True(May(SchedulingStrategy.Fastest, fast, Job(), slow));
        Assert.False(May(SchedulingStrategy.Fastest, slow, Job(), fast));
        Assert.True(May(SchedulingStrategy.Fastest, slow, Job(waitedSeconds: 120), fast));
        Assert.True(May(SchedulingStrategy.Fastest, Worker("a"), Job(), Worker("b")), "ohne Messwerte gibt es keinen Vorrang");
    }

    [Fact]
    public void ManualHandsOutOnlyPinnedJobs()
    {
        var a = Worker("a");
        var b = Worker("b");
        Assert.False(May(SchedulingStrategy.Manual, a, Job(), b));
        Assert.True(May(SchedulingStrategy.Manual, a, Job(pinned: a.WorkerId), b));
        Assert.False(May(SchedulingStrategy.Manual, b, Job(pinned: a.WorkerId), a));
    }

    [Fact]
    public void PinnedJobWaitsForItsWorkerUnlessThatWorkerIsOffline()
    {
        var a = Worker("a");
        var b = Worker("b");
        Assert.False(May(SchedulingStrategy.Balanced, b, Job(pinned: a.WorkerId), a));
        Assert.True(May(SchedulingStrategy.Balanced, a, Job(pinned: a.WorkerId), b));
        Assert.True(May(SchedulingStrategy.Balanced, b, Job(pinned: a.WorkerId)), "festgelegter Worker ist nicht erreichbar");
        Assert.False(May(SchedulingStrategy.Manual, b, Job(pinned: a.WorkerId)), "manuell wartet immer");
    }

    [Theory]
    [InlineData("https://transfer.example.org", true)]
    [InlineData("https://203.0.113.9:10000", true)]
    [InlineData("http://localhost:11000", false)]
    [InlineData("http://127.0.0.1:11000", false)]
    [InlineData("http://azurite:10000", false)]
    [InlineData("ftp://transfer.example.org", false)]
    [InlineData("nicht-absolut", false)]
    [InlineData("", false)]
    public void TransferEndpointNeverPointsAtDockerInternalOrLoopbackHosts(string value, bool accepted) =>
        Assert.Equal(accepted, TranscodePublisher.TransferEndpoint(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Workers:TransferEndpoint"] = value }).Build(), new TranscodeSettings()) is not null);
}
