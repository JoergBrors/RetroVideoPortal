using System.Globalization;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Workers;

/// <summary>Benutzersichtbarer Zustand eines Auftrags. Alle Werte stammen aus Meldungen des Workers; die Restzeit ist eine Schätzung.</summary>
public sealed record TranscodeStatusInfo(string Status, string Worker, string Detail, int? Percent, TimeSpan? Runtime, TimeSpan? EstimatedRemaining, int Attempt)
{
    public string Text
    {
        get
        {
            var parts = new List<string> { Percent is { } p ? $"{Label(Status)} {p} %" : Label(Status) };
            if (Worker.Length > 0) parts.Add(Worker);
            if (Detail.Length > 0) parts.Add(Detail);
            if (Runtime is { } runtime) parts.Add($"Laufzeit {Format(runtime)}");
            if (EstimatedRemaining is { } eta) parts.Add($"geschätzt noch {Format(eta)}");
            if (Attempt > 1) parts.Add($"Versuch {Attempt}");
            return string.Join(" · ", parts);
        }
    }

    public static string Label(string status) => status switch
    {
        "Queued" => "Wartet in der Warteschlange",
        "Assigned" => "Einem Worker zugewiesen",
        "Downloading" => "Quelle wird geladen",
        "Analyzing" => "Quelle wird analysiert",
        "CreatingPlayableMp4" => "Abspielbare MP4 wird erstellt",
        "Playable" => "MP4 abspielbar",
        "CreatingThumbnail" => "Vorschaubild wird erstellt",
        "EncodingHls" => "Adaptive Stufen werden kodiert",
        "UploadingSegments" => "Segmente werden hochgeladen",
        "Validating" => "Ergebnis wird geprüft",
        "Ready" => "Bereit",
        "RetryScheduled" => "Neuer Versuch geplant",
        "Failed" => "Fehlgeschlagen",
        "Cancelled" => "Abgebrochen",
        _ => status
    };

    private static string Format(TimeSpan span) => span.TotalHours >= 1
        ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours} h {span.Minutes} min")
        : span.TotalMinutes >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalMinutes} min {span.Seconds} s")
        : string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalSeconds} s");
}

public static class TranscodeStatusView
{
    /// <summary>
    /// Ordnet Auftragszustand und Phase den festgelegten Statusnamen zu. Restzeit nur bei laufender Kodierung,
    /// aus dem tatsächlich gemessenen Verhältnis von Fortschritt und Laufzeit; unter 5 % oder 10 s gibt es keine Schätzung.
    /// </summary>
    public static TranscodeStatusInfo Describe(TranscodeJob job, string workerName, DateTimeOffset now)
    {
        var status = job.State switch
        {
            TranscodeJobState.Queued => job.Attempt > 0 ? "RetryScheduled" : "Queued",
            TranscodeJobState.Assigned => "Assigned",
            TranscodeJobState.Running => job.Phase.Length > 0 ? job.Phase : job.JobType == "mp4" ? "CreatingPlayableMp4" : "EncodingHls",
            TranscodeJobState.Completed => "Ready",
            TranscodeJobState.Failed => "Failed",
            _ => "Cancelled"
        };
        TimeSpan? runtime = job.StartedUtc is { } started && job.State is TranscodeJobState.Running or TranscodeJobState.Assigned
            ? now - started : null;
        TimeSpan? eta = null;
        var encoding = status is "EncodingHls" or "CreatingPlayableMp4";
        if (encoding && runtime is { } r && r > TimeSpan.FromSeconds(10) && job.Progress >= 5)
            eta = TimeSpan.FromSeconds(r.TotalSeconds * (100 - job.Progress) / job.Progress);
        var percent = job.State == TranscodeJobState.Running ? job.Progress : (int?)null;
        return new(status, job.State is TranscodeJobState.Running or TranscodeJobState.Assigned ? workerName : "", job.Detail, percent, runtime, eta, job.Attempt);
    }

    /// <summary>Je Quelldatei der aktuellste noch nicht endgültig abgeschlossene Auftrag (laufend, wartend oder wiederholt).</summary>
    public static Dictionary<string, TranscodeStatusInfo> ForVideos(IEnumerable<TranscodeJob> jobs, IEnumerable<WorkerRecord> workers, DateTimeOffset now)
    {
        var names = workers.ToDictionary(w => w.WorkerId, w => w.Name);
        return jobs.Where(j => j.JobType != "frames" && j.State is TranscodeJobState.Queued or TranscodeJobState.Assigned or TranscodeJobState.Running)
            .GroupBy(j => j.SourceBlob)
            .ToDictionary(g => g.Key, g => Describe(g.OrderByDescending(j => j.CreatedUtc).First(),
                names.GetValueOrDefault(g.OrderByDescending(j => j.CreatedUtc).First().AssignedWorkerId, ""), now), StringComparer.Ordinal);
    }
}
