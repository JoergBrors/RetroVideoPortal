namespace RetroVideoPortal.Transcoder;

/// <summary>Führt den registrierten Worker samt Statusdatei aus; gemeinsam für Kommandozeile und Tray.</summary>
public static class WorkerRunner
{
    public static async Task RunAsync(WorkerConfig config, WorkerActivity activity, CancellationToken ct)
    {
        if (config.FfmpegPath is { Length: > 0 } ffmpeg) Tools.Ffmpeg = ffmpeg;
        if (config.FfprobePath is { Length: > 0 } ffprobe) Tools.Ffprobe = ffprobe;
        var identities = Cli.Identities(config) ?? throw new InvalidOperationException("Schlüsselspeicher nicht verfügbar.");
        var work = config.WorkDirectory ?? Path.Combine(WorkerConfig.Home, "work");
        Directory.CreateDirectory(work);
        activity.Configure(config.Name, config.PortalUrl);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var publishing = activity.PublishAsync(WorkerActivity.StatusPath, stop.Token);
        try { await new ApiWorker(new Uri(config.PortalUrl), identities, null, work) { Activity = activity }.RunAsync(stop.Token); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { await stop.CancelAsync(); await publishing; }
    }
}
