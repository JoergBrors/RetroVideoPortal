using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;
using RetroVideoPortal.Web;
using Xunit;

namespace RetroVideoPortal.Tests;

/// <summary>Worker-API über echtes HTTP auf einem zufälligen Loopback-Port mit Speicher im Arbeitsspeicher.</summary>
public sealed class WorkerApiTests
{
    private sealed record Host(WebApplication App, HttpClient Http, WorkerRegistry Registry, TranscodeJobQueue Queue) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() { Http.Dispose(); await App.DisposeAsync(); }
    }

    private static async Task<Host> StartAsync(string mode, bool allowHttp = true, bool transferEndpoint = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["Workers:Mode"] = mode;
        if (transferEndpoint) builder.Configuration["Workers:TransferEndpoint"] = "https://blob.example.org";
        builder.Configuration["DataDirectory"] = Directory.CreateTempSubdirectory("api-test-").FullName;
        builder.Services.AddRateLimiter(o => o.AddPolicy("general-api", _ => RateLimitPartition.GetNoLimiter("test")));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IDocumentStore<TranscodeJob>, MemoryDocumentStore<TranscodeJob>>();
        builder.Services.AddSingleton<IDocumentStore<WorkerRecord>, MemoryDocumentStore<WorkerRecord>>();
        builder.Services.AddSingleton<WorkerRegistry>();
        builder.Services.AddSingleton<TranscodeSettingsService>();
        builder.Services.AddSingleton<TranscodeJobQueue>();
        var app = builder.Build();
        app.UseRateLimiter();
        app.MapWorkerApi(allowHttp);
        await app.StartAsync();
        return new(app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) },
            app.Services.GetRequiredService<WorkerRegistry>(), app.Services.GetRequiredService<TranscodeJobQueue>());
    }

    private static async Task SignInAsync(Host host, bool isLocal)
    {
        var ticket = await host.Registry.CreateAsync("test", TimeSpan.FromMinutes(5), isLocal: isLocal);
        var response = await host.Http.PostAsJsonAsync("/api/workers/v1/register", new { ticket.WorkerId, ticket.Code });
        var credential = (await response.Content.ReadFromJsonAsync<WorkerCredential>())!;
        host.Http.DefaultRequestHeaders.Add("X-Worker-Id", credential.WorkerId);
        host.Http.DefaultRequestHeaders.Add("X-Worker-Key", credential.Secret);
    }

    private static Task<HttpResponseMessage> ClaimAsync(Host host) => host.Http.PostAsync("/api/workers/v1/jobs/claim", null);

    [Fact]
    public async Task HoldingWorkerRunsJobToCompletion()
    {
        await using var host = await StartAsync("Local");
        await SignInAsync(host, isLocal: true);
        var queued = await host.Queue.EnqueueAsync("video", "owner", "video/version-001.mp4", "etag", "local");

        var claim = await (await ClaimAsync(host)).Content.ReadFromJsonAsync<JsonElement>();
        var token = claim.GetProperty("fencingToken").GetInt64();
        var path = $"/api/workers/v1/jobs/{queued.JobId}";

        var instructions = await host.Http.GetStringAsync($"{path}/instructions?fencingToken={token}");
        Assert.Contains("video/version-001.mp4", instructions);
        Assert.DoesNotContain("owner", instructions);
        foreach (var step in new[] { "start", "renew", "complete" })
            Assert.Equal(HttpStatusCode.OK, (await host.Http.PostAsJsonAsync($"{path}/{step}", new { fencingToken = token })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await host.Http.PostAsJsonAsync($"{path}/renew", new { fencingToken = token })).StatusCode);
    }

    [Fact]
    public async Task StaleTokenGetsNoInstructions()
    {
        await using var host = await StartAsync("Local");
        await SignInAsync(host, isLocal: true);
        var queued = await host.Queue.EnqueueAsync("video", "owner", "blob", "etag", "local");
        await ClaimAsync(host);
        var response = await host.Http.GetAsync($"/api/workers/v1/jobs/{queued.JobId}/instructions?fencingToken=99");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("Local", true, HttpStatusCode.OK)]
    [InlineData("Local", false, HttpStatusCode.NoContent)]
    [InlineData("Hybrid", false, HttpStatusCode.OK)]
    [InlineData("RemoteOnly", true, HttpStatusCode.NoContent)]
    [InlineData("unknown", false, HttpStatusCode.NoContent)]
    public async Task ModeDecidesWhoMayClaim(string mode, bool isLocal, HttpStatusCode expected)
    {
        await using var host = await StartAsync(mode);
        await SignInAsync(host, isLocal);
        await host.Queue.EnqueueAsync("video", "owner", "blob", "etag", "local");
        Assert.Equal(expected, (await ClaimAsync(host)).StatusCode);
    }

    [Fact]
    public async Task PausedQueueHandsOutNothingAndConfigurationIsServed()
    {
        await using var host = await StartAsync("Local");
        await SignInAsync(host, isLocal: true);
        await host.Queue.EnqueueAsync("video", "owner", "blob", "etag", "local");
        var settings = host.App.Services.GetRequiredService<TranscodeSettingsService>();
        Assert.Empty(settings.Save(s => s with { Paused = true, UploadParallelism = 2 }));
        Assert.Equal(HttpStatusCode.NoContent, (await ClaimAsync(host)).StatusCode);

        var configuration = await host.Http.GetFromJsonAsync<JsonElement>("/api/workers/v1/configuration");
        Assert.True(configuration.GetProperty("paused").GetBoolean());
        Assert.Equal(2, configuration.GetProperty("uploadParallelism").GetInt32());
        Assert.False(configuration.TryGetProperty("secretHash", out _));

        // Ohne Neustart wieder freigegeben.
        Assert.Empty(settings.Save(s => s with { Paused = false }));
        Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(host)).StatusCode);
    }

    [Fact]
    public async Task ExternalWorkerGetsNoJobsWithoutReachableTransferEndpoint()
    {
        await using var host = await StartAsync("Hybrid", transferEndpoint: false);
        await host.Queue.EnqueueAsync("video", "owner", "blob", "etag", "local");
        await SignInAsync(host, isLocal: false);
        Assert.Equal(HttpStatusCode.NoContent, (await ClaimAsync(host)).StatusCode);
    }

    [Fact]
    public async Task WorkerCanUnregisterItselfAndLosesAccess()
    {
        await using var host = await StartAsync("Local");
        await SignInAsync(host, isLocal: true);
        Assert.Equal(HttpStatusCode.OK, (await host.Http.PostAsync("/api/workers/v1/benchmark", JsonContent.Create(new { score = 3.5 }))).StatusCode);
        Assert.Equal(3.5, (await host.Registry.ListAsync()).Single().BenchmarkScore);
        Assert.Equal(HttpStatusCode.OK, (await host.Http.PostAsync("/api/workers/v1/unregister", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ClaimAsync(host)).StatusCode);
    }

    [Fact]
    public async Task MissingCredentialsAreRejected()
    {
        await using var host = await StartAsync("Local");
        Assert.Equal(HttpStatusCode.Unauthorized, (await ClaimAsync(host)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Http.GetAsync("/api/workers/v1/configuration")).StatusCode);
    }

    [Fact]
    public async Task PlainHttpIsRefusedOutsideDevelopment()
    {
        await using var host = await StartAsync("Local", allowHttp: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await ClaimAsync(host)).StatusCode);
    }

    [Fact]
    public async Task HeartbeatStoresSanitizedMetrics()
    {
        await using var host = await StartAsync("Hybrid");
        await SignInAsync(host, isLocal: false);
        var response = await host.Http.PostAsJsonAsync("/api/workers/v1/heartbeat", new
        {
            platform = "linux-x64", version = "1", encoders = "libx264",
            metrics = new { cores = 8, cpuPercent = 250.0, memoryTotalMb = 16000, memoryAvailableMb = -5, diskFreeGb = 120, activeJobs = 1, maxJobs = 2, uptimeSeconds = 90, cacheMb = (double?)null }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var metrics = (await host.Registry.ListAsync()).Single().Metrics!;
        Assert.Equal(100, metrics.CpuPercent);   // unplausible Werte werden begrenzt
        Assert.Null(metrics.MemoryAvailableMb);  // negativ gilt als nicht gemessen
        Assert.Equal(120, metrics.DiskFreeGb);
        Assert.Null(metrics.CacheMb);
        Assert.NotNull(metrics.SampledUtc);
    }
}
