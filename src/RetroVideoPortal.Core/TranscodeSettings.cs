namespace RetroVideoPortal.Core;

/// <summary>Globale Einstellungen der Videokonvertierung (Abschnitte "Hls" und "Workers"). Nur gültige, begrenzte Werte.</summary>
public sealed record TranscodeSettings(
    WorkerMode Mode = WorkerMode.Local, bool Paused = false, string Profile = "Legacy",
    string CustomPreset = "veryfast", int CustomSegmentSeconds = 6, IReadOnlyList<HlsRendition>? CustomRenditions = null,
    string Encoder = "auto", int JobTimeoutMinutes = 180, int UploadParallelism = 4,
    int CacheSizeGb = 20, int MinFreeDiskGb = 5, int RetentionHours = 24,
    int HeartbeatSeconds = 15, int PollIntervalSeconds = 10, int Version = 0, SchedulingStrategy Strategy = SchedulingStrategy.Balanced,
    string TransferEndpoint = "");

/// <summary>Storage-Adresse für externe Worker: absolut, http/https, nie Loopback und nie ein einzelnes Wort wie "azurite".</summary>
public static class TransferAddress
{
    public static Uri? Parse(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && !uri.IsLoopback && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.AbsolutePath == "/"
        && (System.Net.IPAddress.TryParse(uri.Host, out _) || uri.Host.Contains('.')) ? uri : null;
}

public static class TranscodeProfiles
{
    public static readonly string[] Names = ["Fast", "Balanced", "Quality", "Legacy", "Custom"];
    public static readonly string[] Presets = ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium"];
    public static readonly int[] Heights = [2160, 1080, 720, 480, 360, 240];
    public static readonly IReadOnlyDictionary<int, int> DefaultKbps = new Dictionary<int, int>
        { [2160] = 16000, [1080] = 5000, [720] = 2800, [480] = 1400, [360] = 800, [240] = 350 };

    public static HlsRendition Rendition(int height, int? kbps = null) =>
        new(height, kbps ?? DefaultKbps[height], height <= 240 ? 64 : 128);

    private static HlsRendition[] Ladder(params int[] heights) => heights.Select(h => Rendition(h)).ToArray();

    public static IReadOnlyList<HlsRendition> DefaultCustom => Ladder(1080, 720, 480, 360);

    /// <summary>Das gewählte Profil als unveränderliche Momentaufnahme für einen Auftrag.</summary>
    public static HlsProfile Resolve(TranscodeSettings settings) => settings.Profile switch
    {
        "Fast" => new("Fast", "superfast", 8, Ladder(720, 360)),
        "Balanced" => new("Balanced", "veryfast", 6, Ladder(1080, 720, 480, 360)),
        "Quality" => new("Quality", "medium", 4, Ladder(1080, 720, 480, 360, 240)),
        "Custom" => new("Custom", settings.CustomPreset, settings.CustomSegmentSeconds,
            (settings.CustomRenditions is { Count: > 0 } custom ? custom : DefaultCustom).OrderByDescending(r => r.Height).ToArray()),
        _ => HlsProfile.Legacy
    };

    public static IReadOnlyList<string> Validate(TranscodeSettings s)
    {
        var errors = new List<string>();
        void Range(string name, int value, int min, int max) { if (value < min || value > max) errors.Add($"{name} muss zwischen {min} und {max} liegen."); }
        if (!Enum.IsDefined(s.Mode)) errors.Add("Unbekannte Betriebsart.");
        if (s.TransferEndpoint is { Length: > 0 } endpoint && TransferAddress.Parse(endpoint) is null)
            errors.Add("Die Storage-Adresse für externe Worker muss http(s)://Host:Port sein, ohne Pfad und nicht localhost.");
        if (!Enum.IsDefined(s.Strategy)) errors.Add("Unbekannte Strategie.");
        if (!Names.Contains(s.Profile)) errors.Add("Unbekanntes Profil.");
        if (!Presets.Contains(s.CustomPreset)) errors.Add("Unbekannte Geschwindigkeitsstufe (Preset).");
        if (s.Encoder != "auto" && !RetroVideoPortalEncoders.IsKnown(s.Encoder)) errors.Add("Unbekannter Encoder.");
        Range("Segmentlänge", s.CustomSegmentSeconds, 2, 10);
        Range("Zeitlimit je Auftrag (Minuten)", s.JobTimeoutMinutes, 5, 1440);
        Range("Parallele Uploads", s.UploadParallelism, 1, 16);
        Range("Cache-Größe (GB)", s.CacheSizeGb, 1, 10000);
        Range("Mindestens freier Speicher (GB)", s.MinFreeDiskGb, 0, 10000);
        Range("Aufbewahrung (Stunden)", s.RetentionHours, 1, 720);
        Range("Heartbeat (Sekunden)", s.HeartbeatSeconds, 5, 60);
        Range("Abfrageintervall (Sekunden)", s.PollIntervalSeconds, 2, 300);
        if (s.CustomRenditions is { } custom)
        {
            if (custom.Count is < 1 or > 6) errors.Add("Wählen Sie mindestens eine Qualitätsstufe.");
            if (custom.Select(r => r.Height).Distinct().Count() != custom.Count) errors.Add("Qualitätsstufen dürfen nicht doppelt vorkommen.");
            foreach (var r in custom)
            {
                if (!Heights.Contains(r.Height)) errors.Add($"Unbekannte Stufe {r.Height}p.");
                if (r.VideoKbps is < 100 or > 50000) errors.Add($"Bitrate für {r.Height}p muss zwischen 100 und 50000 kbit/s liegen.");
                if (r.AudioKbps is < 32 or > 320) errors.Add($"Audiobitrate für {r.Height}p muss zwischen 32 und 320 kbit/s liegen.");
            }
        }
        return errors;
    }
}

/// <summary>Die Namen der erlaubten Encoder; die Core-Schicht kennt die Infrastruktur nicht.</summary>
public static class RetroVideoPortalEncoders
{
    public static bool IsKnown(string name) => name is "libx264" or "h264_nvenc" or "h264_videotoolbox" or "h264_qsv" or "h264_vaapi" or "h264_amf";
}
