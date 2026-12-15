using Microsoft.Extensions.Configuration;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class TranscodeSettingsTests
{
    private static (TranscodeSettingsService Service, string Directory) Create(Dictionary<string, string?>? extra = null)
    {
        var directory = Directory.CreateTempSubdirectory("settings-test-").FullName;
        var values = new Dictionary<string, string?> { ["DataDirectory"] = directory };
        foreach (var (key, value) in extra ?? []) values[key] = value;
        return (new TranscodeSettingsService(new ConfigurationBuilder().AddInMemoryCollection(values).Build()), directory);
    }

    [Fact]
    public void DefaultsKeepTheLegacyBehaviourAndTheConfiguredMode()
    {
        var (service, _) = Create(new() { ["Workers:Mode"] = "Hybrid" });
        Assert.Equal(WorkerMode.Hybrid, service.Current.Mode);
        Assert.Equal("Legacy", service.Current.Profile);
        Assert.Equal(HlsProfile.Legacy.Renditions.Select(r => r.Height), TranscodeProfiles.Resolve(service.Current).Renditions.Select(r => r.Height));
    }

    [Theory]
    [InlineData("Fast", "superfast", 8, "720,360")]
    [InlineData("Balanced", "veryfast", 6, "1080,720,480,360")]
    [InlineData("Quality", "medium", 4, "1080,720,480,360,240")]
    public void NamedProfilesMatchTheSpecification(string name, string preset, int seconds, string heights)
    {
        var profile = TranscodeProfiles.Resolve(new TranscodeSettings(Profile: name));
        Assert.Equal((preset, seconds, heights), (profile.Preset, profile.SegmentSeconds, string.Join(',', profile.Renditions.Select(r => r.Height))));
    }

    [Fact]
    public void InvalidValuesAreRejectedAndNothingIsWritten()
    {
        var (service, directory) = Create();
        var errors = service.Save(s => s with { CustomPreset = "placebo; rm -rf /", UploadParallelism = 99, Encoder = "h265_magic" });
        Assert.Equal(3, errors.Count);
        Assert.False(File.Exists(Path.Combine(directory, "transcode-settings.json")));
        Assert.Equal(0, service.Current.Version);
        Assert.NotEmpty(service.Save(s => s with { CustomRenditions = [TranscodeProfiles.Rendition(720, 999999)] }));
        Assert.NotEmpty(service.Save(s => s with { CustomRenditions = [] }));
    }

    [Fact]
    public void SavedSettingsAreVersionedAndSurviveAFreshService()
    {
        var (service, directory) = Create();
        Assert.Empty(service.Save(s => s with { Mode = WorkerMode.RemoteOnly, Profile = "Custom", CustomRenditions = [TranscodeProfiles.Rendition(1080, 6000), TranscodeProfiles.Rendition(360)] }));
        Assert.Equal(1, service.Current.Version);
        var (snapshot, version) = service.Snapshot();
        Assert.Equal(1, version);
        Assert.Contains("6000", snapshot);

        var again = new TranscodeSettingsService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DataDirectory"] = directory }).Build());
        Assert.Equal(WorkerMode.RemoteOnly, again.Current.Mode);
        Assert.Equal([1080, 360], TranscodeProfiles.Resolve(again.Current).Renditions.Select(r => r.Height));
    }

    [Fact]
    public void CorruptFileFallsBackToDefaultsInsteadOfBlockingConversion()
    {
        var (service, directory) = Create();
        File.WriteAllText(Path.Combine(directory, "transcode-settings.json"), "{ not json");
        Assert.Equal(WorkerMode.Local, service.Current.Mode);
        File.WriteAllText(Path.Combine(directory, "transcode-settings.json"), """{"Mode":"Local","UploadParallelism":500}""");
        Assert.Equal(4, new TranscodeSettingsService(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DataDirectory"] = directory }).Build()).Current.UploadParallelism);
    }

    [Fact]
    public void DeploymentLimitCanOnlyLowerTheGlobalTimeout()
    {
        var (service, _) = Create(new() { ["Workers:JobTimeoutMinutes"] = "60" });
        Assert.Equal(60, service.EffectiveJobTimeoutMinutes());
        service.Save(s => s with { JobTimeoutMinutes = 30 });
        Assert.Equal(30, service.EffectiveJobTimeoutMinutes());
        Assert.Equal(180, Create().Service.EffectiveJobTimeoutMinutes());
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static TranscodeJob Job(string id, TranscodeJobState state, string type = "hls", int ageMinutes = 1, int runSeconds = 0) =>
        new(id.PadRight(32, '0'), "v", "o", "a/b.mp4", "e", "local", Now.AddMinutes(-ageMinutes), State: state, JobType: type,
            StartedUtc: Now.AddMinutes(-ageMinutes), CompletedUtc: runSeconds > 0 ? Now.AddMinutes(-ageMinutes).AddSeconds(runSeconds) : null);
    private static WorkerRecord Worker(bool local, int heartbeatSecondsAgo, bool revoked = false) =>
        new("w" + local, "n", Now, SecretHash: "x", Platform: "linux-x64", LastHeartbeatUtc: Now.AddSeconds(-heartbeatSecondsAgo), IsLocal: local, Revoked: revoked);

    [Fact]
    public void StatisticsContainOnlyMeasuredValues()
    {
        var empty = TranscodeStatistics.From([], [], Now);
        Assert.Null(empty.OldestQueuedAge);
        Assert.Empty(empty.AverageRuntimeByType);

        var stats = TranscodeStatistics.From([Job("a", TranscodeJobState.Completed, runSeconds: 100), Job("b", TranscodeJobState.Completed, runSeconds: 200),
            Job("c", TranscodeJobState.Queued, ageMinutes: 7), Job("d", TranscodeJobState.Failed)], [Worker(true, 10), Worker(false, 600)], Now);
        Assert.Equal(150, stats.AverageRuntimeByType["hls"].TotalSeconds);
        Assert.Equal((1, 1, 2, 7), (stats.Queued, stats.Failed, stats.Completed, (int)stats.OldestQueuedAge!.Value.TotalMinutes));
        Assert.Equal((1, 2), (stats.WorkersOnline, stats.WorkersTotal));
    }

    [Fact]
    public void DiagnosticsNameTheLikelyCause()
    {
        var local = new TranscodeSettings();
        Assert.Contains("ausgeschaltet", TranscodeDiagnostics.Hints(false, local, [], [], Now)[0]);
        Assert.Contains("lokaler Worker", TranscodeDiagnostics.Hints(true, local, [], [Worker(false, 5)], Now)[0]);
        Assert.Contains("Keine Auffälligkeiten", TranscodeDiagnostics.Hints(true, local, [], [Worker(true, 5)], Now)[0]);
        Assert.Contains(TranscodeDiagnostics.Hints(true, local with { Paused = true }, [], [Worker(true, 5)], Now), x => x.Contains("angehalten"));
        Assert.Contains(TranscodeDiagnostics.Hints(true, local, [Job("q", TranscodeJobState.Queued, ageMinutes: 30)], [Worker(true, 5)], Now), x => x.Contains("10 Minuten"));
    }

    [Fact]
    public async Task AdminCanCancelAndRetryButNotTouchFinishedJobs()
    {
        var queue = new TranscodeJobQueue(new MemoryDocumentStore<TranscodeJob>(), TimeProvider.System);
        var job = await queue.EnqueueAsync("v", "o", "a.mp4", "1", "local");
        var claimed = (await queue.ClaimAsync("w", "local"))!;
        Assert.Equal(TranscodeJobState.Cancelled, (await queue.CancelAsync(job.JobId))!.State);
        // Der Worker verliert die Lease und erfährt das beim nächsten Fortschrittsaufruf.
        Assert.Null(await queue.ReportAsync(job.JobId, "w", claimed.FencingToken, "hls", 10));
        Assert.Null(await queue.RetryAsync("0".PadRight(32, '0')));
        var retried = (await queue.RetryAsync(job.JobId))!;
        Assert.Equal((TranscodeJobState.Queued, 0), (retried.State, retried.Attempt));
        Assert.Null(await queue.RetryAsync(job.JobId));
        var again = (await queue.ClaimAsync("w", "local"))!;
        Assert.True(again.FencingToken > claimed.FencingToken);
        await queue.CompleteAsync(job.JobId, "w", again.FencingToken);
        Assert.Null(await queue.CancelAsync(job.JobId));
    }

    [Fact]
    public async Task ReprocessCreatesANewJobForTheSameSource()
    {
        var queue = new TranscodeJobQueue(new MemoryDocumentStore<TranscodeJob>(), TimeProvider.System);
        var first = await queue.EnqueueAsync("v", "o", "a.mp4", "1", "local");
        var second = await queue.EnqueueAsync("v", "o", "a.mp4", "1", "local", reprocess: "n1");
        Assert.NotEqual(first.JobId, second.JobId);
        Assert.Equal(second.JobId, (await queue.EnqueueAsync("v", "o", "a.mp4", "1", "local", reprocess: "n1")).JobId);
    }
}
