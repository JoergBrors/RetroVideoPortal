namespace RetroVideoPortal.Infrastructure.Storage;

/// <summary>Angenommene Uploadformate. WMV spielt kein Browser ab; der Konverter erzeugt dafür MP4 und HLS.</summary>
public static class MediaFormats
{
    public const string PlayableCopy = "play.mp4";

    private static readonly byte[] AsfHeader = [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];

    public static bool IsWmv(string name) => name.EndsWith(".wmv", StringComparison.OrdinalIgnoreCase);
    public static string Extension(string name) => IsWmv(name) ? ".wmv" : ".mp4";
    public static string ContentType(string name) => IsWmv(name) ? "video/x-ms-wmv" : "video/mp4";

    /// <summary>Prüft die Signatur des Containers, nicht Dateiname oder Browser-MIME.</summary>
    public static string Validate(string name, ReadOnlySpan<byte> header)
    {
        if (!IsWmv(name)) return Mp4BrandValidator.Validate(header);
        if (!header.StartsWith(AsfHeader)) throw new InvalidDataException("Die Datei ist kein gültiger WMV-/ASF-Container.");
        return "asf ";
    }
}
