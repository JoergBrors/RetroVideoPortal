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
    public static async Task<MediaProbe> ProbeAsync(string file, CancellationToken ct) => MediaProbe.Parse(await RunAsync("ffprobe",
        ["-v", "error", "-show_entries", "stream=codec_type,width,height:stream_disposition=attached_pic:format=duration", "-of", "json", file], ct));

    public static async Task CreatePlayableAsync(string source, string output, MediaProbe probe, Action<int> progress, CancellationToken ct)
    {
        var duration = probe.DurationSeconds;
        // "ultrafast": größte Geschwindigkeit, dafür größere Datei. Ungerade Maße werden für H.264 abgerundet.
        await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-i", source, "-map", "0:V:0", "-map", "0:a:0?", "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "23", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-movflags", "+faststart",
            Path.Combine(output, MediaFormats.PlayableCopy)], ct, Percent(progress, duration, 0, 1));
        // Ein fehlendes Vorschaubild macht die MP4 nicht unbrauchbar.
        try
        {
            await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-i", source, "-map", "0:V:0", "-vf", "thumbnail,scale=320:-2", "-frames:v", "1",
                Path.Combine(output, HlsLayout.Thumbnail)], ct);
        }
        catch (InvalidDataException) { Console.Error.WriteLine("Thumbnail.Skipped"); }
    }

    /// <summary>Schreibt Stufen und Master-Playlist nach <paramref name="output"/>; liefert die Anzahl der Stufen.</summary>
    /// <param name="rungFinished">Wird nach jeder fertigen Stufe aufgerufen, damit sie schon während der nächsten hochgeladen werden kann.</param>
    public static async Task<int> BuildHlsAsync(string source, string output, MediaProbe probe, HlsProfile profile, Action<int> progress,
        Func<string, Task>? rungFinished, CancellationToken ct)
    {
        var (width, height) = (probe.Width, probe.Height);
        var shortSide = Math.Min(width, height);
        var rungs = profile.Renditions.Where(rung => rung.Height <= shortSide).OrderByDescending(rung => rung.Height).ToList();
        if (rungs.Count == 0) rungs.Add(profile.Renditions.MinBy(rung => rung.Height)!);
        var preset = profile.Preset is "ultrafast" or "superfast" or "veryfast" or "faster" or "fast" or "medium" ? profile.Preset : "veryfast";
        var seconds = Math.Clamp(profile.SegmentSeconds, 2, 10);

        var duration = probe.DurationSeconds;
        var master = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n");
        for (var step = 0; step < rungs.Count; step++)
        {
            var (size, kbit, audio) = rungs[step];
            var folder = Directory.CreateDirectory(Path.Combine(output, "r" + size)).FullName;
            // Die kürzere Seite wird skaliert (auch Hochformat); kleine Quellen werden nicht vergrößert.
            var scaled = Math.Min(size, shortSide) / 2 * 2;
            var scale = width >= height ? $"scale=-2:{scaled}" : $"scale={scaled}:-2";
            await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-i", source, "-map", "0:V:0", "-map", "0:a:0?",
                "-vf", scale, "-c:v", "libx264", "-preset", preset, "-profile:v", "high", "-pix_fmt", "yuv420p",
                "-b:v", $"{kbit}k", "-maxrate", $"{kbit * 11 / 10}k", "-bufsize", $"{kbit * 2}k",
                "-force_key_frames", $"expr:gte(t,n_forced*{seconds})", "-sc_threshold", "0", "-c:a", "aac", "-b:a", $"{audio}k", "-ac", "2",
                "-f", "hls", "-hls_time", $"{seconds}", "-hls_playlist_type", "vod", "-hls_segment_type", "fmp4",
                "-hls_fmp4_init_filename", "init.mp4", "-hls_segment_filename", Path.Combine(folder, "seg%05d.m4s"), Path.Combine(folder, "index.m3u8")],
                ct, Percent(progress, duration, step, rungs.Count));
            if (rungFinished is not null) await rungFinished(folder);
            var factor = (double)scaled / shortSide;
            master.Append($"#EXT-X-STREAM-INF:BANDWIDTH={(kbit * 11 / 10 + (probe.HasAudio ? audio : 0)) * 1000},RESOLUTION={(int)Math.Round(width * factor / 2) * 2}x{(int)Math.Round(height * factor / 2) * 2}\nr{size}/index.m3u8\n");
        }
        await File.WriteAllTextAsync(Path.Combine(output, HlsLayout.MasterPlaylist), master.ToString(), ct);
        return rungs.Count;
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

    private static async Task<string> RunAsync(string program, string[] arguments, CancellationToken ct, Action<double>? progress = null)
    {
        if (progress is not null) arguments = ["-progress", "pipe:1", "-nostats", .. arguments];
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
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
