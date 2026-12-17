using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Configuration;

namespace RetroVideoPortal.Infrastructure.Ai.Analysis;

internal static class ProviderHttp
{
    /// <summary>Fehlertexte der Anbieter werden nie weitergereicht: sie können Teile der Anfrage enthalten.</summary>
    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Anbieter antwortet mit {(int)response.StatusCode}.", null, response.StatusCode);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return document.RootElement.Clone();
    }

    /// <summary>429 und klare 4xx: nichts angelegt. Alles andere bleibt unklar und wird nicht wiederholt.</summary>
    public static void ThrowIfRejected(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        if (status == 429)
            throw new AiNotSubmittedException("Anbieter begrenzt Anfragen (429).",
                response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow));
        if (status is >= 400 and < 500 and not 408 and not 409)
            throw new AiNotSubmittedException($"Anbieter hat abgelehnt ({status}).", permanent: true);
    }

    public static string? Text(JsonElement element, params string[] path)
    {
        foreach (var name in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return null;
        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    public static long Number(JsonElement element, params string[] path)
    {
        foreach (var name in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return 0;
        return element.ValueKind == JsonValueKind.Number ? element.GetInt64() : element.ValueKind == JsonValueKind.String && long.TryParse(element.GetString(), out var n) ? n : 0;
    }
}

/// <summary>
/// Files- und Batches-API im OpenAI-Format, genutzt von OpenAI und Azure OpenAI (v1). Ziel-Host ist bei OpenAI fest,
/// bei Azure auf Azure-Domains beschränkt, damit Schlüssel und Bilder nicht an fremde Hosts gehen.
/// </summary>
public class OpenAiBatchProvider(HttpClient http, IConfiguration configuration) : IVideoAiProvider
{
    protected IConfiguration Configuration => configuration;
    protected HttpClient Http => http;
    public virtual string ProviderId => "openai";
    public virtual string DisplayName => "OpenAI";
    protected virtual string? ApiKey => First("AiProviders:OpenAI:ApiKey", "AiDescription:ApiKey");
    protected virtual Uri? BaseUri => new("https://api.openai.com/v1/");
    protected virtual string ModelInRequest => Target.Model;
    protected virtual string BatchEndpoint => "/v1/chat/completions";
    public virtual bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
    public virtual AiProviderTarget Target => new(First("AiProviders:OpenAI:Model") ?? "gpt-6-luna", "", "global", false, false, "Batch", 1000);

    protected string? First(params string[] keys) => keys.Select(k => configuration[k]).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    protected virtual Task AuthorizeAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new("Bearer", ApiKey);
        return Task.CompletedTask;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        var baseUri = BaseUri ?? throw new AiNotSubmittedException("Endpoint fehlt oder ist nicht zulässig.", permanent: true);
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path)) { Content = content };
        await AuthorizeAsync(request, ct);
        return await http.SendAsync(request, ct);
    }

    public Task<AiProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct) => Task.FromResult(new AiProviderCapabilities(
        true, true, true, false, false, true, true, true, ProviderId == "openai", ProviderId != "openai",
        32, 50L * 1024 * 1024, 128_000, 4000, ["image/jpeg"], [Target.Model]));

    public async Task<AiProviderHealth> CheckHealthAsync(CancellationToken ct)
    {
        if (!IsConfigured) return new(false, "Nicht konfiguriert (Schlüssel/Endpoint fehlt).", DateTimeOffset.UtcNow);
        try
        {
            using var response = await SendAsync(HttpMethod.Get, "models", null, ct);
            return new(response.IsSuccessStatusCode, response.IsSuccessStatusCode ? "Erreichbar und angemeldet." : $"Antwort {(int)response.StatusCode}.", DateTimeOffset.UtcNow);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or AiNotSubmittedException or Azure.Identity.AuthenticationFailedException)
        { return new(false, e.GetType().Name, DateTimeOffset.UtcNow); }
    }

    public string RequestLine(AiRequest request)
    {
        var content = new List<object> { new { type = "text", text = request.Prompt } };
        foreach (var image in request.Images)
        {
            content.Add(new { type = "text", text = $"Bild {image.FrameId} bei {image.TimestampSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s:" });
            content.Add(new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(image.Jpeg), detail = "low" } });
        }
        var body = new Dictionary<string, object?>
        {
            ["model"] = ModelInRequest,
            ["messages"] = new[] { new { role = "user", content } },
            ["max_completion_tokens"] = request.MaxOutputTokens,
            ["response_format"] = new { type = "json_object" },
            ["store"] = false
        };
        return JsonSerializer.Serialize(new { custom_id = request.Id, method = "POST", url = "/v1/chat/completions", body });
    }

    public async Task<AiBatchReference> SubmitAsync(IReadOnlyList<AiRequest> requests, CancellationToken ct)
    {
        var jsonl = new MemoryStream();
        foreach (var request in requests) jsonl.Write(Encoding.UTF8.GetBytes(RequestLine(request) + "\n"));
        jsonl.Position = 0;
        using var form = new MultipartFormDataContent { { new StringContent("batch"), "purpose" }, { new StreamContent(jsonl), "file", "analysis.jsonl" } };
        string fileId;
        try
        {
            using var upload = await SendAsync(HttpMethod.Post, "files", form, ct);
            ProviderHttp.ThrowIfRejected(upload);
            fileId = (await ProviderHttp.ReadAsync(upload, ct)).GetProperty("id").GetString()!;
        }
        // Vor dem Anlegen des Batches wird nichts berechnet.
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException) { throw new AiNotSubmittedException("Upload fehlgeschlagen."); }

        try
        {
            using var create = await SendAsync(HttpMethod.Post, "batches", JsonContent.Create(new { input_file_id = fileId, endpoint = BatchEndpoint, completion_window = "24h" }), ct);
            ProviderHttp.ThrowIfRejected(create);
            return new((await ProviderHttp.ReadAsync(create, ct)).GetProperty("id").GetString()!, fileId);
        }
        catch (AiNotSubmittedException) { await DeleteFileAsync(fileId, ct); throw; }
    }

    public async Task<AiBatchStatus> GetStatusAsync(AiBatchReference batch, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "batches/" + Uri.EscapeDataString(batch.BatchId), null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return new(AiBatchState.Failed, []);
        var root = await ProviderHttp.ReadAsync(response, ct);
        var state = ProviderHttp.Text(root, "status") switch
        {
            "completed" => AiBatchState.Completed, "failed" => AiBatchState.Failed, "expired" => AiBatchState.Expired,
            "cancelled" => AiBatchState.Cancelled, _ => AiBatchState.Running
        };
        if (state == AiBatchState.Running) return new(state, []);
        var files = new List<string> { batch.Files };
        var responses = new List<AiResponse>();
        foreach (var name in new[] { "output_file_id", "error_file_id" })
        {
            if (ProviderHttp.Text(root, name) is not { Length: > 0 } id) continue;
            files.Add(id);
            using var content = await SendAsync(HttpMethod.Get, $"files/{Uri.EscapeDataString(id)}/content", null, ct);
            content.EnsureSuccessStatusCode();
            responses.AddRange(ParseResults(await content.Content.ReadAsStringAsync(ct)));
        }
        return new(state, responses, string.Join(',', files.Where(f => f.Length > 0).SelectMany(f => f.Split(',')).Distinct()));
    }

    public static IEnumerable<AiResponse> ParseResults(string jsonl)
    {
        foreach (var line in jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            JsonElement root;
            try { using var document = JsonDocument.Parse(line); root = document.RootElement.Clone(); }
            catch (JsonException) { continue; }
            if (ProviderHttp.Text(root, "custom_id") is not { } id) continue;
            var ok = ProviderHttp.Number(root, "response", "status_code") == 200;
            string? text = null;
            if (ok && root.GetProperty("response").TryGetProperty("body", out var body) && body.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
                text = ProviderHttp.Text(choices[0], "message", "content");
            yield return new(id, text, ProviderHttp.Number(root, "response", "body", "usage", "prompt_tokens"),
                ProviderHttp.Number(root, "response", "body", "usage", "completion_tokens"), text is null ? "RequestFailed" : "");
        }
    }

    public async Task CancelAsync(AiBatchReference batch, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Post, $"batches/{Uri.EscapeDataString(batch.BatchId)}/cancel", null, ct);
    }

    public async Task CleanupAsync(AiBatchReference batch, CancellationToken ct)
    {
        foreach (var file in batch.Files.Split(',', StringSplitOptions.RemoveEmptyEntries)) await DeleteFileAsync(file, ct);
    }

    private async Task DeleteFileAsync(string id, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, "files/" + Uri.EscapeDataString(id), null, ct);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
            throw new HttpRequestException("Datei beim Anbieter nicht gelöscht.", null, response.StatusCode);
    }
}

public sealed class AzureFoundryBatchProvider(HttpClient http, IConfiguration configuration, Func<TokenCredential> credential) : OpenAiBatchProvider(http, configuration)
{
    public override string ProviderId => "azure";
    public override string DisplayName => "Azure AI Foundry";
    protected override string? ApiKey => First("AiProviders:Azure:ApiKey");
    private bool UseEntra => Configuration.GetValue("AiProviders:Azure:UseEntra", false);
    private string? Deployment => First("AiProviders:Azure:Deployment");
    protected override string ModelInRequest => Deployment ?? "";
    protected override string BatchEndpoint => "/chat/completions";

    protected override Uri? BaseUri =>
        Uri.TryCreate(First("AiProviders:Azure:Endpoint"), UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        new[] { ".openai.azure.com", ".services.ai.azure.com", ".cognitiveservices.azure.com" }.Any(s => uri.Host.EndsWith(s, StringComparison.OrdinalIgnoreCase))
            ? new Uri(uri, "/openai/v1/") : null;

    public override bool IsConfigured => BaseUri is not null && Deployment is not null && (UseEntra || !string.IsNullOrWhiteSpace(ApiKey));

    /// <summary>EU gilt nur bei ausdrücklich konfiguriertem Data-Zone-Deployment in der EU; nie automatisch Global.</summary>
    public override AiProviderTarget Target
    {
        get
        {
            var type = First("AiProviders:Azure:DeploymentType") ?? "GlobalBatch";
            var zone = First("AiProviders:Azure:DataZone") ?? "";
            var eu = type.Equals("DataZoneBatch", StringComparison.OrdinalIgnoreCase) && zone.Equals("EU", StringComparison.OrdinalIgnoreCase);
            return new(First("AiProviders:Azure:Model") ?? "unbekannt", Deployment ?? "", eu ? "DataZone EU" : type, eu, false, "Batch", 1000);
        }
    }

    protected override async Task AuthorizeAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!UseEntra) { request.Headers.Add("api-key", ApiKey); return; }
        var token = await credential().GetTokenAsync(new TokenRequestContext(["https://ai.azure.com/.default"]), ct);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
    }
}

/// <summary>
/// xAI Grok Batch API (api.x.ai/v1): Batch anlegen, Anfragen einzeln hinzufügen, Status und Ergebnisse abfragen.
/// Fester Ziel-Host; Fehlertexte des Anbieters werden nicht weitergereicht. Das Bildformat (image_url im Chat-Format)
/// ist in der xAI-Dokumentation für Batches nicht ausdrücklich belegt und wird beim ersten Lauf geprüft.
/// </summary>
public sealed class XaiBatchProvider(HttpClient http, IConfiguration configuration) : IVideoAiProvider
{
    private static readonly Uri Base = new("https://api.x.ai/v1/");
    public string ProviderId => "xai";
    public string DisplayName => "xAI Grok";
    private string? Key => configuration["AiProviders:Xai:ApiKey"]?.Trim();
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Key);
    public AiProviderTarget Target => new(configuration["AiProviders:Xai:Model"] is { Length: > 0 } m ? m : "grok-4.7", "", "US", false, false, "Batch", 1100);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(Base, path)) { Content = content };
        request.Headers.Authorization = new("Bearer", Key);
        return await http.SendAsync(request, ct);
    }

    // 25 MB je Anfrage laut Dokumentation: 16 Bilder bleiben deutlich darunter.
    public Task<AiProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct) => Task.FromResult(new AiProviderCapabilities(
        true, true, true, false, false, true, true, true, false, false, 16, 20L * 1024 * 1024, 500_000, 8000, ["image/jpeg"], [Target.Model]));

    public async Task<AiProviderHealth> CheckHealthAsync(CancellationToken ct)
    {
        if (!IsConfigured) return new(false, "Nicht konfiguriert (Schlüssel fehlt).", DateTimeOffset.UtcNow);
        try
        {
            using var response = await SendAsync(HttpMethod.Get, "models", null, ct);
            return new(response.IsSuccessStatusCode, response.IsSuccessStatusCode ? "Erreichbar und angemeldet." : $"Antwort {(int)response.StatusCode}.", DateTimeOffset.UtcNow);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return new(false, e.GetType().Name, DateTimeOffset.UtcNow); }
    }

    public static object RequestBody(AiRequest request, string model)
    {
        var content = new List<object> { new { type = "text", text = request.Prompt } };
        foreach (var image in request.Images)
        {
            content.Add(new { type = "text", text = $"Bild {image.FrameId} bei {image.TimestampSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s:" });
            content.Add(new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(image.Jpeg) } });
        }
        return new { chat_get_completion = new Dictionary<string, object>
        {
            ["model"] = model, ["messages"] = new[] { new { role = "user", content } },
            ["max_completion_tokens"] = request.MaxOutputTokens, ["response_format"] = new { type = "json_object" }
        } };
    }

    public async Task<AiBatchReference> SubmitAsync(IReadOnlyList<AiRequest> requests, CancellationToken ct)
    {
        string id;
        try
        {
            using var create = await SendAsync(HttpMethod.Post, "batches", JsonContent.Create(new { name = "rvp-analysis" }), ct);
            ProviderHttp.ThrowIfRejected(create);
            id = (await ProviderHttp.ReadAsync(create, ct)).GetProperty("batch_id").GetString()!;
        }
        // Ein leerer Batch kostet nichts.
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException) { throw new AiNotSubmittedException("Batch konnte nicht angelegt werden."); }

        var added = 0;
        try
        {
            foreach (var request in requests)
            {
                using var add = await SendAsync(HttpMethod.Post, $"batches/{Uri.EscapeDataString(id)}/requests",
                    JsonContent.Create(new { batch_requests = new[] { new { batch_request_id = request.Id, batch_request = RequestBody(request, Target.Model) } } }), ct);
                ProviderHttp.ThrowIfRejected(add);
                add.EnsureSuccessStatusCode();
                added++;
            }
        }
        catch (Exception e) when (e is AiNotSubmittedException or HttpRequestException)
        {
            // Teilweise angelegt: abbrechen, damit nichts halb verarbeitet wird; erst dann ist ein neuer Versuch sicher.
            try { await CancelAsync(new(id), CancellationToken.None); } catch (Exception c) when (c is HttpRequestException or TaskCanceledException) { }
            throw e as AiNotSubmittedException ?? new AiNotSubmittedException("Anfragen konnten nicht hinzugefügt werden.");
        }
        return new(id, "n:" + added);
    }

    public async Task<AiBatchStatus> GetStatusAsync(AiBatchReference batch, CancellationToken ct)
    {
        var path = "batches/" + Uri.EscapeDataString(batch.BatchId);
        using var response = await SendAsync(HttpMethod.Get, path, null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return new(AiBatchState.Failed, []);
        var root = await ProviderHttp.ReadAsync(response, ct);
        long Count(string name) => ProviderHttp.Number(root, "state", name);
        var expected = batch.Files.Split(',').FirstOrDefault(f => f.StartsWith("n:", StringComparison.Ordinal)) is { } n && long.TryParse(n[2..], out var e) ? e : 0;
        if (Count("num_pending") > 0 || Count("num_requests") == 0 || Count("num_requests") < expected) return new(AiBatchState.Running, []);

        var responses = new List<AiResponse>();
        string? token = null;
        do
        {
            using var page = await SendAsync(HttpMethod.Get, $"{path}/results?limit=1000" + (token is null ? "" : "&pagination_token=" + Uri.EscapeDataString(token)), null, ct);
            var body = await ProviderHttp.ReadAsync(page, ct);
            if (body.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
                foreach (var item in results.EnumerateArray()) responses.Add(Parse(item));
            token = ProviderHttp.Text(body, "pagination_token") is { Length: > 0 } t ? t : null;
        } while (token is not null);

        var state = responses.Any(r => r.Text is { Length: > 0 }) ? AiBatchState.Completed
            : Count("num_cancelled") > 0 && Count("num_success") == 0 ? AiBatchState.Cancelled : AiBatchState.Completed;
        return new(state, responses);
    }

    private static AiResponse Parse(JsonElement item)
    {
        var id = ProviderHttp.Text(item, "batch_request_id") ?? "";
        var result = item.TryGetProperty("batch_result", out var r) ? r : default;
        var completion = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("response", out var resp) && resp.TryGetProperty("chat_get_completion", out var c) ? c : default;
        string? text = null;
        string finish = "";
        if (completion.ValueKind == JsonValueKind.Object && completion.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            text = ProviderHttp.Text(choices[0], "message", "content");
            finish = ProviderHttp.Text(choices[0], "finish_reason") ?? "";
        }
        // Annahme (nicht belegt): Denk-Tokens stehen getrennt und werden wie Ausgabe abgerechnet.
        var output = ProviderHttp.Number(completion, "usage", "completion_tokens") + ProviderHttp.Number(completion, "usage", "completion_tokens_details", "reasoning_tokens");
        var error = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("error", out _) ? "Anbieter meldet einen Fehler" : "";
        return new(id, text, ProviderHttp.Number(completion, "usage", "prompt_tokens"), output,
            string.IsNullOrEmpty(text) ? "RequestFailed: " + (error.Length > 0 ? error : finish.Length > 0 ? "finishReason " + finish : "keine Antwort") : "");
    }

    public async Task CancelAsync(AiBatchReference batch, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Post, $"batches/{Uri.EscapeDataString(batch.BatchId)}:cancel", null, ct);
    }

    /// <summary>Die Dokumentation nennt keine Löschfunktion für Batches; es gibt nichts zu bereinigen.</summary>
    public Task CleanupAsync(AiBatchReference batch, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Gemini Batch API (v1beta): Inline bis 15 MB, sonst JSONL über die File API.</summary>
public sealed class GeminiBatchProvider(HttpClient http, IConfiguration configuration) : IVideoAiProvider
{
    private const string Host = "https://generativelanguage.googleapis.com";
    private const int InlineLimit = 15 * 1024 * 1024;
    public string ProviderId => "gemini";
    public string DisplayName => "Google Gemini";
    private string? Key => configuration["AiProviders:Gemini:ApiKey"]?.Trim();
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Key);
    public AiProviderTarget Target => new(configuration["AiProviders:Gemini:Model"] is { Length: > 0 } m ? m : "gemini-3.1-flash-lite", "", "global", false, false, "Batch", 1100);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content, CancellationToken ct, params (string, string)[] headers)
    {
        using var request = new HttpRequestMessage(method, url.StartsWith("https://", StringComparison.Ordinal) ? url : Host + url) { Content = content };
        request.Headers.Add("x-goog-api-key", Key);
        foreach (var (name, value) in headers) request.Headers.Add(name, value);
        return await http.SendAsync(request, ct);
    }

    public Task<AiProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct) => Task.FromResult(new AiProviderCapabilities(
        true, true, true, false, false, true, true, true, true, false, 32, 2L * 1024 * 1024 * 1024, 1_000_000, 8000, ["image/jpeg"], [Target.Model]));

    public async Task<AiProviderHealth> CheckHealthAsync(CancellationToken ct)
    {
        if (!IsConfigured) return new(false, "Nicht konfiguriert (Schlüssel fehlt).", DateTimeOffset.UtcNow);
        try
        {
            using var response = await SendAsync(HttpMethod.Get, "/v1beta/models/" + Uri.EscapeDataString(Target.Model), null, ct);
            return new(response.IsSuccessStatusCode, response.IsSuccessStatusCode ? "Erreichbar, Modell vorhanden." : $"Antwort {(int)response.StatusCode}.", DateTimeOffset.UtcNow);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return new(false, e.GetType().Name, DateTimeOffset.UtcNow); }
    }

    public static object RequestBody(AiRequest request)
    {
        var parts = new List<object> { new { text = request.Prompt } };
        foreach (var image in request.Images)
        {
            parts.Add(new { text = $"Bild {image.FrameId} bei {image.TimestampSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s:" });
            parts.Add(new { inline_data = new { mime_type = "image/jpeg", data = Convert.ToBase64String(image.Jpeg) } });
        }
        // Keine Tools, kein Grounding.
        return new { contents = new[] { new { parts } }, generation_config = new { response_mime_type = "application/json", max_output_tokens = request.MaxOutputTokens } };
    }

    public async Task<AiBatchReference> SubmitAsync(IReadOnlyList<AiRequest> requests, CancellationToken ct)
    {
        var file = "";
        object input;
        if (requests.Sum(r => r.Images.Sum(i => (long)i.Jpeg.Length) * 4 / 3 + r.Prompt.Length) <= InlineLimit)
            input = new { requests = new { requests = requests.Select(r => new { request = RequestBody(r), metadata = new { key = r.Id } }).ToArray() } };
        else
        {
            file = await UploadAsync(string.Concat(requests.Select(r => JsonSerializer.Serialize(new { key = r.Id, request = RequestBody(r) }) + "\n")), ct);
            input = new { file_name = file };
        }
        using var create = await SendAsync(HttpMethod.Post, $"/v1beta/models/{Uri.EscapeDataString(Target.Model)}:batchGenerateContent",
            JsonContent.Create(new { batch = new { display_name = "rvp-analysis", input_config = input } }), ct);
        ProviderHttp.ThrowIfRejected(create);
        // Die Reihenfolge der Anfragen dient als Rückfall, falls Antworten keinen Schlüssel tragen.
        return new((await ProviderHttp.ReadAsync(create, ct)).GetProperty("name").GetString()!,
            string.Join(',', new[] { file }.Concat(requests.Select(r => "key:" + r.Id)).Where(x => x.Length > 0)));
    }

    private async Task<string> UploadAsync(string jsonl, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(jsonl);
        try
        {
            using var start = await SendAsync(HttpMethod.Post, "/upload/v1beta/files", JsonContent.Create(new { file = new { display_name = "rvp-analysis" } }), ct,
                ("X-Goog-Upload-Protocol", "resumable"), ("X-Goog-Upload-Command", "start"),
                ("X-Goog-Upload-Header-Content-Length", bytes.Length.ToString()), ("X-Goog-Upload-Header-Content-Type", "application/jsonl"));
            ProviderHttp.ThrowIfRejected(start);
            var url = start.Headers.TryGetValues("x-goog-upload-url", out var values) ? values.First() : "";
            if (!url.StartsWith(Host + "/", StringComparison.Ordinal)) throw new AiNotSubmittedException("Unerwartete Upload-Adresse.");
            using var upload = await SendAsync(HttpMethod.Post, url, new ByteArrayContent(bytes), ct, ("X-Goog-Upload-Offset", "0"), ("X-Goog-Upload-Command", "upload, finalize"));
            ProviderHttp.ThrowIfRejected(upload);
            return (await ProviderHttp.ReadAsync(upload, ct)).GetProperty("file").GetProperty("name").GetString()!;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException) { throw new AiNotSubmittedException("Upload fehlgeschlagen."); }
    }

    public async Task<AiBatchStatus> GetStatusAsync(AiBatchReference batch, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/v1beta/" + batch.BatchId, null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return new(AiBatchState.Failed, []);
        var root = await ProviderHttp.ReadAsync(response, ct);
        var state = (ProviderHttp.Text(root, "metadata", "state") ?? ProviderHttp.Text(root, "state") ?? "") switch
        {
            var s when s.EndsWith("SUCCEEDED", StringComparison.Ordinal) => AiBatchState.Completed,
            var s when s.EndsWith("FAILED", StringComparison.Ordinal) => AiBatchState.Failed,
            var s when s.EndsWith("CANCELLED", StringComparison.Ordinal) => AiBatchState.Cancelled,
            var s when s.EndsWith("EXPIRED", StringComparison.Ordinal) => AiBatchState.Expired,
            _ => AiBatchState.Running
        };
        if (state != AiBatchState.Completed) return new(state, []);
        var keys = batch.Files.Split(',').Where(x => x.StartsWith("key:", StringComparison.Ordinal)).Select(x => x[4..]).ToArray();
        var container = root.TryGetProperty("response", out var r) ? r : root.TryGetProperty("dest", out var d) ? d : default;
        var responses = new List<AiResponse>();
        var resultFile = ProviderHttp.Text(container, "responsesFile") ?? ProviderHttp.Text(container, "fileName");
        if (resultFile is not null)
        {
            using var download = await SendAsync(HttpMethod.Get, $"/download/v1beta/{resultFile}:download?alt=media", null, ct);
            download.EnsureSuccessStatusCode();
            var lines = (await download.Content.ReadAsStringAsync(ct)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var line in lines)
            {
                using var document = JsonDocument.Parse(line);
                var item = document.RootElement;
                if (ProviderHttp.Text(item, "key") is { } key)
                    responses.Add(Parse(key, item.TryGetProperty("response", out var inner) ? inner : item, item));
            }
        }
        else if (container.ValueKind == JsonValueKind.Object && container.TryGetProperty("inlinedResponses", out var inlined))
        {
            if (inlined.ValueKind == JsonValueKind.Object && inlined.TryGetProperty("inlinedResponses", out var nested)) inlined = nested;
            var index = 0;
            foreach (var item in inlined.EnumerateArray())
            {
                var key = ProviderHttp.Text(item, "metadata", "key") ?? (index < keys.Length ? keys[index] : null);
                index++;
                if (key is not null) responses.Add(Parse(key, item.TryGetProperty("response", out var inner) ? inner : default, item));
            }
        }
        return new(state, responses);
    }

    private static AiResponse Parse(string key, JsonElement response, JsonElement item = default)
    {
        string? text = null;
        if (response.ValueKind == JsonValueKind.Object && response.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0 &&
            candidates[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            text = string.Concat(parts.EnumerateArray().Select(p => ProviderHttp.Text(p, "text")));
        return new(key, text, ProviderHttp.Number(response, "usageMetadata", "promptTokenCount"),
            ProviderHttp.Number(response, "usageMetadata", "candidatesTokenCount") + ProviderHttp.Number(response, "usageMetadata", "thoughtsTokenCount"),
            string.IsNullOrEmpty(text) ? "RequestFailed: " + Reason(response, item) : "");
    }

    /// <summary>Kurzer Grund einer leeren Antwort aus Fehlerobjekt, Blockierung oder Abbruchgrund (nur feste Felder, kein Modelltext).</summary>
    private static string Reason(JsonElement response, JsonElement item)
    {
        var parts = new List<string>();
        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            parts.Add($"error {ProviderHttp.Number(error, "code")} {(ProviderHttp.Text(error, "message") is { } m ? m[..Math.Min(150, m.Length)] : "")}".Trim());
        if (ProviderHttp.Text(response, "promptFeedback", "blockReason") is { } block) parts.Add("blockReason " + block);
        if (response.ValueKind == JsonValueKind.Object && response.TryGetProperty("candidates", out var c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() > 0
            && ProviderHttp.Text(c[0], "finishReason") is { } finish) parts.Add("finishReason " + finish);
        return parts.Count > 0 ? string.Join(", ", parts) : "keine Kandidaten";
    }

    public async Task CancelAsync(AiBatchReference batch, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Post, $"/v1beta/{batch.BatchId}:cancel", null, ct);
    }

    public async Task CleanupAsync(AiBatchReference batch, CancellationToken ct)
    {
        foreach (var file in batch.Files.Split(',').Where(x => x.StartsWith("files/", StringComparison.Ordinal)))
        {
            using var response = await SendAsync(HttpMethod.Delete, "/v1beta/" + file, null, ct);
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
                throw new HttpRequestException("Datei beim Anbieter nicht gelöscht.", null, response.StatusCode);
        }
    }
}
