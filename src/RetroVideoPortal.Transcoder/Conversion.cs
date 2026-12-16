using System.Diagnostics;
using System.Text;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Transcoder;

/// <summary>FFmpeg-Schritte, gemeinsam für den Worker und den bisherigen Konverter. Ohne Storage-Zugriff.</summary>
public static class Conversion
{
    /// <summary>Schnelle MP4 und Vorschaubild für Formate, die kein Browser abspielt.</summary>
    /// <summary>Erzeugt eine reproduzierbare Testquelle (1080p, 25 fps, mit Ton) ohne echte Mediendaten.</summary>
    public static Task GenerateTestSourceAsync(string path, int seconds, CancellationToken ct) => RunAsync(Tools.Ffmpeg,
        ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=25", "-f", "lavfi", "-i", "sine=frequency=440", "-t", $"{seconds}",
         "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-y", path], ct);

    public static async Task<MediaProbe> ProbeAsync(string file, CancellationToken ct) => MediaProbe.Parse(await RunAsync(Tools.Ffprobe,
        ["-v", "error", "-show_entries", "stream=codec_type,width,height:stream_disposition=attached_pic:format=duration", "-of", "json", file], ct));

    public static async Task CreatePlayableAsync(string source, string output, MediaProbe probe, Action<int> progress, CancellationToken ct)
    {
        var duration = probe.DurationSeconds;
        // "ultrafast": größte Geschwindigkeit, dafür größere Datei. Ungerade Maße werden für H.264 abgerundet.
        await RunAsync(Tools.Ffmpeg, ["-nostdin", "-v", "error", "-i", source, "-map", "0:V:0", "-map", "0:a:0?", "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "23", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-movflags", "+faststart",
            Path.Combine(output, MediaFormats.PlayableCopy)], ct, Percent(progress, duration, 0, 1));
        // Ein fehlendes Vorschaubild macht die MP4 nicht unbrauchbar.
        try
        {
            await RunAsync(Tools.Ffmpeg, ["-nostdin", "-v", "error", "-i", source, "-map", "0:V:0", "-vf", "thumbnail,scale=320:-2", "-frames:v", "1",
                Path.Combine(output, HlsLayout.Thumbnail)], ct);
        }
        catch (InvalidDataException) { Console.Error.WriteLine("Thumbnail.Skipped"); }
    }

    public sealed record HlsOptions(string Encoder = Encoders.Cpu, bool MultiRendition = true, string VaapiDevice = "/dev/dri/renderD128");
    public sealed record HlsResult(int Rungs, string Encoder, string Mode);

    /// <summary>
    /// Schreibt Stufen und Master-Playlist nach <paramref name="output"/>. Reihenfolge der Versuche: alle Stufen in einem Prozess,
    /// dann Stufe für Stufe, bei Hardware-Encodern zuletzt ein Einzelprozess auf der CPU. Abbruch wird nie wiederholt.
    /// </summary>
    public static async Task<HlsResult> BuildHlsAsync(string source, string output, MediaProbe probe, HlsProfile profile, HlsOptions options,
        Action<int> progress, CancellationToken ct)
    {
        var rungs = FfmpegArgs.SelectRungs(probe, profile);
        if (rungs.Count == 0) throw new InvalidDataException("Das Profil enthält keine Qualitätsstufen.");
        var attempts = new List<(string Encoder, bool Multi)>();
        if (options.MultiRendition) attempts.Add((options.Encoder, true));
        attempts.Add((options.Encoder, false));
        if (options.Encoder != Encoders.Cpu && options.MultiRendition) attempts.Add((Encoders.Cpu, true));
        else if (options.Encoder != Encoders.Cpu) attempts.Add((Encoders.Cpu, false));

        Exception? last = null;
        foreach (var (encoder, multi) in attempts)
        {
            try
            {
                if (multi) await EncodeMultiAsync(source, output, probe, rungs, profile, encoder, options.VaapiDevice, progress, ct);
                else await EncodeSequentialAsync(source, output, probe, rungs, profile, encoder, options.VaapiDevice, progress, ct);
                return new(rungs.Count, encoder, multi ? "single-process" : "sequential");
            }
            // Eine defekte Quelle scheitert in jedem Modus; nur Kodierfehler führen zum nächsten Versuch.
            catch (InvalidDataException e)
            {
                last = e;
                Console.Error.WriteLine($"Encoder.Fallback {encoder} {(multi ? "single-process" : "sequential")}: {e.Message}");
                foreach (var entry in Directory.EnumerateFileSystemEntries(output)) { if (Directory.Exists(entry)) Directory.Delete(entry, true); else File.Delete(entry); }
            }
        }
        throw last!;
    }

    private static async Task EncodeMultiAsync(string source, string output, MediaProbe probe, List<PlannedRung> rungs, HlsProfile profile,
        string encoder, string vaapiDevice, Action<int> progress, CancellationToken ct)
    {
        foreach (var rung in rungs) Directory.CreateDirectory(Path.Combine(output, rung.Name));
        await RunAsync(Tools.Ffmpeg, FfmpegArgs.MultiRendition(source, probe, rungs, profile, encoder, vaapiDevice), ct, Percent(progress, probe.DurationSeconds, 0, 1), output);
        // FFmpeg nummeriert die Init-Dateien (init_0.mp4, ...); die Ablage bleibt wie bisher bei init.mp4 je Stufe.
        foreach (var rung in rungs)
        {
            var folder = Path.Combine(output, rung.Name);
            // Bei nur einer Stufe heißt die Datei gleich init.mp4.
            if (File.Exists(Path.Combine(folder, "init.mp4"))) continue;
            var init = Directory.EnumerateFiles(folder, "init_*.mp4").SingleOrDefault() ?? throw new InvalidDataException("FFmpeg hat keine Init-Datei geschrieben.");
            var playlist = Path.Combine(folder, "index.m3u8");
            await File.WriteAllTextAsync(playlist, (await File.ReadAllTextAsync(playlist, ct)).Replace(Path.GetFileName(init), "init.mp4"), ct);
            File.Move(init, Path.Combine(folder, "init.mp4"), overwrite: true);
        }
        if (!File.Exists(Path.Combine(output, HlsLayout.MasterPlaylist))) throw new InvalidDataException("FFmpeg hat keine Master-Playlist geschrieben.");
    }

    private static async Task EncodeSequentialAsync(string source, string output, MediaProbe probe, List<PlannedRung> rungs, HlsProfile profile,
        string encoder, string vaapiDevice, Action<int> progress, CancellationToken ct)
    {
        var master = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n");
        for (var step = 0; step < rungs.Count; step++)
        {
            var rung = rungs[step];
            var folder = Directory.CreateDirectory(Path.Combine(output, rung.Name)).FullName;
            await RunAsync(Tools.Ffmpeg, FfmpegArgs.SingleRendition(source, probe, rung, profile, encoder, vaapiDevice, folder), ct, Percent(progress, probe.DurationSeconds, step, rungs.Count));
            var factor = (double)rung.ScaledShortSide / Math.Min(probe.Width, probe.Height);
            var audio = probe.HasAudio ? rung.AudioKbps : 0;
            master.Append($"#EXT-X-STREAM-INF:BANDWIDTH={(rung.VideoKbps * 11 / 10 + audio) * 1000},RESOLUTION={(int)Math.Round(probe.Width * factor / 2) * 2}x{(int)Math.Round(probe.Height * factor / 2) * 2}\n{rung.Name}/index.m3u8\n");
        }
        await File.WriteAllTextAsync(Path.Combine(output, HlsLayout.MasterPlaylist), master.ToString(), ct);
    }

    /// <summary>
    /// Welche Encoder wirklich funktionieren: in <c>ffmpeg -encoders</c> gelistet und ein Probelauf gelingt.
    /// Die CPU gilt immer als verfügbar; Fehler eines Kandidaten werden nur gemeldet, nie weitergegeben.
    /// </summary>
    public static async Task<List<string>> DetectEncodersAsync(string vaapiDevice, CancellationToken ct)
    {
        var working = new List<string> { Encoders.Cpu };
        IReadOnlySet<string> listed;
        try { listed = Encoders.Listed(await RunAsync(Tools.Ffmpeg, ["-hide_banner", "-encoders"], ct)); }
        catch (InvalidDataException) { return working; }
        foreach (var candidate in Encoders.HardwarePreference.Where(listed.Contains))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            try { await RunAsync(Tools.Ffmpeg, FfmpegArgs.TestEncode(candidate, vaapiDevice), limit.Token); working.Add(candidate); Console.WriteLine($"Encoder.Available {candidate}"); }
            catch (InvalidDataException e) { Console.WriteLine($"Encoder.Unavailable {candidate}: {e.Message}"); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { Console.WriteLine($"Encoder.Unavailable {candidate}: Timeout"); }
        }
        return working;
    }

    public static string ContentType(string name) => Path.GetExtension(name) switch
    {
        ".m3u8" => "application/vnd.apple.mpegurl",
        ".txt" => "text/plain",
        ".jpg" => "image/jpeg",
        _ => "video/mp4"
    };

    private static Action<double> Percent(Action<int> progress, double duration, int step, int steps) =>
        done => progress((int)((step + (duration > 0 ? Math.Clamp(done / duration, 0, 1) : 0)) * 100 / steps));

    private static async Task<string> RunAsync(string program, string[] arguments, CancellationToken ct, Action<double>? progress = null, string? workingDirectory = null)
    {
        if (progress is not null) arguments = ["-progress", "pipe:1", "-nostats", .. arguments];
        var info = new ProcessStartInfo(program) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (workingDirectory is not null) info.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = progress is null ? process.StandardOutput.ReadToEndAsync(ct) : ReadProgressAsync(process.StandardOutput, progress, ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        try { await process.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        if (process.ExitCode != 0) throw new InvalidDataException($"{program} Exit {process.ExitCode}: {(await error).Split('\n')[0]}");
        return await output;
    }

    // ffmpeg meldet die bereits verarbeitete Zeit als "out_time_us=<Mikrosekunden>".
    private static async Task<string> ReadProgressAsync(StreamReader reader, Action<double> progress, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], out var microseconds))
                progress(microseconds / 1_000_000d);
        return "";
    }
}
