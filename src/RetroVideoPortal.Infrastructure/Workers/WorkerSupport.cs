using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RetroVideoPortal.Infrastructure.Workers;

/// <summary>Ergebnis eines einzigen ffprobe-Aufrufs.</summary>
public sealed record MediaProbe(int Width, int Height, double DurationSeconds, bool HasAudio)
{
    /// <summary>
    /// Erwartet <c>-show_entries stream=codec_type,width,height:stream_disposition=attached_pic:format=duration -of json</c>.
    /// Eingebettete Titelbilder zählen nicht als Videospur.
    /// </summary>
    public static MediaProbe Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var streams = document.RootElement.TryGetProperty("streams", out var list) ? list.EnumerateArray().ToList() : [];
        var video = streams.FirstOrDefault(x => Type(x) == "video" && !IsCover(x));
        if (video.ValueKind == JsonValueKind.Undefined || !video.TryGetProperty("width", out var width) || !video.TryGetProperty("height", out var height)
            || width.GetInt32() <= 0 || height.GetInt32() <= 0)
            throw new InvalidDataException("Keine Videospur gefunden.");
        var duration = document.RootElement.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var text)
            && double.TryParse(text.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;
        return new(width.GetInt32(), height.GetInt32(), duration, streams.Any(x => Type(x) == "audio"));
    }

    private static string Type(JsonElement stream) => stream.TryGetProperty("codec_type", out var type) ? type.GetString() ?? "" : "";
    private static bool IsCover(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var disposition) && disposition.TryGetProperty("attached_pic", out var cover) && cover.GetInt32() == 1;
}

/// <summary>
/// Quelldateien eines Workers, einmal je Quellversion geladen. Der Schlüssel enthält Speicherort und ETag,
/// nie eine SAS. Benutzte Dateien werden nicht entfernt; sonst gelten Alters- und Größengrenze.
/// </summary>
public sealed class SourceCache(string directory, long maxBytes, TimeSpan maxAge)
{
    public long MaxBytes { get; set; } = maxBytes;
    public TimeSpan MaxAge { get; set; } = maxAge;

    private readonly Dictionary<string, SemaphoreSlim> _locks = [];
    private readonly Dictionary<string, int> _inUse = [];
    private readonly object _gate = new();

    public static string Key(Uri blobUrl, string etag) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(blobUrl.GetLeftPart(UriPartial.Path) + "\n" + etag.Trim('"'))))[..40].ToLowerInvariant();

    public sealed class Entry(SourceCache owner, string key, string path) : IDisposable
    {
        public string Path { get; } = path;
        public bool WasCached { get; init; }
        public void Dispose() { lock (owner._gate) owner._inUse[key] = Math.Max(0, owner._inUse.GetValueOrDefault(key) - 1); }
    }

    /// <summary>Nur eine bereits vollständige Datei, ohne Download; null, wenn keine da ist.</summary>
    public Entry? TryAcquire(string key, string extension)
    {
        var path = Path.Combine(directory, key + extension);
        lock (_gate)
        {
            if (!File.Exists(path)) return null;
            _inUse[key] = _inUse.GetValueOrDefault(key) + 1;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return new Entry(this, key, path) { WasCached = true };
        }
    }

    public async Task<Entry> AcquireAsync(string key, string extension, Func<string, Task> download, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, key + extension);
        SemaphoreSlim gate;
        lock (_gate)
        {
            if (!_locks.TryGetValue(key, out gate!)) _locks[key] = gate = new SemaphoreSlim(1, 1);
            _inUse[key] = _inUse.GetValueOrDefault(key) + 1;
        }
        await gate.WaitAsync(ct);
        try
        {
            var cached = File.Exists(path);
            if (cached) File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            else
            {
                var partial = path + ".part";
                try { await download(partial); File.Move(partial, path, overwrite: true); }
                catch { File.Delete(partial); throw; }
            }
            Evict();
            return new Entry(this, key, path) { WasCached = cached };
        }
        catch
        {
            lock (_gate) _inUse[key] = Math.Max(0, _inUse.GetValueOrDefault(key) - 1);
            throw;
        }
        finally { gate.Release(); }
    }

    /// <summary>Entfernt unbenutzte Dateien nach Alter, dann die ältesten bis zur Größengrenze.</summary>
    public void Evict()
    {
        if (!Directory.Exists(directory)) return;
        lock (_gate)
        {
            var files = new DirectoryInfo(directory).EnumerateFiles().Where(x => !x.Name.EndsWith(".part", StringComparison.Ordinal)).OrderBy(x => x.LastWriteTimeUtc).ToList();
            bool Busy(FileInfo file) => _inUse.GetValueOrDefault(Path.GetFileNameWithoutExtension(file.Name)) > 0;
            foreach (var file in files.Where(x => !Busy(x) && DateTime.UtcNow - x.LastWriteTimeUtc > MaxAge).ToList()) { file.Delete(); files.Remove(file); }
            var total = files.Sum(x => x.Length);
            foreach (var file in files.Where(x => !Busy(x)))
            {
                if (total <= MaxBytes) break;
                total -= file.Length;
                file.Delete();
            }
        }
    }
}
