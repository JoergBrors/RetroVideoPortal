using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Ai.Analysis;

public sealed record AiImage(string FrameId, double TimestampSeconds, byte[] Jpeg);

/// <summary>Eine Modellanfrage. <see cref="Id"/> ordnet die Antwort dem Auftrag zu.</summary>
public sealed record AiRequest(string Id, string Prompt, IReadOnlyList<AiImage> Images, int MaxOutputTokens);

public sealed record AiProviderCapabilities(bool SupportsImageInput, bool SupportsBatchProcessing, bool SupportsStructuredOutput,
    bool SupportsLocalProcessing, bool SupportsOfflineProcessing, bool SupportsCancellation, bool SupportsUsageReporting,
    bool SupportsTokenEstimation, bool SupportsModelDiscovery, bool SupportsRegionalProcessing,
    int MaximumImagesPerRequest, long MaximumRequestBytes, int MaximumContextTokens, int MaximumOutputTokens,
    IReadOnlyList<string> SupportedImageFormats, IReadOnlyList<string> AvailableModels);

public sealed record AiProviderHealth(bool Healthy, string Message, DateTimeOffset CheckedUtc);

/// <summary>Modell, Deployment und Region getrennt; <paramref name="ImageTokens"/> ist eine vorsichtige Annahme für die Schätzung.</summary>
public sealed record AiProviderTarget(string Model, string Deployment, string Region, bool IsEuRegion, bool IsLocal, string ExecutionMode, int ImageTokens);

public enum AiBatchState { Running, Completed, Failed, Expired, Cancelled }

public sealed record AiResponse(string RequestId, string? Text, long InputTokens, long OutputTokens, string Error = "");

public sealed record AiBatchReference(string BatchId, string Files = "");

public sealed record AiBatchStatus(AiBatchState State, IReadOnlyList<AiResponse> Responses, string Files = "");

/// <summary>Abgelehnt, bevor etwas verarbeitet wurde: erneutes Senden ist ohne Doppelkosten möglich.</summary>
public sealed class AiNotSubmittedException(string message, TimeSpan? retryAfter = null, bool permanent = false) : Exception(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool Permanent { get; } = permanent;
}

/// <summary>Reiner Transport. Auswahl, Budget, Datenschutz und Stufen liegen im Scheduler.</summary>
public interface IVideoAiProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    bool IsConfigured { get; }
    AiProviderTarget Target { get; }
    Task<AiProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct);
    /// <summary>Kostenfrei: nur Metadatenabfragen, nie eine Modellanfrage.</summary>
    Task<AiProviderHealth> CheckHealthAsync(CancellationToken ct);
    Task<AiBatchReference> SubmitAsync(IReadOnlyList<AiRequest> requests, CancellationToken ct);
    Task<AiBatchStatus> GetStatusAsync(AiBatchReference batch, CancellationToken ct);
    Task CancelAsync(AiBatchReference batch, CancellationToken ct);
    /// <summary>Löschanforderung für Dateien beim Anbieter; garantiert keine sofortige Löschung aller Kopien.</summary>
    Task CleanupAsync(AiBatchReference batch, CancellationToken ct);
}

/// <summary>Für Tests und kostenfreie Benchmarks: antwortet sofort und deterministisch, sendet nichts.</summary>
public sealed class MockAiProvider(bool configured = true, bool local = true, bool eu = false, string id = "mock") : IVideoAiProvider
{
    private readonly Dictionary<string, AiBatchStatus> _batches = [];
    public int Submissions { get; private set; }
    public Func<AiRequest, string>? Respond { get; set; }
    public Exception? FailSubmit { get; set; }

    public string ProviderId => id;
    public string DisplayName => "Mock (sendet nichts)";
    public bool IsConfigured => configured;
    public AiProviderTarget Target => new("mock-1", "", eu ? "EU" : "lokal", eu, local, "Batch", 300);

    public Task<AiProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct) => Task.FromResult(new AiProviderCapabilities(
        true, true, true, local, local, true, true, true, false, eu, 16, 10_000_000, 100_000, 4000, ["image/jpeg"], ["mock-1"]));
    public Task<AiProviderHealth> CheckHealthAsync(CancellationToken ct) => Task.FromResult(new AiProviderHealth(true, "Mock bereit", DateTimeOffset.UtcNow));

    public Task<AiBatchReference> SubmitAsync(IReadOnlyList<AiRequest> requests, CancellationToken ct)
    {
        if (FailSubmit is { } failure) throw failure;
        var batchId = $"mock-{++Submissions}";
        _batches[batchId] = new(AiBatchState.Completed, requests.Select(r => new AiResponse(r.Id, Respond?.Invoke(r) ?? Answer(r), 1000, 200)).ToArray());
        return Task.FromResult(new AiBatchReference(batchId));
    }

    private static string Answer(AiRequest request)
    {
        var frames = request.Images.Select(i => i.FrameId).Take(1).ToArray();
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            suggestedTitle = "Testbild", shortDescription = "Synthetische Analyse.", longDescription = "Ergebnis des Mock-Anbieters.",
            keywords = new[] { "test" }, scenes = new[] { new { startSeconds = 0, endSeconds = 1, description = "Testszene", evidenceFrameIds = frames } }
        });
    }

    public Task<AiBatchStatus> GetStatusAsync(AiBatchReference batch, CancellationToken ct) =>
        Task.FromResult(_batches.GetValueOrDefault(batch.BatchId) ?? new(AiBatchState.Failed, []));
    public Task CancelAsync(AiBatchReference batch, CancellationToken ct) { _batches.Remove(batch.BatchId); return Task.CompletedTask; }
    public Task CleanupAsync(AiBatchReference batch, CancellationToken ct) => Task.CompletedTask;
}
