using System.Diagnostics;
using System.Text;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using RetroVideoPortal.Infrastructure.Security;
using RetroVideoPortal.Infrastructure.Storage;

// HLS-Konverter: liest fertige MP4-Versionen und legt je Film einen privaten Container an.
// Er folgt dem im Portal gewählten Speichermodus (Datenverzeichnis des Portals, nur lesend).
var connection = Environment.GetEnvironmentVariable("Storage__ConnectionString") ?? "UseDevelopmentStorage=true";
var dataDirectory = Environment.GetEnvironmentVariable("DataDirectory") ?? "/data";
var azureAllowed = bool.TryParse(Environment.GetEnvironmentVariable("Hls__AzureEnabled"), out var allow) && allow;
var sourceContainerName = Environment.GetEnvironmentVariable("Storage__Containers__Finalized") ?? "videos-private";
var interval = TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("Hls__IntervalSeconds"), out var s) ? Math.Max(10, s) : 30);
var timeout = TimeSpan.FromMinutes(int.TryParse(Environment.GetEnvironmentVariable("Hls__TimeoutMinutes"), out var m) ? Math.Max(5, m) : 180);

// WMV zuerst schnell abspielbar machen; das läuft neben den länger dauernden Qualitätsstufen.
_ = Task.Run(QuickCopyLoopAsync);

while (true)
{
    try
    {
        // Je Durchlauf neu gelesen, damit ein Umschalten im Portal ohne Neustart gilt.
        var service = CreateService();
        if (service is null) { await Task.Delay(interval); continue; }
        var source = service.GetBlobContainerClient(sourceContainerName);
        // Ohne Quellcontainer wird nichts gelöscht.
        if (!await source.ExistsAsync()) { await Task.Delay(interval); continue; }
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        await foreach (var blob in source.GetBlobsAsync())
                if (blob.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || MediaFormats.IsWmv(blob.Name)) wanted[HlsLayout.ContainerFor(blob.Name)] = blob.Name;

        // Gelöschte Videos: nur selbst erzeugte Container (Präfix und Kennzeichnung) entfernen.
        await foreach (var item in service.GetBlobContainersAsync(BlobContainerTraits.Metadata, BlobContainerStates.None, HlsLayout.ContainerPrefix))
            if (!wanted.ContainsKey(item.Name) && item.Properties.Metadata?.ContainsKey(HlsLayout.SourceMetadata) == true)
            {
                await service.DeleteBlobContainerAsync(item.Name);
                Console.WriteLine($"Hls.Removed {item.Name}");
            }

        foreach (var (name, blobName) in wanted)
        {
            var target = await EnsureContainerAsync(service, name, blobName);
            // Bei WMV erst die schnelle MP4 abwarten.
            if (MediaFormats.IsWmv(blobName) && !await target.GetBlobClient(MediaFormats.PlayableCopy).ExistsAsync()) continue;
            if (await target.GetBlobClient(HlsLayout.MasterPlaylist).ExistsAsync() || await target.GetBlobClient(HlsLayout.FailedMarker).ExistsAsync()) continue;
            await ConvertAsync(source.GetBlobClient(blobName), source, target, name);
        }
    }
    catch (Exception e) { Console.Error.WriteLine($"Hls.ScanFailed {e.GetType().Name}"); }
    await Task.Delay(interval);
}

async Task QuickCopyLoopAsync()
{
    while (true)
    {
        try
        {
            var service = CreateService();
            var source = service?.GetBlobContainerClient(sourceContainerName);
            if (source is not null && await source.ExistsAsync())
                await foreach (var blob in source.GetBlobsAsync())
                {
                    if (!MediaFormats.IsWmv(blob.Name)) continue;
                    var target = await EnsureContainerAsync(service!, HlsLayout.ContainerFor(blob.Name), blob.Name);
                    if (await target.GetBlobClient(MediaFormats.PlayableCopy).ExistsAsync() || await target.GetBlobClient(HlsLayout.FailedMarker).ExistsAsync()) continue;
                    await QuickCopyAsync(source.GetBlobClient(blob.Name), source, target);
                }
        }
        catch (Exception e) { Console.Error.WriteLine($"Mp4.ScanFailed {e.GetType().Name}"); }
        await Task.Delay(interval);
    }
}

async Task QuickCopyAsync(BlobClient input, BlobContainerClient source, BlobContainerClient target)
{
    var work = Directory.CreateTempSubdirectory("mp4-");
    var started = Stopwatch.GetTimestamp();
    try
    {
        using var limit = new CancellationTokenSource(timeout);
        var file = Path.Combine(work.FullName, "source.wmv");
        await input.DownloadToAsync(file, limit.Token);
        var copy = Path.Combine(work.FullName, MediaFormats.PlayableCopy);
        var duration = await DurationAsync(file, limit.Token);
        // "ultrafast": größte Geschwindigkeit, dafür größere Datei. Ungerade Maße werden für H.264 abgerundet.
        await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-i", file, "-map", "0:V:0", "-map", "0:a:0?", "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2",
            "-c:v", "libx264", "-preset", "ultrafast", "-crf", "23", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k", "-ac", "2", "-movflags", "+faststart", copy], limit.Token, Report(target, "mp4", duration, 0, 1));
        var image = Path.Combine(work.FullName, "thumb.jpg");
        await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-i", file, "-map", "0:V:0", "-vf", "thumbnail,scale=320:-2", "-frames:v", "1", image], limit.Token);
        var thumbnail = source.GetBlobClient(VideoThumbnails.BlobNameFor(input.Name));
        var bytes = await File.ReadAllBytesAsync(image, limit.Token);
        if (VideoThumbnails.IsJpeg(bytes) && !await thumbnail.ExistsAsync(limit.Token))
            await thumbnail.UploadAsync(BinaryData.FromBytes(bytes), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "image/jpeg" } }, limit.Token);
        await target.GetBlobClient(MediaFormats.PlayableCopy).UploadAsync(copy, new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "video/mp4" } }, limit.Token);
        Console.WriteLine($"Mp4.Ready {target.Name} Seconds {Stopwatch.GetElapsedTime(started).TotalSeconds:F0}");
    }
    catch (Exception e) { await MarkFailedAsync(target, e); }
    finally { work.Delete(recursive: true); }
}

async Task<BlobContainerClient> EnsureContainerAsync(BlobServiceClient service, string name, string blobName)
{
    var target = service.GetBlobContainerClient(name);
    await target.CreateIfNotExistsAsync(PublicAccessType.None,
        new Dictionary<string, string> { [HlsLayout.SourceMetadata] = Convert.ToHexString(Encoding.UTF8.GetBytes(blobName)) });
    return target;
}

// Markieren, damit eine defekte Datei nicht endlos neu versucht wird. Speicherfehler werden wiederholt.
static async Task MarkFailedAsync(BlobContainerClient target, Exception e)
{
    Console.Error.WriteLine($"Hls.Failed {target.Name} {e.GetType().Name} {(e is InvalidDataException ? e.Message : "")}");
    if (e is InvalidDataException or FormatException or IndexOutOfRangeException or OperationCanceledException)
        await UploadAsync(target, HlsLayout.FailedMarker, Encoding.UTF8.GetBytes(e.GetType().Name), CancellationToken.None);
}

BlobServiceClient? CreateService()
{
    var configuration = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["DataDirectory"] = dataDirectory })
        .AddJsonFile(Path.Combine(dataDirectory, "admin-settings.json"), optional: true, reloadOnChange: false)
        .Build();
    var options = new BlobClientOptions(BlobClientOptions.ServiceVersion.V2025_11_05);
    if (!string.Equals(configuration["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase))
        return new BlobServiceClient(connection, options);
    if (!azureAllowed || configuration["Storage:BlobEndpoint"] is not { Length: > 0 } endpoint) return null;
    // Dieselben Schlüssel und derselbe Anwendungsname wie im Portal, um das Zertifikat zu entschlüsseln.
    var protection = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(dataDirectory, "protection-keys")),
        builder => builder.SetApplicationName("retroVideoPortal"));
    return new BlobServiceClient(new Uri(endpoint), new AzureStorageIdentityService(configuration, protection).CreateCredential(), options);
}

async Task ConvertAsync(BlobClient input, BlobContainerClient source, BlobContainerClient target, string name)
{
    var work = Directory.CreateTempSubdirectory("hls-");
    var started = Stopwatch.GetTimestamp();
    try
    {
        using var limit = new CancellationTokenSource(timeout);
        var file = Path.Combine(work.FullName, "source" + MediaFormats.Extension(input.Name));
        await input.DownloadToAsync(file, limit.Token);
        var probe = (await RunAsync("ffprobe", ["-v", "error", "-select_streams", "V:0", "-show_entries", "stream=width,height", "-of", "csv=p=0", file], limit.Token)).Trim().Split(',');
        var (width, height) = (int.Parse(probe[0]), int.Parse(probe[1]));
        var shortSide = Math.Min(width, height);
        (int Size, int Kbit)[] ladder = [(1080, 5000), (720, 2800), (480, 1400), (360, 800), (240, 350)];
        var rungs = ladder.Where(rung => rung.Size <= shortSide).ToList();
        if (rungs.Count == 0) rungs.Add((240, 350));

        var duration = await DurationAsync(file, limit.Token);
        var master = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n");
        foreach (var (size, kbit) in rungs)
        {
            var folder = work.CreateSubdirectory("r" + size).FullName;
            // Die kürzere Seite wird skaliert (auch Hochformat); kleine Quellen werden nicht vergrößert.
            var scaled = Math.Min(size, shortSide) / 2 * 2;
            var scale = width >= height ? $"scale=-2:{scaled}" : $"scale={scaled}:-2";
            await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-i", file, "-map", "0:V:0", "-map", "0:a:0?",
                "-vf", scale, "-c:v", "libx264", "-preset", "veryfast", "-profile:v", "high", "-pix_fmt", "yuv420p",
                "-b:v", $"{kbit}k", "-maxrate", $"{kbit * 11 / 10}k", "-bufsize", $"{kbit * 2}k",
                "-force_key_frames", "expr:gte(t,n_forced*4)", "-sc_threshold", "0", "-c:a", "aac", "-b:a", size <= 240 ? "64k" : "128k", "-ac", "2",
                "-f", "hls", "-hls_time", "4", "-hls_playlist_type", "vod", "-hls_segment_type", "fmp4",
                "-hls_fmp4_init_filename", "init.mp4", "-hls_segment_filename", Path.Combine(folder, "seg%05d.m4s"), Path.Combine(folder, "index.m3u8")], limit.Token, Report(target, "hls", duration, rungs.IndexOf((size, kbit)), rungs.Count));
            var factor = (double)scaled / shortSide;
            master.Append($"#EXT-X-STREAM-INF:BANDWIDTH={(kbit * 11 / 10 + (size <= 240 ? 64 : 128)) * 1000},RESOLUTION={(int)Math.Round(width * factor / 2) * 2}x{(int)Math.Round(height * factor / 2) * 2}\nr{size}/index.m3u8\n");
        }
        foreach (var path in Directory.EnumerateFiles(work.FullName, "*", SearchOption.AllDirectories).Where(path => path != file))
                await UploadAsync(target, Path.GetRelativePath(work.FullName, path).Replace('\\', '/'), await File.ReadAllBytesAsync(path, limit.Token), limit.Token);
        // Zuletzt, erst jetzt gilt der Film als bereit.
        await UploadAsync(target, HlsLayout.MasterPlaylist, Encoding.UTF8.GetBytes(master.ToString()), limit.Token);
        Console.WriteLine($"Hls.Ready {name} Rungs {rungs.Count} Seconds {Stopwatch.GetElapsedTime(started).TotalSeconds:F0}");
    }
    catch (Exception e) { await MarkFailedAsync(target, e); }
    finally { work.Delete(recursive: true); }
}

static async Task<double> DurationAsync(string file, CancellationToken ct) => double.TryParse(
    (await RunAsync("ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", file], ct)).Trim(),
    System.Globalization.CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;

// Höchstens alle fünf Sekunden melden; eine fehlgeschlagene Meldung bricht die Konvertierung nicht ab.
static Func<double, Task> Report(BlobContainerClient target, string phase, double duration, int step, int steps)
{
    var last = 0L;
    return async done =>
    {
        if (last != 0 && Stopwatch.GetElapsedTime(last) < TimeSpan.FromSeconds(5)) return;
        last = Stopwatch.GetTimestamp();
        var percent = (int)((step + (duration > 0 ? Math.Clamp(done / duration, 0, 1) : 0)) * 100 / steps);
        try { await UploadAsync(target, HlsLayout.StatusBlob, Encoding.UTF8.GetBytes($"{phase} {percent}"), CancellationToken.None); }
        catch (Azure.RequestFailedException) { }
    };
}

static async Task UploadAsync(BlobContainerClient target, string name, byte[] content, CancellationToken ct)
{
    var type = name.EndsWith(".m3u8", StringComparison.Ordinal) ? "application/vnd.apple.mpegurl" : name.EndsWith(".txt", StringComparison.Ordinal) ? "text/plain" : "video/mp4";
    await target.GetBlobClient(name).UploadAsync(BinaryData.FromBytes(content), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = type } }, ct);
}

static async Task<string> RunAsync(string program, string[] arguments, CancellationToken ct, Func<double, Task>? progress = null)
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
static async Task<string> ReadProgressAsync(StreamReader reader, Func<double, Task> progress, CancellationToken ct)
{
    while (await reader.ReadLineAsync(ct) is { } line)
        if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], out var microseconds))
            await progress(microseconds / 1_000_000d);
    return "";
}
