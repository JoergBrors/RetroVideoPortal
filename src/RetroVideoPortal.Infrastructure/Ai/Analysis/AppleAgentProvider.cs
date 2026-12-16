using System.Text.Json;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Infrastructure.Ai.Analysis;

public sealed record AgentImage(string FrameId, double TimestampSeconds, string Jpeg);
public sealed record AgentRequest(string Id, string Prompt, IReadOnlyList<AgentImage> Images, int MaxOutputTokens);
public sealed record AgentBatch(string BatchId, string WorkerId, DateTimeOffset? LeaseExpiresUtc, IReadOnlyList<AgentRequest> Requests);
public sealed record AgentResult(string RequestId, string? Text, string Error = "");

/// <summary>
/// Lokale Warteschlange für den macOS-Agenten: er holt Aufträge selbst ab (keine eingehenden Ports). Er meldet sich mit
/// einer Worker-Identität an und gilt als verfügbar, wenn sein Heartbeat die Plattform <c>apple-ai</c> meldet.
/// </summary>
public sealed class AppleAgentProvider(IAnalysisFiles files, WorkerRegistry registry, TimeProvider time) : IVideoAiProvider
{
    public const string Platform = "apple-ai";
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(15);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _online;

    public string ProviderId => "apple";
    public string DisplayName => "Apple Intelligence (macOS-Agent)";
    /// <summary>Stand der letzten <see cref="RefreshAsync"/>.</summary>
    public bool IsConfigured => _online;
    public AiProviderTarget Target => new("apple-on-device", "", "lokal", false, true, "Local", 0);

    public async Task RefreshAsync(CancellationToken ct) => _online = (await registry.ListAsync(ct)).Any(w =>
        w.Platform == Platform && !w.Revoked && w.Enabled && w.LastHeartbeatUtc > time.GetUtcNow().AddMinutes(-2) && w.Encoders.Contains("foundation-models", StringComparison.Ordinal));

    public Task<AiProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct) => Task.FromResult(new AiProviderCapabilities(
        false, true, false, true, true, true, false, false, false, false, 4, 8_000_000, 4096, 1000, ["image/jpeg"], ["apple-on-device"]));

    public async Task<AiProviderHealth> CheckHealthAsync(CancellationToken ct)
    {
        await RefreshAsync(ct);
        return new(_online, _online ? "Agent verbunden (eingeschränkter Modus: Apple Vision + Textmodell)." : "Kein geeigneter Agent verbunden.", time.GetUtcNow());
    }

    private static string Queue(string batchId) => $"agent/{batchId}.json";
    private static string Done(string batchId) => $"agent-results/{batchId}.json";

    public async Task<AiBatchReference> SubmitAsync(IReadOnlyList<AiRequest> requests, CancellationToken ct)
    {
        var id = "apple-" + Guid.NewGuid().ToString("N");
        var batch = new AgentBatch(id, "", null, requests.Select(r => new AgentRequest(r.Id, r.Prompt,
            r.Images.Select(i => new AgentImage(i.FrameId, i.TimestampSeconds, Convert.ToBase64String(i.Jpeg))).ToArray(), r.MaxOutputTokens)).ToArray());
        await files.WriteAsync(Queue(id), JsonSerializer.Serialize(batch), ct);
        return new(id);
    }

    /// <summary>Vergibt den nächsten freien Stapel an genau einen Agenten.</summary>
    public async Task<AgentBatch?> ClaimAsync(string workerId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var name in await files.ListAsync("agent/", ct))
            {
                if (await files.ReadAsync(name, ct) is not { } json) continue;
                var batch = JsonSerializer.Deserialize<AgentBatch>(json)!;
                if (batch.WorkerId.Length > 0 && batch.LeaseExpiresUtc > time.GetUtcNow()) continue;
                batch = batch with { WorkerId = workerId, LeaseExpiresUtc = time.GetUtcNow() + Lease };
                await files.WriteAsync(name, JsonSerializer.Serialize(batch), ct);
                return batch;
            }
            return null;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> CompleteAsync(string workerId, string batchId, IReadOnlyList<AgentResult> results, CancellationToken ct)
    {
        if (batchId.Length != 38 || !batchId.StartsWith("apple-", StringComparison.Ordinal) || !batchId[6..].All(Uri.IsHexDigit)) return false;
        await _gate.WaitAsync(ct);
        try
        {
            if (await files.ReadAsync(Queue(batchId), ct) is not { } json || JsonSerializer.Deserialize<AgentBatch>(json)!.WorkerId != workerId) return false;
            var responses = results.Take(200).Select(r => new AiResponse(r.RequestId,
                r.Text is { Length: <= 200_000 } ? r.Text : null, 0, 0, r.Error.Length > 100 ? r.Error[..100] : r.Error)).ToArray();
            await files.WriteAsync(Done(batchId), JsonSerializer.Serialize(responses), ct);
            // Die Bilder des Stapels werden nicht länger gebraucht.
            await files.DeleteAsync(Queue(batchId), ct);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task<AiBatchStatus> GetStatusAsync(AiBatchReference batch, CancellationToken ct)
    {
        if (await files.ReadAsync(Done(batch.BatchId), ct) is { } done) return new(AiBatchState.Completed, JsonSerializer.Deserialize<AiResponse[]>(done)!);
        return new(await files.ReadAsync(Queue(batch.BatchId), ct) is null ? AiBatchState.Failed : AiBatchState.Running, []);
    }

    public Task CancelAsync(AiBatchReference batch, CancellationToken ct) => files.DeleteAsync(Queue(batch.BatchId), ct);

    public async Task CleanupAsync(AiBatchReference batch, CancellationToken ct)
    {
        await files.DeleteAsync(Queue(batch.BatchId), ct);
        await files.DeleteAsync(Done(batch.BatchId), ct);
    }
}
