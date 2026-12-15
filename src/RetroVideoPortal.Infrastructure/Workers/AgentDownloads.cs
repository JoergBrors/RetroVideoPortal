using System.Security.Cryptography;

namespace RetroVideoPortal.Infrastructure.Workers;

public sealed record AgentPackage(string Rid, string Platform, string FileName, long Bytes, string Sha256, string Path);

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

    public IReadOnlyList<AgentPackage> List() => Known.Select(k => Find(k.Rid)).OfType<AgentPackage>().ToList();

    public AgentPackage? Find(string rid)
    {
        var known = Known.FirstOrDefault(k => k.Rid == rid);
        if (known.Rid is null || !System.IO.Directory.Exists(directory)) return null;
        var name = rid.StartsWith("win", StringComparison.Ordinal) ? "rvp-worker.exe" : "rvp-worker";
        var path = System.IO.Path.Combine(directory, rid, name);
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
        return new(rid, known.Platform, rid.StartsWith("win", StringComparison.Ordinal) ? $"rvp-worker-{rid}.exe" : $"rvp-worker-{rid}", info.Length, hash, path);
    }
}
