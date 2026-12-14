using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RetroVideoPortal.Infrastructure.Ai;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class ImageDescriptionTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9];

    private sealed class FakeProvider(params string[] replies) : IImageDescriptionProvider
    {
        public List<(string Prompt, bool HasImage)> Calls { get; } = [];
        public Task<string> GenerateAsync(string prompt, byte[]? jpeg, CancellationToken ct)
        {
            Calls.Add((prompt, jpeg is not null));
            return Task.FromResult(replies[Math.Min(Calls.Count - 1, replies.Length - 1)]);
        }
    }

    private static ImageDescriptionService Create(IImageDescriptionProvider provider, Action<AiDescriptionSettings>? configure = null)
    {
        var settings = new AiDescriptionSettings { Enabled = true, MaxImages = 3 };
        configure?.Invoke(settings);
        return new ImageDescriptionService(provider, Options.Create(settings), NullLogger<ImageDescriptionService>.Instance);
    }

    [Fact]
    public async Task CaptionsEachImageThenSummarizesWithoutImages()
    {
        var provider = new FakeProvider("Ein Strand.", "Ein Hund am Strand.", "Titel: Tag am Meer\nBeschreibung: Ein Hund läuft am Strand. Die Sonne scheint.");
        var result = await Create(provider).DescribeAsync([Jpeg, Jpeg], default);

        Assert.Equal(3, provider.Calls.Count);
        Assert.True(provider.Calls[0].HasImage);
        Assert.True(provider.Calls[1].HasImage);
        Assert.False(provider.Calls[2].HasImage);
        Assert.Contains("1. Ein Strand.", provider.Calls[2].Prompt);
        Assert.Equal("Tag am Meer", result.Title);
        Assert.Equal("Ein Hund läuft am Strand. Die Sonne scheint.", result.Description);
        Assert.Equal("AiSuggestion", result.Source);
        Assert.False(result.Verified);
        Assert.Equal(2, result.ImageCount);
    }

    [Fact]
    public async Task DisabledOrNonLocalEndpointIsRefusedBeforeAnyCall()
    {
        var provider = new FakeProvider("x");
        await Assert.ThrowsAsync<AiDescriptionDisabledException>(() => Create(provider, s => s.Enabled = false).DescribeAsync([Jpeg], default));
        await Assert.ThrowsAsync<AiDescriptionDisabledException>(() => Create(provider, s => s.Endpoint = "https://api.example.com").DescribeAsync([Jpeg], default));
        Assert.Empty(provider.Calls);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434", true)]
    [InlineData("http://localhost:11434", true)]
    [InlineData("http://[::1]:11434", true)]
    [InlineData("http://ollama:11434", true)]
    [InlineData("https://api.example.com", false)]
    [InlineData("http://10.0.0.5:11434", false)]
    [InlineData("ftp://localhost", false)]
    [InlineData("not a url", false)]
    public void EndpointMustBeAnAllowedLocalHost(string endpoint, bool allowed)
        => Assert.Equal(allowed, new AiDescriptionSettings { Endpoint = endpoint }.IsEndpointAllowed());

    [Fact]
    public async Task RejectsTooManyOrInvalidImages()
    {
        var provider = new FakeProvider("x");
        var service = Create(provider);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DescribeAsync([], default));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DescribeAsync([Jpeg, Jpeg, Jpeg, Jpeg], default));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DescribeAsync([[0x89, 0x50, 0x4E, 0x47, 0, 0]], default));
        Assert.Empty(provider.Calls);
    }

    [Theory]
    [InlineData("Titel: A\nBeschreibung: B", "A", "B")]
    [InlineData("  titel :  Kurz  \r\nbeschreibung: Erster Satz.\nZweiter Satz.", "Kurz", "Erster Satz.\nZweiter Satz.")]
    [InlineData("Nur ein freier Text.", "", "Nur ein freier Text.")]
    public void ParsesTitleAndDescriptionLeniently(string text, string title, string description)
        => Assert.Equal((title, description), ImageDescriptionService.Parse(text));

    [Fact]
    public void ParsedValuesAreBoundedAndFreeOfControlCharacters()
    {
        var (title, description) = ImageDescriptionService.Parse("Titel: " + new string('T', 500) + "\nBeschreibung: a\u0007b" + new string('x', 5000));
        Assert.Equal(120, title.Length);
        Assert.True(description.Length <= 2000);
        Assert.DoesNotContain('\u0007', description);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request);
    }

    [Fact]
    public async Task OllamaProviderSendsNonStreamingRequestAndReadsResponse()
    {
        string? path = null, body = null;
        var handler = new StubHandler(async request =>
        {
            path = request.RequestUri!.AbsolutePath; body = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"response\":\"Hallo\",\"done\":true}", Encoding.UTF8, "application/json") };
        });
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:11434/") };
        var provider = new OllamaImageDescriptionProvider(http, Options.Create(new AiDescriptionSettings { Model = "moondream" }));

        Assert.Equal("Hallo", await provider.GenerateAsync("Beschreibe", Jpeg, default));
        Assert.Equal("/api/generate", path);
        using var json = JsonDocument.Parse(body!);
        Assert.Equal("moondream", json.RootElement.GetProperty("model").GetString());
        Assert.False(json.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal(Convert.ToBase64String(Jpeg), json.RootElement.GetProperty("images")[0].GetString());

        await provider.GenerateAsync("Nur Text", null, default);
        using var textOnly = JsonDocument.Parse(body!);
        Assert.False(textOnly.RootElement.TryGetProperty("images", out _));
    }

    [Fact]
    public async Task OllamaProviderSurfacesServerErrors()
    {
        var http = new HttpClient(new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))))
        { BaseAddress = new Uri("http://127.0.0.1:11434/") };
        var provider = new OllamaImageDescriptionProvider(http, Options.Create(new AiDescriptionSettings()));
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GenerateAsync("x", null, default));
    }
}
