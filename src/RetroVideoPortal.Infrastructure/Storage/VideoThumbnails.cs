namespace RetroVideoPortal.Infrastructure.Storage;

/// <summary>
/// Vorschaubilder sind kleine, vom Browser erzeugte JPEGs (keine Videodaten). Sie liegen neben der
/// Videoversion im finalen Container; der Blobname wird aus dem Videoblobnamen abgeleitet, damit
/// weder das Datenmodell noch Bestandsdaten migriert werden müssen.
/// </summary>
public static class VideoThumbnails
{
    public const int MaxBytes = 256 * 1024;

    public static string BlobNameFor(string videoBlobName)
    {
        if (string.IsNullOrWhiteSpace(videoBlobName)) throw new ArgumentException("Blobname fehlt.", nameof(videoBlobName));
        var slash = videoBlobName.LastIndexOf('/');
        var dot = videoBlobName.LastIndexOf('.');
        var stem = dot > slash ? videoBlobName[..dot] : videoBlobName;
        return stem + ".thumb.jpg";
    }

    /// <summary>Prüft nur Größe und JPEG-Signatur; das Bild wird serverseitig nicht dekodiert.</summary>
    public static bool IsJpeg(ReadOnlySpan<byte> data) =>
        data.Length is >= 4 and <= MaxBytes && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF &&
        data[^2] == 0xFF && data[^1] == 0xD9;
}
