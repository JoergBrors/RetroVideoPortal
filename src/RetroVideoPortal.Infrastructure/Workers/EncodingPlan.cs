using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Workers;

public sealed record PlannedRung(string Name, int Height, int ScaledShortSide, int VideoKbps, int AudioKbps);

/// <summary>Bekannte H.264-Encoder. Nur diese Namen werden an FFmpeg weitergegeben, nie freie Eingaben.</summary>
public static class Encoders
{
    public const string Cpu = "libx264";
    /// <summary>Reihenfolge bei "auto": zuerst, was ohne Zusatzgeräte im Gerät steckt.</summary>
    public static readonly string[] HardwarePreference = ["h264_nvenc", "h264_videotoolbox", "h264_qsv", "h264_vaapi", "h264_amf"];

    public static bool IsKnown(string name) => name == Cpu || HardwarePreference.Contains(name);

    /// <summary>"auto" oder ein Name; unbekannte oder nicht bestandene Encoder führen zur CPU.</summary>
    public static string Choose(string? requested, IReadOnlyCollection<string> working)
    {
        requested = (requested ?? "auto").Trim().ToLowerInvariant();
        if (requested == "auto") return HardwarePreference.FirstOrDefault(working.Contains) ?? Cpu;
        return IsKnown(requested) && (requested == Cpu || working.Contains(requested)) ? requested : Cpu;
    }

    /// <summary>Namen aus der Ausgabe von <c>ffmpeg -encoders</c>.</summary>
    public static IReadOnlySet<string> Listed(string output) => output.ReplaceLineEndings("\n").Split('\n')
        .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        .Where(parts => parts.Length >= 2 && parts[0].StartsWith('V'))
        .Select(parts => parts[1]).ToHashSet(StringComparer.Ordinal);
}

/// <summary>Baut FFmpeg-Argumente. Reine Funktionen ohne Prozessstart, damit sie sich testen lassen.</summary>
public static class FfmpegArgs
{
    public static List<PlannedRung> SelectRungs(MediaProbe probe, HlsProfile profile)
    {
        var shortSide = Math.Min(probe.Width, probe.Height);
        // Keine Hochskalierung: nur Stufen bis zur kürzeren Seite der Quelle; sonst die kleinste in Originalgröße.
        var rungs = profile.Renditions.Where(r => r.Height <= shortSide).OrderByDescending(r => r.Height)
            .Select(r => new PlannedRung("r" + r.Height, r.Height, r.Height / 2 * 2, r.VideoKbps, r.AudioKbps)).ToList();
        if (rungs.Count == 0 && profile.Renditions.MinBy(r => r.Height) is { } smallest)
            rungs.Add(new("r" + smallest.Height, smallest.Height, shortSide / 2 * 2, smallest.VideoKbps, smallest.AudioKbps));
        return rungs;
    }

    public static string Preset(HlsProfile profile) =>
        profile.Preset is "ultrafast" or "superfast" or "veryfast" or "faster" or "fast" or "medium" ? profile.Preset : "veryfast";

    public static int SegmentSeconds(HlsProfile profile) => Math.Clamp(profile.SegmentSeconds, 2, 10);

    public static string Scale(MediaProbe probe, int scaledShortSide) =>
        probe.Width >= probe.Height ? $"scale=-2:{scaledShortSide}" : $"scale={scaledShortSide}:-2";

    /// <summary>Geräteinitialisierung vor dem Eingang.</summary>
    public static string[] Device(string encoder, string vaapiDevice) => encoder switch
    {
        "h264_qsv" => ["-init_hw_device", "qsv=hw", "-filter_hw_device", "hw"],
        "h264_vaapi" => ["-init_hw_device", $"vaapi=va:{vaapiDevice}", "-filter_hw_device", "va"],
        _ => []
    };

    /// <summary>Filteranhang, der die Bilder an den Encoder übergibt (nur für Encoder mit Gerätespeicher).</summary>
    public static string Upload(string encoder) => encoder switch
    {
        "h264_qsv" => "format=nv12,hwupload=extra_hw_frames=64",
        "h264_vaapi" => "format=nv12,hwupload",
        _ => ""
    };

    private static string WithUpload(string filter, string encoder) => Upload(encoder) is { Length: > 0 } up ? filter + "," + up : filter;

    public static string[] Rate(int kbps, int? index = null)
    {
        var s = index is null ? "" : ":" + index;
        return [$"-b:v{s}", $"{kbps}k", $"-maxrate{s}", $"{kbps * 11 / 10}k", $"-bufsize{s}", $"{kbps * 2}k"];
    }

    public static string[] Codec(string encoder, string preset) => encoder switch
    {
        "h264_nvenc" => ["-c:v", encoder, "-preset", "p4", "-profile:v", "high", "-pix_fmt", "yuv420p", "-forced-idr", "1"],
        "h264_qsv" => ["-c:v", encoder, "-preset", "veryfast", "-profile:v", "high"],
        "h264_vaapi" => ["-c:v", encoder, "-profile:v", "high"],
        "h264_amf" => ["-c:v", encoder, "-usage", "transcoding", "-quality", "balanced", "-profile:v", "high", "-pix_fmt", "yuv420p"],
        "h264_videotoolbox" => ["-c:v", encoder, "-profile:v", "high", "-pix_fmt", "yuv420p"],
        _ => ["-c:v", Encoders.Cpu, "-preset", preset, "-profile:v", "high", "-pix_fmt", "yuv420p"]
    };

    private static string[] HlsMuxer(int seconds) => ["-f", "hls", "-hls_time", $"{seconds}", "-hls_playlist_type", "vod",
        "-hls_segment_type", "fmp4", "-hls_fmp4_init_filename", "init.mp4"];

    private static string[] Keyframes(int seconds) => ["-force_key_frames", $"expr:gte(t,n_forced*{seconds})", "-sc_threshold", "0"];

    /// <summary>Alle Stufen in einem Prozess: Quelle einmal dekodieren, skalieren und kodieren. Arbeitsverzeichnis ist die Ausgabe.</summary>
    public static string[] MultiRendition(string source, MediaProbe probe, IReadOnlyList<PlannedRung> rungs, HlsProfile profile, string encoder, string vaapiDevice)
    {
        var n = rungs.Count;
        var chains = rungs.Select((r, i) => $"{(n == 1 ? "[0:V:0]" : $"[s{i}]")}{WithUpload(Scale(probe, r.ScaledShortSide), encoder)}[o{i}]");
        var split = n == 1 ? "" : $"[0:V:0]split={n}" + string.Concat(Enumerable.Range(0, n).Select(i => $"[s{i}]")) + ";";
        List<string> args = ["-nostdin", "-v", "error", .. Device(encoder, vaapiDevice), "-i", source,
            "-filter_complex", split + string.Join(";", chains)];
        for (var i = 0; i < n; i++) args.AddRange(["-map", $"[o{i}]"]);
        if (probe.HasAudio) for (var i = 0; i < n; i++) args.AddRange(["-map", "0:a:0"]);
        args.AddRange(Codec(encoder, Preset(profile)));
        for (var i = 0; i < n; i++) args.AddRange(Rate(rungs[i].VideoKbps, i));
        args.AddRange(Keyframes(SegmentSeconds(profile)));
        if (probe.HasAudio)
        {
            args.AddRange(["-c:a", "aac", "-ac", "2"]);
            for (var i = 0; i < n; i++) args.AddRange([$"-b:a:{i}", $"{rungs[i].AudioKbps}k"]);
        }
        args.AddRange(HlsMuxer(SegmentSeconds(profile)));
        args.AddRange(["-master_pl_name", "master.m3u8", "-var_stream_map",
            string.Join(' ', rungs.Select((r, i) => $"v:{i}" + (probe.HasAudio ? $",a:{i}" : "") + $",name:{r.Name}")),
            "-hls_segment_filename", "%v/seg%05d.m4s", "%v/index.m3u8"]);
        return [.. args];
    }

    /// <summary>Eine Stufe je Aufruf (Rückfall). Schreibt in <paramref name="folder"/>.</summary>
    public static string[] SingleRendition(string source, MediaProbe probe, PlannedRung rung, HlsProfile profile, string encoder, string vaapiDevice, string folder) =>
    [
        "-nostdin", "-v", "error", .. Device(encoder, vaapiDevice), "-i", source, "-map", "0:V:0", "-map", "0:a:0?",
        "-vf", WithUpload(Scale(probe, rung.ScaledShortSide), encoder), .. Codec(encoder, Preset(profile)), .. Rate(rung.VideoKbps),
        .. Keyframes(SegmentSeconds(profile)), "-c:a", "aac", "-b:a", $"{rung.AudioKbps}k", "-ac", "2",
        .. HlsMuxer(SegmentSeconds(profile)), "-hls_segment_filename", Path.Combine(folder, "seg%05d.m4s"), Path.Combine(folder, "index.m3u8")
    ];

    /// <summary>Kurzer Probelauf mit denselben Optionen wie ein echter Auftrag.</summary>
    public static string[] TestEncode(string encoder, string vaapiDevice) =>
    [
        "-nostdin", "-v", "error", .. Device(encoder, vaapiDevice), "-f", "lavfi", "-i", "color=c=black:s=256x256:r=25:d=1",
        "-vf", Upload(encoder) is { Length: > 0 } up ? up : "format=yuv420p", .. Codec(encoder, "ultrafast"), .. Rate(500), "-frames:v", "10", "-f", "null", "-"
    ];
}
