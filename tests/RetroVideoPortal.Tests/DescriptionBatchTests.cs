using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RetroVideoPortal.Infrastructure.Ai;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class DescriptionBatchTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9];
    private const string VideoA = "0123456789abcdef0123456789abcdef";
    private const string VideoB = "fedcba9876543210fedcba9876543210";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "rvp-batch-" + Guid.NewGuid().ToString("N"));
    private readonly FakeOpenAi _api = new();

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    private sealed class FakeOpenAi : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Requests { get; } = [];
        public string Uploaded { get; private set; } = "";
        public string Status { get; set; } = "in_progress";
        public HttpStatusCode CreateStatus { get; set; } = HttpStatusCode.OK;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = OpenAiImageDescriptionProvider.BaseAddress };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(request.Method + " " + path);
            if (request.Method == HttpMethod.Delete) return Json("{}");
            if (path == "/v1/files") { Uploaded = await request.Content!.ReadAsStringAsync(ct); return Json("{\"id\":\"file-in\"}"); }
            if (path == "/v1/batches") return Json("{\"id\":\"batch-1\"}", CreateStatus);
            if (path == "/v1/batches/batch-1") return Json("{\"status\":\"" + Status + "\",\"output_file_id\":\"file-out\",\"error_file_id\":null}");
            var line = JsonSerializer.Serialize(new
            {
                custom_id = VideoA,
                response = new { status_code = 200, body = new { choices = new[] { new { message = new { content = "Titel: Meer\nBeschreibung: Ein Strand." } } } } }
            });
            return Json(line + "\n");
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private DescriptionBatchService Create(int maxQueued = 20) => new(_api,
        Options.Create(new AiDescriptionSettings { Enabled = true, Provider = "OpenAI", ApiKey = "test-key", Model = "gpt-5.6-luna", BatchMaxQueuedPerUser = maxQueued }),
        _directory, NullLogger<DescriptionBatchService>.Instance);

    [Fact]
    public async Task BundlesJobsSubmitsOnceAndCollectsResults()
    {
        var service = Create();
        await service.EnqueueAsync("owner", VideoA, [Jpeg, Jpeg], true, default);
        await service.EnqueueAsync("owner", VideoB, [Jpeg], true, default);
        await service.RunOnceAsync(default);

        Assert.Equal(1, _api.Requests.Count(r => r == "POST /v1/batches"));
        Assert.Contains("\"custom_id\":\"" + VideoA, _api.Uploaded);
        Assert.Contains("\"custom_id\":\"" + VideoB, _api.Uploaded);
        Assert.Contains("\"store\":false", _api.Uploaded);
        Assert.Contains("/v1/chat/completions", _api.Uploaded);
        Assert.DoesNotContain(Convert.ToBase64String(Jpeg), File.ReadAllText(Path.Combine(_directory, VideoA + ".json")));

        // Laufender Auftrag wird nicht ersetzt.
        Assert.Equal("Submitted", (await service.EnqueueAsync("owner", VideoA, [Jpeg], true, default)).Status);

        _api.Status = "completed";
        await service.RunOnceAsync(default);
        var jobs = (await service.ListAsync("owner", default)).ToDictionary(j => j.VideoId);
        Assert.Equal(("Completed", "Meer", "Ein Strand."), (jobs[VideoA].Status, jobs[VideoA].Title, jobs[VideoA].Description));
        Assert.Equal("Failed", jobs[VideoB].Status);
        Assert.Contains("DELETE /v1/files/file-in", _api.Requests);
        Assert.Contains("DELETE /v1/files/file-out", _api.Requests);
        Assert.Empty(await service.ListAsync("someone-else", default));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "Queued")]
    [InlineData(HttpStatusCode.BadRequest, "Failed")]
    [InlineData(HttpStatusCode.InternalServerError, "Failed")]
    public async Task RetriesOnlyWhenNothingCanHaveBeenBilled(HttpStatusCode status, string expected)
    {
        _api.CreateStatus = status;
        var service = Create();
        await service.EnqueueAsync("owner", VideoA, [Jpeg], true, default);
        await service.RunOnceAsync(default);
        Assert.Equal(expected, (await service.ListAsync("owner", default)).Single().Status);
    }

    [Fact]
    public async Task RequiresConsentValidIdAndRespectsQueueLimit()
    {
        var service = Create(maxQueued: 1);
        await Assert.ThrowsAsync<AiDescriptionConsentException>(() => service.EnqueueAsync("owner", VideoA, [Jpeg], false, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.EnqueueAsync("owner", "../x", [Jpeg], true, default));
        await service.EnqueueAsync("owner", VideoA, [Jpeg], true, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.EnqueueAsync("owner", VideoB, [Jpeg], true, default));
        await service.RemoveAsync("intruder", VideoA, default);
        Assert.Single(await service.ListAsync("owner", default));
        await service.RemoveAsync("owner", VideoA, default);
        Assert.Empty(await service.ListAsync("owner", default));
        Assert.Empty(_api.Requests);
    }
}
