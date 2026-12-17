using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Infrastructure.Ai.Analysis;

public sealed record AiCostEstimate(decimal? Usd, long InputTokens, long OutputTokens, string Note);

/// <summary>
/// Anbieterunabhängiger Ablauf: Extraktion anstoßen, Anbieter wählen, Budget reservieren, gebündelt senden, Ergebnis prüfen,
/// aufräumen. Jeder Zustandswechsel läuft über ETag; eine unklare Übermittlung wird nie automatisch wiederholt.
/// </summary>
public sealed partial class AiAnalysisService(
    IDocumentStore<AiAnalysisJob> jobs, IDocumentStore<VideoAiState> states, IAnalysisFiles files, IPortalStore portal,
    TranscodeJobQueue queue, IEnumerable<IVideoAiProvider> providers, AiSettingsStore settings, AiPriceCatalog prices,
    AiBudget budget, TimeProvider time, ILogger<AiAnalysisService> logger)
{
    private readonly IVideoAiProvider[] _providers = providers.ToArray();
    private readonly SemaphoreSlim _tick = new(1, 1);

    public IReadOnlyList<IVideoAiProvider> Providers => _providers;
    public AiAnalysisSettings Settings => settings.Current;
    private DateTimeOffset Now => time.GetUtcNow();
    private IVideoAiProvider? Provider(string id) => _providers.FirstOrDefault(p => p.ProviderId == id);

    public async Task<IReadOnlyList<AiAnalysisJob>> ListAsync(CancellationToken ct) =>
        (await jobs.ListAsync(ct)).Select(x => x.Value).OrderByDescending(x => x.CreatedUtc).ToList();

    public async Task<VideoAiState> StateAsync(VideoVersion video, CancellationToken ct) =>
        (await states.GetAsync(video.Id, ct))?.Value ?? new VideoAiState(video.Id, video.OwnerId);

    private async Task SaveStateAsync(VideoAiState state, CancellationToken ct)
    {
        if (await states.GetAsync(state.VideoVersionId, ct) is not { } found) await states.AddAsync(state.VideoVersionId, state, ct);
        else if (!await states.TryUpdateAsync(state.VideoVersionId, state, found.ETag, ct)) throw new InvalidOperationException("Gleichzeitig geändert, bitte erneut versuchen.");
    }

    // ---------- Auswahl ----------

    /// <summary>Zulässige Anbieter in Reihenfolge der Strategie. Datenschutz und Freigaben gelten vor jeder Vorliebe.</summary>
    public IReadOnlyList<IVideoAiProvider> Candidates(PrivacyProfile privacy, string manualProvider = "")
    {
        var s = settings.Current;
        if (!s.Enabled || s.Strategy == ProviderStrategy.Disabled) return [];
        var enabled = _providers.Where(p => s.EnabledProviders.Contains(p.ProviderId)).ToList();
        bool Allowed(IVideoAiProvider p) => PrivacyRules.Allows(privacy, p.Target.IsLocal, p.Target.IsEuRegion, s.AllowCloudProcessing);
        IEnumerable<IVideoAiProvider> result = enabled.Where(p => p.IsConfigured && Allowed(p));
        if (manualProvider.Length > 0) return result.Where(p => p.ProviderId == manualProvider).ToList();
        int Rank(IVideoAiProvider p) => Array.IndexOf(s.QualityRanking, p.ProviderId) is var i and >= 0 ? i : int.MaxValue;
        result = s.Strategy switch
        {
            ProviderStrategy.LocalOnly => result.Where(p => p.Target.IsLocal),
            // Ist ein lokaler Anbieter vorgesehen, geht ohne ausdrückliche Freigabe nichts ersatzweise in die Cloud.
            ProviderStrategy.LocalFirst => !s.AllowCloudFallback && enabled.Any(p => p.Target.IsLocal)
                ? result.Where(p => p.Target.IsLocal) : result.OrderByDescending(p => p.Target.IsLocal).ThenBy(Rank),
            ProviderStrategy.LowestCost => result.OrderBy(p => p.Target.IsLocal ? 0m : Price(p) is { } x ? x.Cost(100_000, 2_000) : decimal.MaxValue),
            ProviderStrategy.GoogleOnly => result.Where(p => p.ProviderId == "gemini"),
            ProviderStrategy.OpenAIOnly => result.Where(p => p.ProviderId == "openai"),
            ProviderStrategy.AzureOnly => result.Where(p => p.ProviderId == "azure"),
            ProviderStrategy.XaiOnly => result.Where(p => p.ProviderId == "xai"),
            ProviderStrategy.AppleOnly => result.Where(p => p.ProviderId == "apple"),
            ProviderStrategy.Manual => [],
            _ => result.OrderBy(Rank)
        };
        return result.ToList();
    }

    private AiPrice? Price(IVideoAiProvider p) =>
        prices.Find(p.ProviderId, p.Target.Model, p.Target.ExecutionMode, DateOnly.FromDateTime(Now.UtcDateTime));

    /// <summary>Ausgabelimit je Anfrage: Einstellung als Untergrenze, wächst mit der Bildanzahl (Obergrenze 16000).</summary>
    private int OutputLimit(int frames) => Math.Min(16000, Math.Max(settings.Current.MaxOutputTokens, 1500 + frames * 60));

    public AiCostEstimate Estimate(IVideoAiProvider provider, int frames, int groupSize)
    {
        var groups = Math.Max(1, (int)Math.Ceiling(frames / (double)Math.Max(1, groupSize)));
        var max = OutputLimit(Math.Min(frames, Math.Max(1, groupSize)));
        long input = frames * (long)provider.Target.ImageTokens + groups * 700L + (groups > 1 ? 700 + groups * (long)max : 0);
        long output = (long)max * (groups + (groups > 1 ? 1 : 0));
        if (provider.Target.IsLocal) return new(0, input, output, "Lokale Verarbeitung ohne API-Kosten (Energie und Hardware nicht erfasst).");
        return Price(provider) is { } price
            ? new(price.Cost(input, output), input, output, $"Prognose aus Katalogpreis (geprüft {price.LastVerified:yyyy-MM-dd}) und angenommenen Bild-Tokens; keine Abrechnung.")
            : new(null, input, output, "Preis unbekannt.");
    }

    // ---------- Aktionen ----------

    public async Task<AiAnalysisJob> StartAsync(VideoVersion video, AnalysisProfile? profile, string manualProvider, bool again, CancellationToken ct)
    {
        var s = settings.Current;
        if (!s.Enabled) throw new InvalidOperationException("Die KI-Analyse ist nicht aktiviert.");
        var state = await StateAsync(video, ct);
        var provider = Candidates(state.Privacy, manualProvider).FirstOrDefault();
        var chosen = profile ?? s.Profile;
        var key = string.Join('\n', video.Id, provider?.ProviderId ?? manualProvider, provider?.Target.Model, provider?.Target.Deployment, chosen,
            FrameCounts.ExtractionVersion, AiPrompts.Version, s.Language, AiPrompts.SchemaVersion);
        var id = Id(key);
        if (await jobs.GetAsync(id, ct) is { } existing)
        {
            // Gleiche Eingaben werden nicht doppelt bezahlt; nur eine bewusste Neuanalyse nach Abschluss erzeugt eine neue.
            if (!again || !existing.Value.IsFinished) return existing.Value;
            id = Id(key + "\n" + Now.UtcTicks);
        }
        var job = new AiAnalysisJob(id, video.Id, video.OwnerId, video.BlobName, video.ETag, provider?.ProviderId ?? manualProvider,
            provider?.Target.Model ?? "", provider?.Target.Deployment ?? "", chosen, s.Language, state.Privacy, Now,
            provider is null ? AiJobState.WaitingForProvider : AiJobState.Pending);
        await jobs.AddAsync(id, job, ct);
        logger.LogInformation("AiAnalysis.Queued JobId {JobId} Provider {Provider} State {State}", id, job.ProviderId, job.State);
        return job;
    }

    private static string Id(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32].ToLowerInvariant();

    public async Task CancelAsync(string jobId, CancellationToken ct)
    {
        if (await jobs.GetAsync(jobId, ct) is not { } found || found.Value.IsFinished) return;
        var job = found.Value;
        // Bereits gesendete Daten werden berechnet: die Schätzung gilt dann vorsorglich als verbraucht.
        if (!await jobs.TryUpdateAsync(jobId, job with { State = AiJobState.Cancelled, CompletedUtc = Now, UpdatedUtc = Now }, found.ETag, ct)) return;
        await budget.SettleAsync(jobId, job.CreatedUtc, job.DataSent || job.Stage > 0 ? job.ReservedUsd : 0, ct);
        await CleanupFramesAsync(job, ct);
        if (job.BatchId.Length > 0 && Provider(job.ProviderId) is { } provider &&
            (await ListAsync(ct)).Where(x => x.BatchId == job.BatchId).All(x => x.State == AiJobState.Cancelled))
        {
            var reference = new AiBatchReference(job.BatchId, job.BatchFiles);
            await SafelyAsync(async () => { await provider.CancelAsync(reference, ct); await provider.CleanupAsync(reference, ct); }, "Cancel", jobId, ct);
        }
    }

    /// <summary>Nach unklarer Übermittlung: nur auf ausdrückliche Entscheidung erneut senden (mögliche Doppelkosten).</summary>
    public async Task<bool> ResubmitAsync(string jobId, CancellationToken ct)
    {
        if (await jobs.GetAsync(jobId, ct) is not { Value.State: AiJobState.SubmissionUncertain or AiJobState.Failed } found) return false;
        var old = found.Value;
        if (!await jobs.TryUpdateAsync(jobId, old with { State = AiJobState.Pending, BatchId = "", BatchFiles = "", Stage = 0, Attempt = 0, Error = "", CreatedUtc = Now, CompletedUtc = null, NextAttemptUtc = null, ExtractionJobId = "" }, found.ETag, ct)) return false;
        // Die erste Übermittlung kann berechnet worden sein: ihre Reservierung zählt als verbraucht.
        if (old.State == AiJobState.SubmissionUncertain) await budget.SettleAsync(jobId, old.CreatedUtc, old.ReservedUsd, ct);
        await SafelyAsync(() => DeleteWorkFilesAsync(old, ct), "DeleteFrames", jobId, ct);
        return true;
    }

    public async Task SetPrivacyAsync(VideoVersion video, PrivacyProfile privacy, CancellationToken ct)
    {
        await SaveStateAsync((await StateAsync(video, ct)) with { Privacy = privacy }, ct);
        foreach (var job in (await ListAsync(ct)).Where(j => j.VideoVersionId == video.Id && !j.IsFinished))
        {
            var target = Provider(job.ProviderId)?.Target;
            if (target is not null && !PrivacyRules.Allows(privacy, target.IsLocal, target.IsEuRegion, settings.Current.AllowCloudProcessing))
                await CancelAsync(job.JobId, ct);
            else if (await jobs.GetAsync(job.JobId, ct) is { } found) await jobs.TryUpdateAsync(job.JobId, found.Value with { Privacy = privacy }, found.ETag, ct);
        }
    }

    public async Task<VideoAnalysisResult?> ResultAsync(AiAnalysisJob job, CancellationToken ct) =>
        job.ResultBlob.Length > 0 && await files.ReadAsync(job.ResultBlob, ct) is { } json
            ? JsonSerializer.Deserialize<VideoAnalysisResult>(json, JsonSerializerOptions.Web) : null;

    /// <summary>Verständlicher Zwischenstand eines offenen Auftrags.</summary>
    public async Task<string> ProgressAsync(AiAnalysisJob job, CancellationToken ct)
    {
        static string Since(TimeSpan t) => t.TotalMinutes < 1 ? "unter 1 Minute" : $"{(int)t.TotalMinutes} Minuten";
        switch (job.State)
        {
            case AiJobState.Pending: return "Wird in den nächsten Sekunden gestartet.";
            case AiJobState.WaitingForProvider:
                return !settings.Current.Enabled ? "Die KI-Analyse ist abgeschaltet."
                    : "Kein zulässiger Anbieter: Aktivierung, Schlüssel, Cloud-Freigabe des Administrators und Datenschutzprofil prüfen.";
            case AiJobState.ExtractingFrames:
                var all = await queue.ListAsync(ct);
                if (all.FirstOrDefault(x => x.JobId == job.ExtractionJobId) is not { } extraction) return "Bildauftrag wird angelegt.";
                if (extraction.IsActive)
                    return $"Schritt 1 von 3: Einzelbilder werden erzeugt, {extraction.Progress} %" + (extraction.Detail.Length > 0 ? $" ({extraction.Detail})." : ".");
                if (extraction.State != TranscodeJobState.Queued) return "Schritt 1 von 3: Bilder werden übernommen.";
                var running = all.Where(x => x.IsActive).ToList();
                var ahead = all.Count(x => x.State == TranscodeJobState.Queued && x.JobId != extraction.JobId &&
                    x.JobType == "frames" && x.CreatedUtc < extraction.CreatedUtc);
                return "Schritt 1 von 3: wartet auf einen freien Worker." + (running.Count > 0
                    ? $" Laufend: {string.Join(", ", running.Select(x => $"{(x.JobType == "frames" ? "Bildextraktion" : "Videokonvertierung")} {x.Progress} %"))}." : " Derzeit läuft kein Auftrag – ist ein Worker ab Version 1.2.0 aktiv?")
                    + (ahead > 0 ? $" Davor in der Warteschlange: {ahead}." : "");
            case AiJobState.FramesReady:
                return $"Schritt 2 von 3: {job.FrameCount} Bilder liegen bereit. Cloudaufträge werden bis zu {settings.Current.CollectionIntervalSeconds} Sekunden gesammelt und dann gesendet.";
            case AiJobState.Submitting: return $"Schritt 2 von 3: {job.FrameCount} Bilder werden gesendet.";
            case AiJobState.BatchSubmitted:
            case AiJobState.LocalProcessing:
                return $"Schritt 3 von 3: {job.FrameCount} Bilder sind beim Anbieter, seit dem Start {Since(Now - job.CreatedUtc)}." +
                    (job.NextAttemptUtc > Now ? $" Nächste Abfrage in {(int)Math.Ceiling((job.NextAttemptUtc.Value - Now).TotalSeconds)} Sekunden." : "") +
                    (job.State == AiJobState.BatchSubmitted ? " Batch-Verarbeitung kann länger dauern." : "");
            default: return "";
        }
    }

    /// <summary>Übernahme nur auf Klick; vorhandene Beschreibungen ändert sonst nichts.</summary>
    public async Task AcceptAsync(VideoVersion video, string? description, string? shortDescription, IReadOnlyList<string>? keywords, CancellationToken ct)
    {
        if (description is not null) await portal.SetVideoDescriptionAsync(video.OwnerId, video.Id, ResultValidator.Clean(description, 2000), ct);
        if (shortDescription is null && keywords is null) return;
        var state = await StateAsync(video, ct);
        await SaveStateAsync(state with
        {
            AcceptedShortDescription = shortDescription is null ? state.AcceptedShortDescription : ResultValidator.Clean(shortDescription, 300),
            AcceptedKeywords = keywords is null ? state.AcceptedKeywords : keywords.Select(k => ResultValidator.Clean(k, 40)).Where(k => k.Length > 0).Take(30).ToArray()
        }, ct);
    }

    public async Task DiscardAsync(string jobId, CancellationToken ct)
    {
        if (await jobs.GetAsync(jobId, ct) is not { Value.IsFinished: true } found) return;
        await files.DeleteAsync($"results/{jobId}.json", ct);
        await ScrubResponsesAsync(jobId, ct);
        await jobs.DeleteAsync(jobId, ct);
    }

    public async Task RateAsync(string jobId, int rating, CancellationToken ct)
    {
        if (await jobs.GetAsync(jobId, ct) is { } found) await jobs.TryUpdateAsync(jobId, found.Value with { ManualRating = Math.Clamp(rating, 0, 5) }, found.ETag, ct);
    }

    public async Task DeleteForVideoAsync(string videoVersionId, CancellationToken ct)
    {
        foreach (var job in (await ListAsync(ct)).Where(j => j.VideoVersionId == videoVersionId))
        {
            await CancelAsync(job.JobId, ct);
            await CleanupFramesAsync(job, ct);
            await DiscardAsync(job.JobId, ct);
        }
        await states.DeleteAsync(videoVersionId, ct);
    }

    // ---------- Ablauf ----------

    private volatile bool _sendNow;

    /// <summary>Überspringt einmalig die Sammelzeit. Freigaben, Budget, Wiederholabstände und Batch-Grenze gelten weiter.</summary>
    public Task SendNowAsync(CancellationToken ct)
    {
        _sendNow = true;
        return TickAsync(ct);
    }

    public async Task TickAsync(CancellationToken ct)
    {
        await _tick.WaitAsync(ct);
        try
        {
            if (_providers.OfType<AppleAgentProvider>().FirstOrDefault() is { } apple) await apple.RefreshAsync(ct);
            var all = await ListAsync(ct);
            await ReconcileAsync(all, ct);
            all = await ListAsync(ct);
            if (all.All(j => j.IsFinished)) return;

            foreach (var job in all.Where(j => !j.IsFinished))
            {
                if (await portal.GetVideoByIdAsync(job.VideoVersionId, ct) is null) { await CancelAsync(job.JobId, ct); continue; }
                if (job.State != AiJobState.SubmissionUncertain && Now - job.CreatedUtc > TimeSpan.FromHours(settings.Current.MaxJobAgeHours))
                    await FinishAsync(job, AiJobState.Expired, "Höchstalter überschritten.", job.DataSent ? job.ReservedUsd : 0, ct);
            }
            // Abschalten stoppt neue Übermittlungen, holt aber Ergebnisse bereits gesendeter Daten noch ab.
            await CollectAsync(ct);
            if (!settings.Current.Enabled) return;
            foreach (var job in (await ListAsync(ct)).Where(j => !j.IsFinished && !j.DataSent)) await PrepareAsync(job, ct);
            await SubmitAsync(ct);
            _sendNow = false;
        }
        finally { _tick.Release(); }
    }

    /// <summary>Fragt den Stapel eines Auftrags sofort ab, höchstens alle 10 Sekunden.</summary>
    public async Task<string> CheckNowAsync(string jobId, CancellationToken ct)
    {
        if (await jobs.GetAsync(jobId, ct) is not { Value: { State: AiJobState.BatchSubmitted or AiJobState.LocalProcessing } job })
            return "Der Auftrag wartet derzeit auf keinen Anbieter.";
        if (Now - (job.UpdatedUtc ?? job.CreatedUtc) < TimeSpan.FromSeconds(10)) return "Gerade erst abgefragt, bitte kurz warten.";
        foreach (var other in (await ListAsync(ct)).Where(j => j.BatchId == job.BatchId && j.State == job.State))
            await UpdateAsync(other.JobId, j => j with { NextAttemptUtc = Now }, ct);
        await TickAsync(ct);
        return (await jobs.GetAsync(jobId, ct))?.Value.State == job.State ? "Abgefragt: Der Anbieter arbeitet noch." : "Abgefragt: Es gibt einen neuen Stand.";
    }

    private async Task<AiAnalysisJob?> UpdateAsync(string jobId, Func<AiAnalysisJob, AiAnalysisJob> change, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (await jobs.GetAsync(jobId, ct) is not { } found) return null;
            if (found.Value.State == AiJobState.Cancelled) return found.Value;
            var next = change(found.Value) with { UpdatedUtc = Now };
            if (await jobs.TryUpdateAsync(jobId, next, found.ETag, ct)) return next;
        }
        return null;
    }

    private async Task<TranscodeJob> ExtractionAsync(AiAnalysisJob job, CancellationToken ct)
    {
        var s = settings.Current;
        var plan = new FramePlan(job.Profile, s.MaxFrames, s.MaxImageDimension, s.JpegQuality, AllowFullDownload: s.AllowFullDownload,
            MaxSourceBytes: s.MaxSourceMegabytes * 1024L * 1024);
        var identity = _storageIdentity;
        return await queue.EnqueueAsync(job.VideoVersionId, job.OwnerId, job.SourceBlob, job.SourceETag, identity, ct,
            JsonSerializer.Serialize(plan), "frames", // Ein erneutes Senden braucht neue Bilder, die alten sind gelöscht.
            reprocess: $"{job.JobId}:{job.CreatedUtc.UtcTicks}");
    }

    private string _storageIdentity = "local";
    /// <summary>Setzt die Storage-Kennung, unter der Worker Aufträge abholen.</summary>
    public AiAnalysisService ForStorage(string identity) { _storageIdentity = identity; return this; }

    private async Task<FrameManifest?> ManifestAsync(TranscodeJob extraction, CancellationToken ct) =>
        await files.ReadFrameFileAsync(extraction, "manifest.json", ct) is { } bytes
            ? JsonSerializer.Deserialize<FrameManifest>(bytes, JsonSerializerOptions.Web) : null;

    private async Task PrepareAsync(AiAnalysisJob job, CancellationToken ct)
    {
        if (job.State == AiJobState.SubmissionUncertain) return;
        if (job.ProviderId.Length == 0 || job.Model.Length == 0)
        {
            // Noch nichts gesendet: Anbieter darf jetzt gewählt werden.
            if (Candidates(job.Privacy, job.ProviderId).FirstOrDefault() is not { } found) return;
            job = await UpdateAsync(job.JobId, j => j with { ProviderId = found.ProviderId, Model = found.Target.Model, Deployment = found.Target.Deployment, State = AiJobState.Pending }, ct) ?? job;
        }
        if (job.State is not (AiJobState.Pending or AiJobState.ExtractingFrames or AiJobState.WaitingForProvider)) return;
        var extraction = await ExtractionAsync(job, ct);
        if (job.ExtractionJobId != extraction.JobId) await UpdateAsync(job.JobId, j => j with { ExtractionJobId = extraction.JobId }, ct);
        if (extraction.State == TranscodeJobState.Failed)
        {
            await FinishAsync(job, AiJobState.Failed, extraction.LastError.Contains("ReadLimit", StringComparison.Ordinal)
                ? "Leselimit für die Quelle überschritten (Volldownload ist nicht freigegeben)." : "Bildextraktion fehlgeschlagen: " + extraction.LastError, 0, ct);
            return;
        }
        if (extraction.State == TranscodeJobState.Cancelled) { await FinishAsync(job, AiJobState.Cancelled, "Extraktion abgebrochen.", 0, ct); return; }
        if (extraction.State != TranscodeJobState.Completed || await ManifestAsync(extraction, ct) is not { } manifest)
        {
            if (job.State != AiJobState.ExtractingFrames) await UpdateAsync(job.JobId, j => j with { State = AiJobState.ExtractingFrames }, ct);
            return;
        }
        await UpdateAsync(job.JobId, j => j with
        {
            State = AiJobState.FramesReady, FrameCount = manifest.Frames.Count, VideoDurationSeconds = manifest.VideoDurationSeconds,
            Extraction = manifest.Metrics, Error = ""
        }, ct);
    }

    private async Task<(IReadOnlyList<AiRequest> Requests, decimal? Estimate)> BuildAsync(AiAnalysisJob job, IVideoAiProvider provider, CancellationToken ct)
    {
        var max = settings.Current.MaxOutputTokens;
        var capabilities = await provider.GetCapabilitiesAsync(ct);
        var groupSize = Math.Max(1, capabilities.MaximumImagesPerRequest);
        var estimate = Estimate(provider, job.FrameCount, groupSize);
        if (job.Stage == 1)
        {
            var parts = new StringBuilder();
            foreach (var name in (await files.ListAsync($"partial/{job.JobId}/", ct)).Order(StringComparer.Ordinal))
                parts.AppendLine(await files.ReadAsync(name, ct));
            return ([new($"{job.JobId}-s", AiPrompts.Summary(job.Language, parts.ToString()), [], OutputLimit(job.FrameCount))], estimate.Usd);
        }
        var extraction = await ExtractionAsync(job, ct);
        if (await ManifestAsync(extraction, ct) is not { } manifest) throw new InvalidDataException("Einzelbilder fehlen.");
        var groups = manifest.Frames.Chunk(groupSize).ToArray();
        var requests = new List<AiRequest>();
        long bytes = 0;
        for (var g = 0; g < groups.Length; g++)
        {
            var images = new List<AiImage>();
            foreach (var frame in groups[g])
            {
                var data = await files.ReadFrameFileAsync(extraction, frame.Blob, ct) ?? throw new InvalidDataException("Einzelbilder fehlen.");
                if ((bytes += data.Length) > 150L * 1024 * 1024) throw new InvalidDataException("Die Bilder sind zusammen zu groß.");
                images.Add(new(frame.Id, frame.TimestampSeconds, data));
            }
            requests.Add(new($"{job.JobId}-g{g}", groups.Length == 1 ? AiPrompts.Full(job.Language) : AiPrompts.Group(job.Language), images, OutputLimit(images.Count)));
        }
        return (requests, estimate.Usd);
    }

    private async Task SubmitAsync(CancellationToken ct)
    {
        var s = settings.Current;
        var all = await ListAsync(ct);
        var running = all.Where(j => !j.IsFinished && j.State is AiJobState.BatchSubmitted or AiJobState.LocalProcessing).Select(j => j.BatchId).Distinct().Count();
        foreach (var group in all.Where(j => j.State is AiJobState.FramesReady or AiJobState.RetryScheduled or AiJobState.WaitingForBudget && (j.NextAttemptUtc ?? Now) <= Now)
                     .GroupBy(j => (j.ProviderId, j.Model, j.Deployment)))
        {
            if (running >= s.MaxConcurrentBatches) return;
            if (Provider(group.Key.ProviderId) is not { IsConfigured: true } provider || !s.EnabledProviders.Contains(provider.ProviderId)) continue;
            // Cloud-Aufträge eine Weile sammeln; lokale und Folgestufen sofort.
            if (!_sendNow && !provider.Target.IsLocal && group.Count() < s.MaxVideosPerBatch &&
                group.All(j => j.Stage == 0 && Now - (j.UpdatedUtc ?? j.CreatedUtc) < TimeSpan.FromSeconds(s.CollectionIntervalSeconds))) continue;

            var batch = new List<(AiAnalysisJob Job, IReadOnlyList<AiRequest> Requests)>();
            long batchBytes = 0;
            foreach (var job in group.OrderBy(j => j.CreatedUtc).Take(s.MaxVideosPerBatch))
            {
                // Freigabe unmittelbar vor dem Senden erneut prüfen; Modell darf sich nicht unbemerkt geändert haben.
                var privacy = (await states.GetAsync(job.VideoVersionId, ct))?.Value.Privacy ?? PrivacyProfile.Private;
                if (!PrivacyRules.Allows(privacy, provider.Target.IsLocal, provider.Target.IsEuRegion, s.AllowCloudProcessing))
                { await FinishAsync(job, AiJobState.Cancelled, "Verarbeitung ist für dieses Video nicht mehr freigegeben.", 0, ct); continue; }
                if (provider.Target.Model != job.Model || provider.Target.Deployment != job.Deployment)
                { await FinishAsync(job, AiJobState.Failed, "Modell oder Deployment wurde geändert; bitte neu starten.", 0, ct); continue; }
                try
                {
                    var (requests, estimate) = await BuildAsync(job, provider, ct);
                    // Große Stapel werden geteilt; der Rest folgt im nächsten.
                    var size = requests.Sum(r => r.Images.Sum(i => (long)i.Jpeg.Length));
                    if (batch.Count > 0 && batchBytes + size > 100L * 1024 * 1024) break;
                    if (!await ReserveAsync(job, provider, estimate, ct)) continue;
                    batchBytes += size;
                    batch.Add((job, requests));
                }
                catch (InvalidDataException e) { await FinishAsync(job, AiJobState.Failed, e.Message, 0, ct); }
            }
            if (batch.Count == 0) continue;

            // Erst Protokoll und Zustand sichern, dann senden.
            var record = new AiBatch($"{Now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..8]}", provider.ProviderId, group.Key.Model, group.Key.Deployment, Now,
                batch.Select(x => new AiBatchItem(x.Job.JobId, x.Job.VideoVersionId, x.Job.Stage, x.Requests.Select(r => r.Id).ToArray())).ToArray());
            await SaveBatchAsync(record, ct);
            var claimed = new List<(AiAnalysisJob Job, IReadOnlyList<AiRequest> Requests)>();
            foreach (var item in batch)
                if (await UpdateAsync(item.Job.JobId, j => j with { State = AiJobState.Submitting }, ct) is { State: AiJobState.Submitting }) claimed.Add(item);
            if (claimed.Count == 0) { await files.DeleteAsync(BatchFile(record.Key), ct); continue; }
            if (claimed.Count < batch.Count) await SaveBatchAsync(record = record with { Items = record.Items.Where(i => claimed.Any(c => c.Job.JobId == i.JobId)).ToArray() }, ct);
            var requestsToSend = claimed.SelectMany(x => x.Requests).ToArray();
            try
            {
                var reference = await provider.SubmitAsync(requestsToSend, ct);
                // Die Anbieter-ID zuerst, in einem Schreibvorgang: damit ist der Wiederanlauf möglich.
                await SaveBatchAsync(record = record with { State = AiBatchPhase.Submitted, ProviderBatchId = reference.BatchId, ProviderFiles = reference.Files }, ct);
                foreach (var (job, requests) in claimed)
                    await UpdateAsync(job.JobId, j => j with
                    {
                        State = provider.Target.IsLocal ? AiJobState.LocalProcessing : AiJobState.BatchSubmitted, BatchId = reference.BatchId,
                        BatchFiles = reference.Files, Requests = requests.Count, NextAttemptUtc = Now, Error = "",
                        InputBytes = j.InputBytes + requests.Sum(r => r.Images.Sum(i => (long)i.Jpeg.Length) + r.Prompt.Length)
                    }, ct);
                running++;
                logger.LogInformation("AiAnalysis.Submitted Provider {Provider} BatchId {BatchId} Jobs {Jobs} Requests {Requests}",
                    provider.ProviderId, reference.BatchId, claimed.Count, requestsToSend.Length);
            }
            catch (AiNotSubmittedException e)
            {
                await SaveBatchAsync(record with { State = AiBatchPhase.Rejected, CompletedUtc = Now }, ct);
                foreach (var (job, _) in claimed)
                {
                    if (e.Permanent || job.Attempt >= s.MaxRetries) { await FinishAsync(job, AiJobState.Failed, e.Message, 0, ct); continue; }
                    var backoff = TimeSpan.FromSeconds(30 * Math.Pow(2, job.Attempt) + Random.Shared.Next(15));
                    var wait = e.RetryAfter > backoff ? e.RetryAfter.Value : backoff;
                    // Die Reservierung bleibt bestehen und wird beim Abschluss verrechnet.
                    await UpdateAsync(job.JobId, j => j with { State = AiJobState.RetryScheduled, Attempt = j.Attempt + 1, NextAttemptUtc = Now + wait, Error = e.Message }, ct);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // Ist die ID schon protokolliert, hängt der nächste Durchlauf die Aufträge wieder an.
                if (record.State == AiBatchPhase.Submitting) await SaveBatchAsync(record with { State = AiBatchPhase.Uncertain }, ct);
                foreach (var (job, _) in claimed)
                    await UpdateAsync(job.JobId, j => j with { State = AiJobState.SubmissionUncertain, Error = "Unklar, ob der Anbieter angenommen hat; keine automatische Wiederholung." }, ct);
                logger.LogWarning("AiAnalysis.SubmissionUncertain Provider {Provider} ErrorType {ErrorType}", provider.ProviderId, e.GetType().Name);
            }
        }
    }

    private async Task<bool> ReserveAsync(AiAnalysisJob job, IVideoAiProvider provider, decimal? estimate, CancellationToken ct)
    {
        var s = settings.Current;
        if (provider.Target.IsLocal) return true;
        async Task<bool> Wait(string reason)
        {
            await UpdateAsync(job.JobId, j => j with { State = AiJobState.WaitingForBudget, Error = reason, NextAttemptUtc = Now.AddMinutes(10) }, ct);
            return false;
        }
        if (estimate is null && !s.AllowUnknownPricing) return await Wait("Preis unbekannt: bitte im Preiskatalog eintragen.");
        var amount = estimate ?? s.PerVideoLimitUsd;
        if (amount > s.PerVideoLimitUsd)
        {
            await FinishAsync(job, AiJobState.BudgetExceeded, $"Prognose {amount:0.0000} USD liegt über dem Limit je Video ({s.PerVideoLimitUsd:0.0000} USD).", 0, ct);
            return false;
        }
        if (job.Stage == 1) return true; // beide Stufen sind in der ersten Reservierung enthalten
        if (!await budget.ReserveAsync(job.JobId, amount, s.MonthlyLimitUsd, ct)) return await Wait("Monatsbudget ausgeschöpft.");
        await UpdateAsync(job.JobId, j => j with { ReservedUsd = amount, EstimatedUsd = amount }, ct);
        return true;
    }

    private async Task CollectAsync(CancellationToken ct)
    {
        var waiting = (await ListAsync(ct)).Where(j => j.State is AiJobState.BatchSubmitted or AiJobState.LocalProcessing).GroupBy(j => j.BatchId).ToArray();
        if (waiting.Length == 0) return;
        var records = await BatchesAsync(ct);
        foreach (var group in waiting)
        {
            if (group.All(j => j.NextAttemptUtc > Now) || Provider(group.First().ProviderId) is not { } provider) continue;
            var record = records.FirstOrDefault(b => b.ProviderBatchId == group.Key && b.ProviderId == provider.ProviderId);
            var reference = new AiBatchReference(group.Key, group.First().BatchFiles);
            AiBatchStatus status;
            // Schon abgeholte Antworten werden aus der Sicherung einsortiert, ohne den Anbieter erneut zu fragen.
            if (record is not null && await files.ReadAsync(ResponseFile(record.Key), ct) is { } saved)
                status = new(Enum.TryParse<AiBatchState>(record.ProviderState, out var s) ? s : AiBatchState.Completed,
                    JsonSerializer.Deserialize<AiResponse[]>(saved, BatchJson)!, record.ProviderFiles);
            else
            {
                try { status = await provider.GetStatusAsync(reference, ct); }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    logger.LogWarning("AiAnalysis.PollFailed BatchId {BatchId} ErrorType {ErrorType}", group.Key, e.GetType().Name);
                    status = new(AiBatchState.Running, []);
                }
                if (record is not null)
                {
                    record = record with { LastCheckedUtc = Now, ProviderState = status.State.ToString() };
                    if (status.State != AiBatchState.Running)
                    {
                        await files.WriteAsync(ResponseFile(record.Key), JsonSerializer.Serialize(status.Responses, BatchJson), ct);
                        record = record with { State = AiBatchPhase.ResultsReceived, ProviderFiles = status.Files.Length > 0 ? status.Files : record.ProviderFiles };
                    }
                    await SaveBatchAsync(record, ct);
                }
            }
            if (status.State == AiBatchState.Running)
            {
                // Je länger der Auftrag läuft, desto seltener wird gefragt.
                foreach (var job in group)
                {
                    var wait = provider.Target.IsLocal ? 10 : Math.Clamp((Now - job.CreatedUtc).TotalSeconds / 4, settings.Current.PollSeconds, 900);
                    await UpdateAsync(job.JobId, j => j with { NextAttemptUtc = Now.AddSeconds(wait) }, ct);
                }
                continue;
            }
            foreach (var job in group) await ApplyAsync(job, provider, status, ct);
            var cleanup = new AiBatchReference(group.Key, status.Files.Length > 0 ? status.Files : reference.Files);
            await SafelyAsync(() => provider.CleanupAsync(cleanup, ct), "Cleanup", group.Key, ct);
            if (record is not null) await SaveBatchAsync(record with { State = AiBatchPhase.Applied, CompletedUtc = Now }, ct);
        }
    }

    private async Task ApplyAsync(AiAnalysisJob job, IVideoAiProvider provider, AiBatchStatus status, CancellationToken ct)
    {
        var mine = status.Responses.Where(r => r.RequestId.StartsWith(job.JobId + "-", StringComparison.Ordinal))
            .OrderBy(r => r.RequestId.Length).ThenBy(r => r.RequestId, StringComparer.Ordinal).ToArray();
        var input = job.InputTokens + mine.Sum(r => r.InputTokens);
        var output = job.OutputTokens + mine.Sum(r => r.OutputTokens);
        var cost = provider.Target.IsLocal ? 0 : Price(provider)?.Cost(input, output) ?? job.ReservedUsd;
        job = await UpdateAsync(job.JobId, j => j with { InputTokens = input, OutputTokens = output, CalculatedUsd = cost }, ct) ?? job;
        if (job.State == AiJobState.Cancelled) return;

        var usable = mine.Where(r => r.Text is { Length: > 0 }).ToArray();
        if (usable.Length == 0)
        {
            var why = string.Join("; ", mine.Select(r => r.Error).Where(e => e.Length > 0).Distinct().Take(3));
            var reason = $"Keine Antwort im Stapel ({status.State}){(why.Length > 0 ? ": " + why : "")}.";
            // Vom Anbieter inhaltlich blockiert: eine Wiederholung liefert dasselbe Ergebnis und kostet nur Geld.
            if (why.Contains("blockReason", StringComparison.Ordinal))
            {
                await FinishAsync(job, AiJobState.Failed, $"Der Anbieter hat die Bilder aus inhaltlichen Gründen blockiert ({why.Replace("RequestFailed: ", "")}). " +
                    "Keine Wiederholung. Mit einem anderen Anbieter oder lokal erneut analysieren; die Sicherheitsprüfung des Anbieters lässt sich nicht umgehen.", cost, ct);
                return;
            }
            if (job.Attempt < settings.Current.MaxRetries)
            {
                // Die Bilder bleiben erhalten: neuer Versuch mit Wartezeit; die Reservierung bleibt bestehen und wird beim Abschluss verrechnet.
                var wait = TimeSpan.FromSeconds(60 * Math.Pow(2, job.Attempt) + Random.Shared.Next(30));
                await UpdateAsync(job.JobId, j => j with
                {
                    State = AiJobState.RetryScheduled, Attempt = j.Attempt + 1, NextAttemptUtc = Now + wait, BatchId = "", BatchFiles = "",
                    Error = $"{reason} Neuer Versuch {j.Attempt + 1} von {settings.Current.MaxRetries} geplant."
                }, ct);
                logger.LogWarning("AiAnalysis.EmptyBatchRetry Job {JobId} Attempt {Attempt}", job.JobId, job.Attempt + 1);
                return;
            }
            await FinishAsync(job, status.State == AiBatchState.Expired ? AiJobState.Expired : AiJobState.Failed, reason + " Alle Versuche verbraucht.", cost, ct);
            return;
        }
        var extraction = await ExtractionAsync(job, ct);
        var manifest = await ManifestAsync(extraction, ct);
        var frameIds = manifest?.Frames.Select(f => f.Id).ToHashSet() ?? [];

        if (job.Stage == 0 && job.Requests > 1)
        {
            for (var i = 0; i < usable.Length; i++) await files.WriteAsync($"partial/{job.JobId}/{i:000}", usable[i].Text![..Math.Min(30000, usable[i].Text!.Length)], ct);
            await UpdateAsync(job.JobId, j => j with { Stage = 1, State = AiJobState.FramesReady, BatchId = "", BatchFiles = "", NextAttemptUtc = null }, ct);
            return;
        }
        var metadata = new AiAnalysisMetadata(job.ProviderId, job.Model, job.Deployment,
            job.ProviderId == "apple" ? "Apple Vision + lokales Textmodell (keine direkte Bildanalyse)" : $"{provider.Target.ExecutionMode} multimodal",
            job.FrameCount, job.VideoDurationSeconds, job.Profile.ToString(), AiPrompts.Version, Now, input, output, cost, provider.Target.IsLocal);
        var limit = OutputLimit(job.Stage == 1 ? 0 : Math.Min(job.FrameCount, Math.Max(1, (await provider.GetCapabilitiesAsync(ct)).MaximumImagesPerRequest)));
        var result = ResultValidator.Parse(usable[0].Text, job.VideoVersionId, job.Language, job.VideoDurationSeconds, frameIds, metadata);
        if (result is null) { await FinishAsync(job, AiJobState.ReviewRequired, usable[0].OutputTokens >= limit * 0.95
            ? $"Die Antwort wurde am Limit von {limit} Ausgabe-Tokens abgeschnitten und verworfen. Wert in den Einstellungen erhöhen und erneut analysieren."
            : "Die Antwort war kein gültiges Ergebnis und wurde verworfen.", cost, ct); return; }
        if (manifest is not null) result = result with { AnalysisLimitations = [.. result.AnalysisLimitations, .. manifest.Limitations] };
        if (mine.Length < job.Requests && job.Stage == 0) result = result with { AnalysisLimitations = [.. result.AnalysisLimitations, "Nicht alle Teilanfragen wurden beantwortet."] };
        await files.WriteAsync($"results/{job.JobId}.json", JsonSerializer.Serialize(result, JsonSerializerOptions.Web), ct);
        await UpdateAsync(job.JobId, j => j with { ResultBlob = $"results/{job.JobId}.json" }, ct);
        await FinishAsync(job, AiJobState.Completed, "", cost, ct);
    }

    private async Task FinishAsync(AiAnalysisJob job, AiJobState state, string error, decimal cost, CancellationToken ct)
    {
        await UpdateAsync(job.JobId, j => j with { State = state, Error = error, CompletedUtc = Now }, ct);
        await budget.SettleAsync(job.JobId, job.CreatedUtc, cost, ct);
        await CleanupFramesAsync(job, ct);
        logger.LogInformation("AiAnalysis.Finished JobId {JobId} State {State}", job.JobId, state);
    }

    /// <summary>Bilder und Teilergebnisse sind nur Arbeitsdaten. Scheitert das Löschen, holt es nur die Videolöschung nach.</summary>
    private Task CleanupFramesAsync(AiAnalysisJob job, CancellationToken ct) => SafelyAsync(async () =>
        await DeleteWorkFilesAsync((await jobs.GetAsync(job.JobId, ct))?.Value ?? job, ct), "DeleteFrames", job.JobId, ct);

    private async Task DeleteWorkFilesAsync(AiAnalysisJob job, CancellationToken ct)
    {
        foreach (var name in await files.ListAsync($"partial/{job.JobId}/", ct)) await files.DeleteAsync(name, ct);
        if ((await queue.ListAsync(ct)).FirstOrDefault(x => x.JobId == job.ExtractionJobId) is not { } extraction) return;
        if (extraction.State is TranscodeJobState.Queued or TranscodeJobState.Assigned or TranscodeJobState.Running)
            await queue.CancelAsync(extraction.JobId, ct);
        if (extraction.OutputGeneration.Length > 0) await files.DeleteFramesAsync(extraction, ct);
    }

    private async Task SafelyAsync(Func<Task> action, string step, string id, CancellationToken ct)
    {
        try { await action(); }
        catch (Exception e) when (!ct.IsCancellationRequested) { logger.LogWarning("AiAnalysis.CleanupPending Step {Step} Id {Id} ErrorType {ErrorType}", step, id, e.GetType().Name); }
    }
}

public sealed class AiAnalysisWorker(AiAnalysisService service, ILogger<AiAnalysisWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await service.TickAsync(stoppingToken); }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested) { logger.LogWarning("AiAnalysis.TickFailed ErrorType {ErrorType}", e.GetType().Name); }
        }
    }
}
