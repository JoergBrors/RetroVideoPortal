using System.Diagnostics;
using System.Text;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using RetroVideoPortal.Infrastructure.Storage;

// Lokaler HLS-Konverter: liest fertige MP4-Versionen und legt je Film einen privaten Container an.
// Arbeitet ausschließlich mit einer Connection-String-Verbindung (Azurite); Azure ist nicht freigegeben.
var connection = Environment.GetEnvironmentVariable("Storage__ConnectionString") ?? "UseDevelopmentStorage=true";
if (!connection.Contains("UseDevelopmentStorage=true", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Der Konverter ist nur für den lokalen Entwicklungsspeicher freigegeben.");
    return 1;
}
var sourceContainerName = Environment.GetEnvironmentVariable("Storage__Containers__Finalized") ?? "videos-private";
var interval = TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("Hls__IntervalSeconds"), out var s) ? Math.Max(10, s) : 30);
var timeout = TimeSpan.FromMinutes(int.TryParse(Environment.GetEnvironmentVariable("Hls__TimeoutMinutes"), out var m) ? Math.Max(5, m) : 180);
var service = new BlobServiceClient(connection, new BlobClientOptions(BlobClientOptions.ServiceVersion.V2025_11_05));
var source = service.GetBlobContainerClient(sourceContainerName);

while (true)
{
    try
    {
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        if (await source.ExistsAsync())
            await foreach (var blob in source.GetBlobsAsync())
                if (blob.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) wanted[HlsLayout.ContainerFor(blob.Name)] = blob.Name;

        // Gelöschte Videos: nur selbst erzeugte Container (Präfix und Kennzeichnung) entfernen.
        await foreach (var item in service.GetBlobContainersAsync(BlobContainerTraits.Metadata, BlobContainerStates.None, HlsLayout.ContainerPrefix))
            if (!wanted.ContainsKey(item.Name) && item.Properties.Metadata?.ContainsKey(HlsLayout.SourceMetadata) == true)
            {
                await service.DeleteBlobContainerAsync(item.Name);
                Console.WriteLine($"Hls.Removed {item.Name}");
            }

        foreach (var (name, blobName) in wanted)
        {
            var target = service.GetBlobContainerClient(name);
            await target.CreateIfNotExistsAsync(PublicAccessType.None,
                new Dictionary<string, string> { [HlsLayout.SourceMetadata] = Convert.ToHexString(Encoding.UTF8.GetBytes(blobName)) });
            if (await target.GetBlobClient(HlsLayout.MasterPlaylist).ExistsAsync() || await target.GetBlobClient(HlsLayout.FailedMarker).ExistsAsync()) continue;
            await ConvertAsync(source.GetBlobClient(blobName), target, name);
        }
    }
    catch (Exception e) { Console.Error.WriteLine($"Hls.ScanFailed {e.GetType().Name}"); }
    await Task.Delay(interval);
}

async Task ConvertAsync(BlobClient input, BlobContainerClient target, string name)
{
    var work = Directory.CreateTempSubdirectory("hls-");
    var started = Stopwatch.GetTimestamp();
    try
    {
        using var limit = new CancellationTokenSource(timeout);
        var file = Path.Combine(work.FullName, "source.mp4");
        await input.DownloadToAsync(file, limit.Token);
        var probe = (await RunAsync("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=p=0", file], limit.Token)).Trim().Split(',');
        var (width, height) = (int.Parse(probe[0]), int.Parse(probe[1]));
        var shortSide = Math.Min(width, height);
        (int Size, int Kbit)[] ladder = [(1080, 5000), (720, 2800), (480, 1400), (360, 800)];
        var rungs = ladder.Where(rung => rung.Size <= shortSide).ToList();
        if (rungs.Count == 0) rungs.Add((360, 800));

        var master = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n");
        foreach (var (size, kbit) in rungs)
        {
            var folder = work.CreateSubdirectory("r" + size).FullName;
            // Die kürzere Seite wird skaliert (auch Hochformat); kleine Quellen werden nicht vergrößert.
            var scaled = Math.Min(size, shortSide) / 2 * 2;
            var scale = width >= height ? $"scale=-2:{scaled}" : $"scale={scaled}:-2";
            await RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-i", file, "-map", "0:v:0", "-map", "0:a:0?",
                "-vf", scale, "-c:v", "libx264", "-preset", "veryfast", "-profile:v", "high", "-pix_fmt", "yuv420p",
                "-b:v", $"{kbit}k", "-maxrate", $"{kbit * 11 / 10}k", "-bufsize", $"{kbit * 2}k",
                "-force_key_frames", "expr:gte(t,n_forced*4)", "-sc_threshold", "0", "-c:a", "aac", "-b:a", "128k", "-ac", "2",
                "-f", "hls", "-hls_time", "4", "-hls_playlist_type", "vod", "-hls_segment_type", "fmp4",
                "-hls_fmp4_init_filename", "init.mp4", "-hls_segment_filename", Path.Combine(folder, "seg%05d.m4s"), Path.Combine(folder, "index.m3u8")], limit.Token);
            var factor = (double)scaled / shortSide;
            master.Append($"#EXT-X-STREAM-INF:BANDWIDTH={(kbit * 11 / 10 + 128) * 1000},RESOLUTION={(int)Math.Round(width * factor / 2) * 2}x{(int)Math.Round(height * factor / 2) * 2}\nr{size}/index.m3u8\n");
        }
        foreach (var path in Directory.EnumerateFiles(work.FullName, "*", SearchOption.AllDirectories).Where(path => path != file))
            await UploadAsync(target, Path.GetRelativePath(work.FullName, path).Replace('\\', '/'), await File.ReadAllBytesAsync(path, limit.Token), limit.Token);
        // Zuletzt, erst jetzt gilt der Film als bereit.
        await UploadAsync(target, HlsLayout.MasterPlaylist, Encoding.UTF8.GetBytes(master.ToString()), limit.Token);
        Console.WriteLine($"Hls.Ready {name} Rungs {rungs.Count} Seconds {Stopwatch.GetElapsedTime(started).TotalSeconds:F0}");
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"Hls.Failed {name} {e.GetType().Name} {(e is InvalidDataException ? e.Message : "")}");
        // Markieren, damit eine defekte Datei nicht endlos neu versucht wird. Speicherfehler werden wiederholt.
        if (e is InvalidDataException or FormatException or IndexOutOfRangeException or OperationCanceledException)
            await UploadAsync(target, HlsLayout.FailedMarker, Encoding.UTF8.GetBytes(e.GetType().Name), CancellationToken.None);
    }
    finally { work.Delete(recursive: true); }
}

static async Task UploadAsync(BlobContainerClient target, string name, byte[] content, CancellationToken ct)
{
    var type = name.EndsWith(".m3u8", StringComparison.Ordinal) ? "application/vnd.apple.mpegurl" : name.EndsWith(".txt", StringComparison.Ordinal) ? "text/plain" : "video/mp4";
    await target.GetBlobClient(name).UploadAsync(BinaryData.FromBytes(content), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = type } }, ct);
}

static async Task<string> RunAsync(string program, string[] arguments, CancellationToken ct)
{
    var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var output = process.StandardOutput.ReadToEndAsync(ct);
    var error = process.StandardError.ReadToEndAsync(ct);
    try { await process.WaitForExitAsync(ct); }
    catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
    if (process.ExitCode != 0) throw new InvalidDataException($"{program} Exit {process.ExitCode}: {(await error).Split('\n')[0]}");
    return await output;
}
