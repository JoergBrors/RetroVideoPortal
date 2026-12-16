using System.Security.Cryptography;

namespace RetroVideoPortal.Infrastructure.Workers;

public sealed record AgentPackage(string Rid, string Platform, string FileName, long Bytes, string Sha256, string Path, string Version = "");

/// <summary>
/// Liefert die vorab gebauten, eigenständigen Worker-Dateien (scripts/worker/publish.*) aus einem Verzeichnis. Nur bekannte Plattformkennungen;
/// es gibt keinen freien Pfad vom Client. Die Dateien enthalten keine Geheimnisse; die Anmeldung geschieht erst mit dem Registrierungscode.
/// </summary>
public sealed class AgentDownloads(string directory)
{
    public static readonly (string Rid, string Platform)[] Known =
    [
        ("win-x64", "Windows x64"), ("win-arm64", "Windows ARM64"), ("osx-arm64", "macOS Apple Silicon"),
        ("osx-x64", "macOS Intel"), ("linux-x64", "Linux x64"), ("linux-arm64", "Linux ARM64")
    ];

    private readonly Dictionary<string, (long Length, DateTime Written, string Hash)> _hashes = [];

    public string Directory => directory;

    private const string TraySuffix = "-tray";

    public IReadOnlyList<AgentPackage> List() => Known.SelectMany(k => new[] { Find(k.Rid), Find(k.Rid + TraySuffix) }).OfType<AgentPackage>().ToList();

    // Die Veröffentlichungsskripte legen die Version daneben ab; fremde Plattformdateien lassen sich nicht befragen.
    private static string ReadVersion(string folder)
    {
        try
        {
            var text = File.ReadLines(System.IO.Path.Combine(folder, "version.txt")).FirstOrDefault()?.Trim() ?? "";
            return text.Length <= 40 ? text : text[..40];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    public AgentPackage? Find(string rid)
    {
        var tray = rid.EndsWith(TraySuffix, StringComparison.Ordinal);
        var platform = tray ? rid[..^TraySuffix.Length] : rid;
        var known = Known.FirstOrDefault(k => k.Rid == platform);
        if (known.Rid is null || !System.IO.Directory.Exists(directory)) return null;
        var windows = platform.StartsWith("win", StringComparison.Ordinal);
        var program = tray ? "rvp-worker-tray" : "rvp-worker";
        var path = System.IO.Path.Combine(directory, platform, windows ? program + ".exe" : program);
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        string hash;
        lock (_hashes)
        {
            if (!_hashes.TryGetValue(path, out var cached) || cached.Length != info.Length || cached.Written != info.LastWriteTimeUtc)
            {
                using var stream = info.OpenRead();
                cached = (info.Length, info.LastWriteTimeUtc, Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
                _hashes[path] = cached;
            }
            hash = cached.Hash;
        }
        var download = $"{program}-{platform}" + (windows ? ".exe" : "");
        return new(rid, tray ? $"{known.Platform} – Tray/Menüleiste" : known.Platform, download, info.Length, hash, path, ReadVersion(System.IO.Path.GetDirectoryName(path)!));
    }
}
