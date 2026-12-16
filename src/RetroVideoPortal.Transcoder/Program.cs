using System.Diagnostics;
using System.Text;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using RetroVideoPortal.Infrastructure.Security;
using RetroVideoPortal.Infrastructure.Storage;
using RetroVideoPortal.Core;
using RetroVideoPortal.Transcoder;

// Mit Befehl (rvp-worker register|run|...) arbeitet der Prozess als externer Worker.
if (args.Length > 0) return await Cli.RunAsync(args);

// Doppelklick bzw. Start ohne Angaben an einer Konsole: geführte Einrichtung. Container und Dienste haben keine interaktive Konsole.
if (Environment.GetEnvironmentVariable("Worker__PortalUrl") is not { Length: > 0 } && !Console.IsInputRedirected && !Console.IsOutputRedirected
    && Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") != "true")
{
    var code = await Cli.RunAsync(["setup"]);
    Console.Write("Zum Schließen die Eingabetaste drücken.");
    Console.ReadLine();
    return code;
}

// Mit Portaladresse arbeitet der Prozess als Worker über die API; sonst wie bisher direkt am Storage.
if (Environment.GetEnvironmentVariable("Worker__PortalUrl") is { Length: > 0 } portalUrl)
{
    using var stop = new CancellationTokenSource();
    using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, context => { context.Cancel = true; stop.Cancel(); });
    try
    {
        await new ApiWorker(new Uri(portalUrl.TrimEnd('/') + "/"),
            new FileIdentityStore(Environment.GetEnvironmentVariable("Worker__IdentityDirectory") ?? "/identity"),
            Environment.GetEnvironmentVariable("Worker__BootstrapFile") ?? "/bootstrap/local-worker.json",
            Environment.GetEnvironmentVariable("Worker__WorkDirectory") ?? "/work").RunAsync(stop.Token);
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    return 0;
}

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
        var output = work.CreateSubdirectory("out").FullName;
        await Conversion.CreatePlayableAsync(file, output, await Conversion.ProbeAsync(file, limit.Token), Report(target, "mp4"), limit.Token);
        var thumbnail = source.GetBlobClient(VideoThumbnails.BlobNameFor(input.Name));
        var bytes = File.Exists(Path.Combine(output, HlsLayout.Thumbnail)) ? await File.ReadAllBytesAsync(Path.Combine(output, HlsLayout.Thumbnail), limit.Token) : [];
        if (VideoThumbnails.IsJpeg(bytes) && !await thumbnail.ExistsAsync(limit.Token))
            await thumbnail.UploadAsync(BinaryData.FromBytes(bytes), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "image/jpeg" } }, limit.Token);
        await target.GetBlobClient(MediaFormats.PlayableCopy).UploadAsync(Path.Combine(output, MediaFormats.PlayableCopy), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "video/mp4" } }, limit.Token);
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
        var output = work.CreateSubdirectory("out").FullName;
        var rungs = await Conversion.BuildHlsAsync(file, output, await Conversion.ProbeAsync(file, limit.Token), HlsProfile.Legacy, new Conversion.HlsOptions(MultiRendition: false), Report(target, "hls"), limit.Token);
        // Master-Playlist zuletzt, erst dann gilt der Film als bereit.
        foreach (var path in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).OrderBy(x => x.EndsWith(HlsLayout.MasterPlaylist, StringComparison.Ordinal)))
        {
            var relative = Path.GetRelativePath(output, path).Replace('\\', '/');
            await target.GetBlobClient(relative).UploadAsync(path, new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = Conversion.ContentType(relative) } }, limit.Token);
        }
        Console.WriteLine($"Hls.Ready {name} Rungs {rungs.Rungs} Seconds {Stopwatch.GetElapsedTime(started).TotalSeconds:F0}");
    }
    catch (Exception e) { await MarkFailedAsync(target, e); }
    finally { work.Delete(recursive: true); }
}

// Höchstens alle fünf Sekunden melden; eine fehlgeschlagene Meldung bricht die Konvertierung nicht ab.
static Action<int> Report(BlobContainerClient target, string phase)
{
    var last = 0L;
    return percent =>
    {
        if (last != 0 && Stopwatch.GetElapsedTime(last) < TimeSpan.FromSeconds(5)) return;
        last = Stopwatch.GetTimestamp();
        _ = UploadAsync(target, HlsLayout.StatusBlob, Encoding.UTF8.GetBytes($"{phase} {percent}"), CancellationToken.None)
            .ContinueWith(x => x.Exception, TaskContinuationOptions.OnlyOnFaulted);
    };
}

static async Task UploadAsync(BlobContainerClient target, string name, byte[] content, CancellationToken ct) =>
    await target.GetBlobClient(name).UploadAsync(BinaryData.FromBytes(content), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = Conversion.ContentType(name) } }, ct);
