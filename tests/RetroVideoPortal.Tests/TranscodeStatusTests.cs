using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class TranscodeStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);

    private static TranscodeJob Job(TranscodeJobState state, string phase = "", int progress = 0, int attempt = 0, TimeSpan? running = null) =>
        new("j", "v", "o", "o/v.mp4", "e", "local", Now.AddHours(-1), State: state, Attempt: attempt, Progress: progress, Phase: phase,
            StartedUtc: running is null ? null : Now - running, AssignedWorkerId: "w", Detail: "libx264");

    [Theory]
    [InlineData(TranscodeJobState.Queued, 0, "Queued")]
    [InlineData(TranscodeJobState.Queued, 2, "RetryScheduled")]
    [InlineData(TranscodeJobState.Assigned, 1, "Assigned")]
    [InlineData(TranscodeJobState.Completed, 1, "Ready")]
    [InlineData(TranscodeJobState.Failed, 5, "Failed")]
    [InlineData(TranscodeJobState.Cancelled, 1, "Cancelled")]
    public void StatesMapToNamedStatuses(TranscodeJobState state, int attempt, string expected) =>
        Assert.Equal(expected, TranscodeStatusView.Describe(Job(state, attempt: attempt), "w1", Now).Status);

    [Fact]
    public void EtaIsOnlyEstimatedFromMeasuredProgress()
    {
        var early = TranscodeStatusView.Describe(Job(TranscodeJobState.Running, "EncodingHls", 3, running: TimeSpan.FromMinutes(1)), "w1", Now);
        Assert.Null(early.EstimatedRemaining);
        var info = TranscodeStatusView.Describe(Job(TranscodeJobState.Running, "EncodingHls", 50, running: TimeSpan.FromMinutes(2)), "w1", Now);
        Assert.Equal(TimeSpan.FromMinutes(2), info.EstimatedRemaining);
        Assert.Contains("w1", info.Text);
        Assert.Contains("geschätzt", info.Text);
        Assert.Null(TranscodeStatusView.Describe(Job(TranscodeJobState.Running, "UploadingSegments", 50, running: TimeSpan.FromMinutes(2)), "w1", Now).EstimatedRemaining);
    }

    [Fact]
    public async Task ReportStoresPhaseAndStripsControlCharacters()
    {
        var queue = new TranscodeJobQueue(new MemoryDocumentStore<TranscodeJob>(), TimeProvider.System);
        await queue.EnqueueAsync("v", "o", "o/v.mp4", "etag", "local");
        var claimed = (await queue.ClaimAsync("w", "local"))!;
        await queue.StartAsync(claimed.JobId, "w", claimed.FencingToken);
        var reported = await queue.ReportAsync(claimed.JobId, "w", claimed.FencingToken, "hls", 10, default, "EncodingHls", "libx264\n\u001b[31m" + new string('x', 500));
        Assert.Equal("EncodingHls", reported!.Phase);
        Assert.DoesNotContain('\n', reported.Detail);
        Assert.True(reported.Detail.Length <= 200);
    }

    [Fact]
    public void ForVideosIgnoresFinishedJobsAndUsesWorkerName()
    {
        var workers = new[] { new WorkerRecord("w", "Mac", Now) };
        var map = TranscodeStatusView.ForVideos([Job(TranscodeJobState.Running, "Analyzing", 1, running: TimeSpan.FromSeconds(5)), Job(TranscodeJobState.Completed) with { JobId = "x", SourceBlob = "other" }], workers, Now);
        Assert.Single(map);
        Assert.Equal("Mac", map["o/v.mp4"].Worker);
    }

    [Fact]
    public void RecommendationsComeOnlyFromMeasurements()
    {
        var local = new WorkerRecord("l", "Docker", Now, IsLocal: true);
        Assert.Contains("Keine Benchmarks", TranscodeRecommendations.From(new TranscodeSettings(), [], [local])[0]);
        var fast = new WorkerRecord("m", "Mac", Now, BenchmarkScore: 6.0);
        var slow = local with { BenchmarkScore = 1.0 };
        var text = string.Join(" ", TranscodeRecommendations.From(new TranscodeSettings(), [], [fast, slow]));
        Assert.Contains("Mac", text);
        Assert.Contains("6,00", text.Replace('.', ',')); // kulturabhängige Darstellung
        var equal = TranscodeRecommendations.From(new TranscodeSettings(), [], [fast, slow with { BenchmarkScore = 5.0 }]);
        Assert.DoesNotContain(equal, x => x.Contains("Mac"));
    }
}
