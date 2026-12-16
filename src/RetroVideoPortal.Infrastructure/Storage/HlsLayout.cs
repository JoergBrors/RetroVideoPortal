using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RetroVideoPortal.Infrastructure.Storage;

/// <summary>Gemeinsame Regeln von Konverter und Portal für die HLS-Ablage: ein privater Container je Film.</summary>
public static partial class HlsLayout
{
    public const string ContainerPrefix = "hls-";
    public const string MasterPlaylist = "master.m3u8";
    public const string FailedMarker = "failed.txt";
    /// <summary>Fortschrittsmeldung des Konverters: "mp4 42" oder "hls 17" (Prozent).</summary>
    public const string StatusBlob = "status.txt";

    /// <summary>Text für die Oberfläche. Eine veraltete Meldung gilt nicht mehr als laufend.</summary>
    public static (string Text, int? Percent) DescribeProgress(string? status, TimeSpan age, bool playable)
    {
        var parts = (status ?? "").Split(' ');
        var prefix = playable ? "Abspielbar. " : "";
        if (age > TimeSpan.FromMinutes(5) || parts.Length != 2 || !int.TryParse(parts[1], out var percent))
            return (prefix + "Wartet auf den Konverter", null);
        percent = Math.Clamp(percent, 0, 100);
        return (prefix + (parts[0] == "mp4" ? "MP4 wird erstellt: " : "Qualitätsstufen werden erstellt: ") + percent + " %", percent);
    }

    public const string SourceMetadata = "rvpsource";
    /// <summary>Zeiger im Grundcontainer auf den veröffentlichten Ausgabecontainer (nur das Portal schreibt ihn).</summary>
    public const string CurrentPointer = "current.txt";
    public const string PlayablePointer = "playable.txt";
    public const string Thumbnail = "thumb.jpg";

    /// <summary>Eigener Container je Job-Übernahme, damit ein Worker nur seine Ausgabe beschreiben kann.</summary>
    public static string GenerationContainerFor(string videoBlobName, string generation) =>
        ContainerFor(videoBlobName + "\n" + generation);

    /// <summary>Aus dem Blobnamen abgeleitet, damit weder Datenmodell noch Bestandsdaten geändert werden.</summary>
    public static string ContainerFor(string videoBlobName) =>
        ContainerPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(videoBlobName)))[..32].ToLowerInvariant();

    public static bool IsPlaylistPath(string path) => PlaylistPath().IsMatch(path);

    /// <summary>Ersetzt Init- und Segmentnamen einer Variantenliste durch absolute, signierte Blob-Adressen.</summary>
    public static string SignVariant(string playlist, string folder, Uri containerSas)
    {
        string Sign(string file)
        {
            if (!SegmentName().IsMatch(file)) throw new InvalidDataException("Unerwarteter Eintrag in der HLS-Playlist.");
            return containerSas.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" + folder + "/" + file + containerSas.Query;
        }
        var lines = playlist.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("#EXT-X-MAP:URI=\"", StringComparison.Ordinal))
                lines[i] = "#EXT-X-MAP:URI=\"" + Sign(lines[i].Split('"')[1]) + "\"";
            else if (lines[i].Length > 0 && lines[i][0] != '#') lines[i] = Sign(lines[i]);
        }
        return string.Join('\n', lines);
    }

    public static TimeSpan Duration(string variantPlaylist) => TimeSpan.FromSeconds(
        variantPlaylist.Split('\n').Where(line => line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            .Sum(line => double.TryParse(line[8..].Split(',')[0], CultureInfo.InvariantCulture, out var seconds) ? seconds : 0));

    [GeneratedRegex(@"^(master|r\d{3,4}/index)\.m3u8$")]
    private static partial Regex PlaylistPath();
    [GeneratedRegex(@"^(init\.mp4|seg\d{5}\.m4s)$")]
    private static partial Regex SegmentName();
}
