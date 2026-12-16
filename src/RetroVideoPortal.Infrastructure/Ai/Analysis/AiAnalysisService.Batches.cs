using System.Text.Json;
using System.Text.Json.Serialization;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Ai.Analysis;

public enum AiBatchPhase { Submitting, Submitted, ResultsReceived, Applied, Rejected, Uncertain }

public sealed record AiBatchItem(string JobId, string VideoVersionId, int Stage, IReadOnlyList<string> RequestIds);

/// <summary>Protokoll eines Stapels: welche Aufträge darin sind und unter welcher ID er beim Anbieter liegt.</summary>
public sealed record AiBatch(string Key, string ProviderId, string Model, string Deployment, DateTimeOffset CreatedUtc,
    IReadOnlyList<AiBatchItem> Items, AiBatchPhase State = AiBatchPhase.Submitting, string ProviderBatchId = "", string ProviderFiles = "",
    DateTimeOffset? LastCheckedUtc = null, DateTimeOffset? CompletedUtc = null, string ProviderState = "");

public sealed partial class AiAnalysisService
{
    private static readonly JsonSerializerOptions BatchJson = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static string BatchFile(string key) => $"batches/{key}.json";
    /// <summary>Antworten des Anbieters, gesichert bevor sie einsortiert werden.</summary>
    private static string ResponseFile(string key) => $"batch-results/{key}.json";
    private static bool IsKey(string key) => key.Length is > 0 and <= 60 && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public async Task<IReadOnlyList<AiBatch>> BatchesAsync(CancellationToken ct)
    {
        var batches = new List<AiBatch>();
        foreach (var name in (await files.ListAsync("batches/", ct)).OrderDescending(StringComparer.Ordinal).Take(200))
            if (await files.ReadAsync(name, ct) is { } json) batches.Add(JsonSerializer.Deserialize<AiBatch>(json, BatchJson)!);
        return batches;
    }

    /// <summary>Protokoll samt gesicherten Antworten als JSON.</summary>
    public async Task<string?> BatchExportAsync(string key, CancellationToken ct)
    {
        if (!IsKey(key) || await files.ReadAsync(BatchFile(key), ct) is not { } json) return null;
        var responses = await files.ReadAsync(ResponseFile(key), ct);
        return JsonSerializer.Serialize(new
        {
            batch = JsonSerializer.Deserialize<AiBatch>(json, BatchJson),
            responses = responses is null ? null : JsonSerializer.Deserialize<AiResponse[]>(responses, BatchJson)
        }, BatchJson);
    }

    private Task SaveBatchAsync(AiBatch batch, CancellationToken ct) => files.WriteAsync(BatchFile(batch.Key), JsonSerializer.Serialize(batch, BatchJson), ct);

    /// <summary>
    /// Wiederanlauf: Wurde die Anbieter-ID noch protokolliert, werden die Aufträge wieder angehängt; sonst bleibt unklar,
    /// ob gesendet wurde. Läuft unter der Tick-Sperre, ein „Submitting“ ist hier also immer ein Rest.
    /// </summary>
    private async Task ReconcileAsync(IReadOnlyList<AiAnalysisJob> all, CancellationToken ct)
    {
        var open = all.Where(j => j.State is AiJobState.Submitting or AiJobState.SubmissionUncertain).ToArray();
        if (open.Length == 0) return;
        var batches = await BatchesAsync(ct);
        foreach (var job in open)
        {
            var batch = batches.FirstOrDefault(b => b.Items.Any(i => i.JobId == job.JobId));
            if (batch is { ProviderBatchId.Length: > 0, State: AiBatchPhase.Submitted or AiBatchPhase.ResultsReceived } && Provider(batch.ProviderId) is { } provider)
                await AttachAsync(job.JobId, batch, provider, ct);
            else if (job.State == AiJobState.Submitting)
            {
                await UpdateAsync(job.JobId, j => j with { State = AiJobState.SubmissionUncertain, Error = "Übermittlung unterbrochen; unklar, ob der Anbieter angenommen hat." }, ct);
                if (batch is { State: AiBatchPhase.Submitting }) await SaveBatchAsync(batch with { State = AiBatchPhase.Uncertain }, ct);
            }
        }
    }

    private Task<AiAnalysisJob?> AttachAsync(string jobId, AiBatch batch, IVideoAiProvider provider, CancellationToken ct)
    {
        var item = batch.Items.First(i => i.JobId == jobId);
        return UpdateAsync(jobId, j => j with
        {
            State = provider.Target.IsLocal ? AiJobState.LocalProcessing : AiJobState.BatchSubmitted, BatchId = batch.ProviderBatchId,
            BatchFiles = batch.ProviderFiles, Requests = item.RequestIds.Count, NextAttemptUtc = Now, Error = ""
        }, ct);
    }

    /// <summary>Nach unklarer Übermittlung: die beim Anbieter nachgesehene Batch-ID zuordnen statt erneut zu senden.</summary>
    public async Task<string> LinkBatchAsync(string key, string providerBatchId, CancellationToken ct)
    {
        providerBatchId = providerBatchId?.Trim() ?? "";
        await _tick.WaitAsync(ct);
        try
        {
            if (!IsKey(key) || await files.ReadAsync(BatchFile(key), ct) is not { } json) return "Batch nicht gefunden.";
            var batch = JsonSerializer.Deserialize<AiBatch>(json, BatchJson)!;
            if (batch.State != AiBatchPhase.Uncertain || Provider(batch.ProviderId) is not { } provider) return "Dieser Batch ist nicht unklar.";
            var name = batch.ProviderId == "gemini" && providerBatchId.StartsWith("batches/", StringComparison.Ordinal) ? providerBatchId[8..] : providerBatchId;
            if (name.Length is 0 or > 200 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ||
                batch.ProviderId == "gemini" && !providerBatchId.StartsWith("batches/", StringComparison.Ordinal))
                return "Ungültige Batch-ID.";
            var ids = batch.Items.SelectMany(i => i.RequestIds).ToArray();
            var keys = batch.ProviderId == "gemini" ? string.Join(',', ids.Select(i => "key:" + i)) : "";
            AiBatchStatus status;
            try { status = await provider.GetStatusAsync(new(providerBatchId, keys), ct); }
            catch (Exception e) when (!ct.IsCancellationRequested) { return "Abfrage beim Anbieter fehlgeschlagen: " + e.GetType().Name; }
            if (status.State == AiBatchState.Failed && status.Responses.Count == 0) return "Beim Anbieter nicht gefunden oder fehlgeschlagen.";
            if (status.Responses.Count > 0 && !status.Responses.Any(r => ids.Contains(r.RequestId))) return "Dieser Stapel gehört zu anderen Aufträgen.";
            batch = batch with { State = AiBatchPhase.Submitted, ProviderBatchId = providerBatchId, ProviderFiles = keys };
            await SaveBatchAsync(batch, ct);
            var attached = 0;
            foreach (var item in batch.Items)
                if (await jobs.GetAsync(item.JobId, ct) is { Value.State: AiJobState.SubmissionUncertain })
                { await AttachAsync(item.JobId, batch, provider, ct); attached++; }
            return $"{attached} Aufträge wieder zugeordnet.";
        }
        finally { _tick.Release(); }
    }

    /// <summary>Entfernt die gesicherten Antworten eines verworfenen oder gelöschten Auftrags.</summary>
    private async Task ScrubResponsesAsync(string jobId, CancellationToken ct)
    {
        foreach (var batch in (await BatchesAsync(ct)).Where(b => b.Items.Any(i => i.JobId == jobId)))
        {
            if (await files.ReadAsync(ResponseFile(batch.Key), ct) is not { } json) continue;
            var rest = JsonSerializer.Deserialize<AiResponse[]>(json, BatchJson)!.Where(r => !r.RequestId.StartsWith(jobId + "-", StringComparison.Ordinal)).ToArray();
            if (rest.Length == 0) await files.DeleteAsync(ResponseFile(batch.Key), ct);
            else await files.WriteAsync(ResponseFile(batch.Key), JsonSerializer.Serialize(rest, BatchJson), ct);
        }
    }
}
