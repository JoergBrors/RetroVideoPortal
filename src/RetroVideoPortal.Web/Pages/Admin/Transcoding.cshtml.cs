using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Web.Pages.Admin;

/// <summary>Videokonvertierung: nur Administratoren (Ordnerregel "/Admin"). Es gibt keine freien FFmpeg- oder Shell-Eingaben.</summary>
public sealed class TranscodingModel(TranscodeSettingsService settings, WorkerRegistry registry, TranscodeJobQueue queue,
    IServiceProvider services, IConfiguration configuration, TimeProvider time, AgentDownloads agents) : PageModel
{
    public static readonly (string Key, string Title)[] Sections =
    [
        ("general", "Allgemein"), ("profiles", "Performance-Profile"), ("quality", "Qualitätsstufen"), ("hardware", "Hardware"),
        ("workers", "Worker"), ("queue", "Job-Warteschlange"), ("storage", "Temp-Speicher"), ("monitoring", "Monitoring"), ("diagnostics", "Diagnose")
    ];

    public string Section { get; private set; } = "general";
    public string? Notice { get; private set; }
    public bool ApiEnabled => configuration.GetValue("Workers:ApiEnabled", false);
    public TranscodeSettings Settings { get; private set; } = new();
    public HlsProfile Effective { get; private set; } = HlsProfile.Legacy;
    public IReadOnlyList<WorkerRecord> Workers { get; private set; } = [];
    public IReadOnlyList<TranscodeJob> Jobs { get; private set; } = [];
    public TranscodeStatistics Stats { get; private set; } = TranscodeStatistics.From([], [], DateTimeOffset.UtcNow);
    public IReadOnlyList<string> Hints { get; private set; } = [];
    public IReadOnlyList<string> Recommendations { get; private set; } = [];
    public RegistrationTicket? NewWorker { get; private set; }
    public DateTimeOffset Now => time.GetUtcNow();
    public IReadOnlyList<string> KnownEncoders { get; } = ["auto", Infrastructure.Workers.Encoders.Cpu, .. Infrastructure.Workers.Encoders.HardwarePreference];
    public IEnumerable<string> DetectedEncoders => Workers.SelectMany(w => w.Encoders.Split(',', StringSplitOptions.RemoveEmptyEntries)).Distinct();

    public Task OnGetAsync(string? section) => LoadAsync(section);

    public IReadOnlyList<AgentPackage> AgentPackages => agents.List();
    public string PortalAddress => $"{Request.Scheme}://{Request.Host}";

    /// <summary>Download der Worker-Datei; nur Administratoren (Ordnerregel), nur bekannte Plattformkennungen.</summary>
    public IActionResult OnGetAgent(string rid)
    {
        if (agents.Find(rid) is not { } package) return NotFound();
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-SHA256"] = package.Sha256;
        return PhysicalFile(package.Path, "application/octet-stream", package.FileName);
    }

    private async Task LoadAsync(string? section)
    {
        Section = Sections.Any(x => x.Key == section) ? section! : "general";
        Settings = settings.Current;
        Effective = TranscodeProfiles.Resolve(Settings);
        if (!ApiEnabled) return;
        Workers = await registry.ListAsync();
        Jobs = await queue.ListAsync();
        Stats = TranscodeStatistics.From(Jobs, Workers, Now);
        Hints = TranscodeDiagnostics.Hints(ApiEnabled, Settings, Jobs, Workers, Now);
        Recommendations = TranscodeRecommendations.From(Settings, Jobs, Workers);
    }

    private async Task<IActionResult> SaveAsync(string section, Func<TranscodeSettings, TranscodeSettings> change)
    {
        var errors = settings.Save(change);
        TempData["TranscodeNotice"] = errors.Count == 0 ? "Gespeichert. Die Änderung gilt für neue Aufträge und ohne Neustart; laufende Aufträge bleiben unverändert." : "Nicht gespeichert: " + string.Join(" ", errors);
        await Task.CompletedTask;
        return RedirectToPage(new { section });
    }

    public Task<IActionResult> OnPostGeneralAsync(WorkerMode mode, SchedulingStrategy strategy, bool paused, string? transferEndpoint) =>
        SaveAsync("general", s => s with { Mode = mode, Strategy = strategy, Paused = paused, TransferEndpoint = transferEndpoint?.Trim() ?? "" });

    public string EnvironmentTransferEndpoint => configuration["Workers:TransferEndpoint"] ?? "";
    public Task<IActionResult> OnPostProfileAsync(string profile, string preset, int segmentSeconds) =>
        SaveAsync("profiles", s => s with { Profile = profile, CustomPreset = preset, CustomSegmentSeconds = segmentSeconds });
    public Task<IActionResult> OnPostHardwareAsync(string encoder) => SaveAsync("hardware", s => s with { Encoder = encoder });
    public Task<IActionResult> OnPostStorageAsync(int jobTimeoutMinutes, int uploadParallelism, int cacheSizeGb, int minFreeDiskGb, int retentionHours, int heartbeatSeconds, int pollIntervalSeconds) =>
        SaveAsync("storage", s => s with
        {
            JobTimeoutMinutes = jobTimeoutMinutes, UploadParallelism = uploadParallelism, CacheSizeGb = cacheSizeGb, MinFreeDiskGb = minFreeDiskGb,
            RetentionHours = retentionHours, HeartbeatSeconds = heartbeatSeconds, PollIntervalSeconds = pollIntervalSeconds
        });

    /// <summary>Eigene Stufen: wirkt nur im Profil "Custom", das hier gewählt wird.</summary>
    public Task<IActionResult> OnPostQualityAsync()
    {
        var chosen = new List<HlsRendition>();
        foreach (var height in TranscodeProfiles.Heights)
        {
            if (Request.Form[$"enabled_{height}"].Count == 0) continue;
            var kbps = int.TryParse(Request.Form[$"kbps_{height}"], out var value) ? value : -1;
            chosen.Add(TranscodeProfiles.Rendition(height, kbps));
        }
        return SaveAsync("quality", s => s with { Profile = "Custom", CustomRenditions = chosen });
    }

    public async Task<IActionResult> OnPostCreateWorkerAsync(string name)
    {
        if (!ApiEnabled) return RedirectToPage(new { section = "workers" });
        try { NewWorker = await registry.CreateAsync(name, TimeSpan.FromMinutes(30)); }
        catch (InvalidDataException e) { TempData["TranscodeNotice"] = e.Message; return RedirectToPage(new { section = "workers" }); }
        await LoadAsync("workers");
        return Page();
    }

    private async Task<IActionResult> WorkerAsync(Task<bool> change, string done)
    {
        TempData["TranscodeNotice"] = await change ? done : "Der Worker wurde nicht gefunden oder gleichzeitig geändert.";
        return RedirectToPage(new { section = "workers" });
    }

    public Task<IActionResult> OnPostWorkerEnabledAsync(string id, bool enabled) => WorkerAsync(registry.SetEnabledAsync(id, enabled), enabled ? "Worker aktiviert." : "Worker deaktiviert.");
    public Task<IActionResult> OnPostWorkerDrainAsync(string id, bool draining) => WorkerAsync(registry.SetDrainingAsync(id, draining), draining ? "Worker übernimmt keine neuen Aufträge mehr." : "Worker übernimmt wieder Aufträge.");
    public Task<IActionResult> OnPostWorkerDeleteAsync(string id) => WorkerAsync(registry.DeleteRevokedAsync(id), "Widerrufener Worker gelöscht.");
    public Task<IActionResult> OnPostCommandAsync(string id, WorkerCommandKind kind, int maxJobs, int seconds) =>
        WorkerAsync(registry.QueueCommandAsync(id, kind, maxJobs, seconds), "Befehl eingereiht; der Worker holt ihn mit dem nächsten Heartbeat ab.");
    public Task<IActionResult> OnPostWorkerRevokeAsync(string id) => WorkerAsync(registry.RevokeAsync(id), "Worker widerrufen. Sein Schlüssel ist ab sofort ungültig.");

    private async Task<IActionResult> JobAsync(string id, Func<string, Task<TranscodeJob?>> action, string done)
    {
        TempData["TranscodeNotice"] = await action(id) is not null ? done : "Der Auftrag wurde nicht gefunden oder ist in diesem Zustand nicht änderbar.";
        return RedirectToPage(new { section = "queue" });
    }

    /// <summary>Leere Worker-ID hebt die Festlegung auf. Nur für noch wartende Aufträge.</summary>
    public Task<IActionResult> OnPostPinAsync(string id, string? workerId) => JobAsync(id, x => queue.PinAsync(x, workerId ?? ""), "Zuweisung gespeichert.");

    public Task<IActionResult> OnPostCancelAsync(string id) => JobAsync(id, x => queue.CancelAsync(x), "Auftrag abgebrochen.");

    public Task<IActionResult> OnPostRetryAsync(string id) => JobAsync(id, async x =>
    {
        var retried = await queue.RetryAsync(x);
        if (retried is not null && services.GetService<TranscodePublisher>() is { } publisher) await publisher.ClearFailedAsync(retried.SourceBlob, default);
        return retried;
    }, "Auftrag wird erneut versucht.");

    /// <summary>Neuer Auftrag mit eigener Ausgabe-Generation; die bisherige Ausgabe bleibt abspielbar, bis die neue geprüft ist.</summary>
    public async Task<IActionResult> OnPostReprocessAsync(string id)
    {
        var job = (await queue.ListAsync()).FirstOrDefault(x => x.JobId == id);
        if (job is null || job.State != TranscodeJobState.Completed || job.JobType != "hls")
        {
            TempData["TranscodeNotice"] = "Neu konvertieren ist nur für abgeschlossene HLS-Aufträge möglich.";
            return RedirectToPage(new { section = "queue" });
        }
        var (snapshot, version) = settings.Snapshot();
        await queue.EnqueueAsync(job.VideoVersionId, job.OwnerId, job.SourceBlob, job.SourceETag, job.StorageIdentity, default, snapshot, "hls", version, Guid.NewGuid().ToString("N"));
        TempData["TranscodeNotice"] = "Neuer Auftrag angelegt.";
        return RedirectToPage(new { section = "queue" });
    }
}
