using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Transcoder;

/// <summary>Worker, der Aufträge über die Portal-API holt. Er kennt weder Portaldaten noch Storage-Schlüssel.</summary>
public sealed partial class ApiWorker(Uri portal, IIdentityStore identities, string? bootstrapFile, string workDirectory)
{
    private sealed record Bootstrap(string WorkerId, string Code);
    private sealed record Claim(string JobId, string JobType, long FencingToken);
    private sealed record Instructions(string SourceBlob, string SourceETag, string ConfigurationSnapshot);
    private sealed record Credentials(Uri SourceUrl, Uri OutputUrl);

    private readonly HttpClient _http = new() { BaseAddress = portal, Timeout = TimeSpan.FromMinutes(2) };
    // Globale Werte vom Portal ersetzen die Startwerte; Grenzen aus der Umgebung des Workers behalten Vorrang.
    private volatile Settings _global = new();
    private sealed record Settings(int HeartbeatSeconds = 0, int PollIntervalSeconds = 0, string Encoder = "auto", int UploadParallelism = 16,
        int CacheSizeGb = 10_000, int MinFreeDiskGb = 0, int RetentionHours = 720, int JobTimeoutMinutes = 1440);
    private readonly TimeSpan _pollStart = Seconds("WORKER_POLL_INTERVAL_SECONDS", 10, 2, 300);
    private readonly TimeSpan _heartbeatStart = Seconds("WORKER_HEARTBEAT_SECONDS", 15, 5, 60);
    private TimeSpan _poll => _global.PollIntervalSeconds > 0 ? TimeSpan.FromSeconds(_global.PollIntervalSeconds) : _pollStart;
    private TimeSpan _heartbeat => _global.HeartbeatSeconds > 0 ? TimeSpan.FromSeconds(_global.HeartbeatSeconds) : _heartbeatStart;
    private readonly int _timeoutLimitMinutes = int.TryParse(Environment.GetEnvironmentVariable("Hls__TimeoutMinutes"), out var m) ? Math.Max(5, m) : 180;
    private TimeSpan _timeout => TimeSpan.FromMinutes(Math.Min(_timeoutLimitMinutes, _global.JobTimeoutMinutes));
    private static int Number(string name, int fallback, int min, int max) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? Math.Clamp(value, min, max) : fallback;

    private readonly string _name = Environment.GetEnvironmentVariable("WORKER_NAME") is { Length: > 0 } name ? name : Environment.MachineName;
    private readonly int _maxJobs = Number("WORKER_MAX_JOBS", 1, 1, 8);
    private readonly int _uploadsLimit = Number("WORKER_UPLOAD_PARALLELISM", 4, 1, 16);
    private int _uploads => Math.Min(_uploadsLimit, _global.UploadParallelism);
    private readonly int _minFreeGbLimit = Number("WORKER_MIN_FREE_DISK_GB", 5, 0, 10_000);
    private long _minFreeBytes => Math.Max(_minFreeGbLimit, _global.MinFreeDiskGb) * 1024L * 1024 * 1024;
    private readonly int _cacheGbLimit = Number("WORKER_CACHE_SIZE_GB", 20, 1, 10_000);
    private readonly int _retentionLimit = Number("WORKER_CACHE_RETENTION_HOURS", 24, 1, 720);
    private readonly SourceCache _cache = new(Path.Combine(workDirectory, "cache"), Number("WORKER_CACHE_SIZE_GB", 20, 1, 10_000) * 1024L * 1024 * 1024,
        TimeSpan.FromHours(Number("WORKER_CACHE_RETENTION_HOURS", 24, 1, 720)));
    private readonly string _encoderLimit = Environment.GetEnvironmentVariable("WORKER_ENCODER") ?? "auto";
    // Ein fest gesetzter Encoder des Workers gilt vor dem globalen Wunsch.
    private string _requestedEncoder => _encoderLimit != "auto" ? _encoderLimit : _global.Encoder;
    private readonly bool _multiRendition = !string.Equals(Environment.GetEnvironmentVariable("WORKER_HLS_MODE"), "sequential", StringComparison.OrdinalIgnoreCase);
    private readonly string _vaapiDevice = Environment.GetEnvironmentVariable("WORKER_VAAPI_DEVICE") ?? "/dev/dri/renderD128";
    private List<string> _working = [Encoders.Cpu];
    private int _active;
    /// <summary>Status und Ereignisse für Tray, Statusdatei und Benachrichtigungen.</summary>
    public WorkerActivity Activity { get; init; } = new();
    private string? _problem;
    private SystemMetrics? _metrics;
    private readonly SemaphoreSlim _registering = new(1, 1);
    private WorkerIdentity? _identity;

    private static TimeSpan Seconds(string name, int fallback, int min, int max) =>
        TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? Math.Clamp(value, min, max) : fallback);

    public async Task RunAsync(CancellationToken ct)
    {
        // Reste eines abgebrochenen Laufs verwerfen.
        foreach (var directory in Directory.EnumerateDirectories(workDirectory, "job-*")) Directory.Delete(directory, recursive: true);
        Directory.CreateDirectory(Path.Combine(workDirectory, "cache"));
        foreach (var partial in Directory.EnumerateFiles(Path.Combine(workDirectory, "cache"), "*.part")) File.Delete(partial);
        // Der zweite Kanal nimmt nur die schnelle MP4, damit sie nicht hinter einer langen Konvertierung wartet.
        // Echte Probeläufe statt Annahmen; ohne Treiber oder Gerät bleibt die CPU.
        try { _working = await Conversion.DetectEncodersAsync(_vaapiDevice, ct); }
        catch (System.ComponentModel.Win32Exception)
        {
            // Ohne ffmpeg kann der Agent keine Aufträge bearbeiten; er meldet sich trotzdem, damit das Portal den Grund zeigt.
            _problem = "ffmpeg/ffprobe nicht gefunden (FFMPEG_PATH oder register --ffmpeg setzen)";
            _working = [];
            Console.Error.WriteLine($"Worker.ToolsMissing {_problem}");
        }
        Console.WriteLine($"Worker.Encoders {string.Join(',', _working)} Selected {Encoders.Choose(_requestedEncoder, _working)}");
        _metrics = new SystemMetrics(workDirectory, () => Volatile.Read(ref _active), _maxJobs, CacheMegabytes);
        Activity.Environment(string.Join(',', _working), _problem);
        var loops = new List<Task> { HeartbeatLoopAsync(ct) };
        if (_problem is null)
        {
            loops.Add(ClaimLoopAsync(["mp4"], ct));
            for (var slot = 0; slot < _maxJobs; slot++) loops.Add(ClaimLoopAsync(["hls", "mp4", "frames"], ct));
        }
        await Task.WhenAll(loops);
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var sample = _metrics is null ? null : _metrics.Sample() with { Problem = _problem };
                Activity.Sampled(sample);
                using var response = await SendAsync("heartbeat", new { platform = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, version = BuildInfo.Report, encoders = string.Join(',', _working), name = _name, metrics = sample }, ct);
                Activity.Connection(response?.IsSuccessStatusCode == true);
                // Für den Container-Healthcheck.
                if (response?.IsSuccessStatusCode == true)
                {
                    await File.WriteAllTextAsync(Path.Combine(workDirectory, "heartbeat"), "", ct);
                    await RefreshConfigurationAsync(ct);
                    StartCommand(await response.Content.ReadFromJsonAsync<HeartbeatReply>(PortalJson, ct), ct);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { Console.Error.WriteLine($"Worker.HeartbeatFailed {e.GetType().Name}"); Activity.Connection(false); }
            await Task.Delay(_heartbeat, ct);
        }
    }

    private async Task RefreshConfigurationAsync(CancellationToken ct)
    {
        using var response = await SendAsync("configuration", null, ct);
        if (response is not { IsSuccessStatusCode: true }) return;
        var configuration = await response.Content.ReadFromJsonAsync<Settings>(new JsonSerializerOptions(JsonSerializerDefaults.Web), ct);
        if (configuration is null) return;
        _global = configuration;
        _cache.MaxBytes = Math.Min(_cacheGbLimit, configuration.CacheSizeGb) * 1024L * 1024 * 1024;
        _cache.MaxAge = TimeSpan.FromHours(Math.Min(_retentionLimit, configuration.RetentionHours));
    }

    private async Task ClaimLoopAsync(string[] jobTypes, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Activity.Paused) { await Task.Delay(TimeSpan.FromSeconds(2), ct); continue; }
                // Zu wenig freier Platz: keine neuen Aufträge, bis wieder Platz ist.
                if (FreeBytes() < _minFreeBytes) { _cache.Evict(); await Task.Delay(_poll, ct); continue; }
                using var response = await SendAsync("jobs/claim", new { jobTypes }, ct);
                if (response?.StatusCode == HttpStatusCode.OK)
                {
                    await RunJobAsync((await response.Content.ReadFromJsonAsync<Claim>(ct))!, ct);
                    continue;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { Console.Error.WriteLine($"Worker.ClaimFailed {e.GetType().Name}"); }
            await Task.Delay(_poll + TimeSpan.FromMilliseconds(Random.Shared.Next(1000)), ct);
        }
    }

    private double? CacheMegabytes()
    {
        try { return Directory.EnumerateFiles(Path.Combine(workDirectory, "cache")).Sum(f => new FileInfo(f).Length) / 1048576.0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private long FreeBytes() { try { return new DriveInfo(workDirectory).AvailableFreeSpace; } catch (ArgumentException) { return long.MaxValue; } }

    private async Task RunJobAsync(Claim claim, CancellationToken stopping)
    {
        Interlocked.Increment(ref _active);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(_timeout);
        var work = Directory.CreateDirectory(Path.Combine(workDirectory, $"job-{claim.JobId}-{claim.FencingToken}"));
        var path = $"jobs/{claim.JobId}";
        var token = new { fencingToken = claim.FencingToken };
        var percent = 0;
        var phase = "Downloading";
        var detail = "";
        double? duration = null;
        Activity.JobStarted(claim.JobId, claim.JobType);
        // Ein Sammelpunkt für Portalmeldung und lokale Anzeige.
        (string, string) State() { var s = (Volatile.Read(ref phase), Volatile.Read(ref detail)); Activity.JobUpdate(claim.JobId, s.Item1, Volatile.Read(ref percent), s.Item2, duration); return s; }
        using var done = new CancellationTokenSource();
        var reporting = ReportLoopAsync(path, claim, () => Volatile.Read(ref percent), State, limit, done.Token);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            using (await ExpectAsync(await SendAsync($"{path}/start", token, limit.Token))) { }
            Instructions job;
            using (var response = await ExpectAsync(await SendAsync($"{path}/instructions?fencingToken={claim.FencingToken}", null, limit.Token)))
                job = (await response.Content.ReadFromJsonAsync<Instructions>(limit.Token))!;
            Credentials credentials;
            using (var response = await ExpectAsync(await SendAsync($"{path}/credentials", token, limit.Token)))
                credentials = (await response.Content.ReadFromJsonAsync<Credentials>(limit.Token))!;

            var options = new BlobClientOptions(BlobClientOptions.ServiceVersion.V2025_11_05);
            // Je Quellversion nur ein Download; die zweite Stufe eines WMV-Films nutzt die Datei weiter.
            var sourceUrl = new BlobClient(credentials.SourceUrl, options);
            if (claim.JobType == "frames")
            {
                Volatile.Write(ref phase, "ExtractingFrames");
                await ExtractFramesAsync(job, sourceUrl, new BlobContainerClient(credentials.OutputUrl, options), work.FullName,
                    (done, total) => { Volatile.Write(ref percent, done * 100 / total); Volatile.Write(ref detail, $"Bild {done} von {total}"); }, limit.Token);
                using (await ExpectAsync(await SendAsync($"{path}/complete", token, limit.Token))) { }
                Activity.JobFinished(claim.JobId, true, $"Einzelbilder in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:F0} s.");
                return;
            }
            using var source = await _cache.AcquireAsync(SourceCache.Key(credentials.SourceUrl, job.SourceETag), MediaFormats.Extension(job.SourceBlob),
                partial => sourceUrl.DownloadToAsync(partial, new BlobDownloadToOptions { Conditions = new BlobRequestConditions { IfMatch = new ETag($"\"{job.SourceETag}\"") } }, limit.Token), limit.Token);
            var downloaded = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            Volatile.Write(ref phase, "Analyzing");

            var probe = await Conversion.ProbeAsync(source.Path, limit.Token);
            duration = probe.DurationSeconds;
            var mediaInfo = $"{probe.Width}x{probe.Height}, {TimeSpan.FromSeconds(probe.DurationSeconds):hh\\:mm\\:ss}";
            var output = work.CreateSubdirectory("out").FullName;
            var container = new BlobContainerClient(credentials.OutputUrl, options);
            var uploads = new List<Task>();
            var sent = new HashSet<string>(StringComparer.Ordinal);
            var slots = new SemaphoreSlim(_uploads);
            async Task UploadAsync(string file)
            {
                var name = Path.GetRelativePath(output, file).Replace('\\', '/');
                await slots.WaitAsync(limit.Token);
                try { await container.GetBlobClient(name).UploadAsync(file, new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = Conversion.ContentType(name) } }, limit.Token); }
                finally { slots.Release(); }
            }
            var encoder = Encoders.Cpu;
            var mode = "playable";
            Volatile.Write(ref phase, claim.JobType == "mp4" ? "CreatingPlayableMp4" : "EncodingHls");
            Volatile.Write(ref detail, $"Quelle {mediaInfo}; Cache {(source.WasCached ? "Treffer" : "Download")}");
            if (claim.JobType == "mp4") await Conversion.CreatePlayableAsync(source.Path, output, probe, x => Volatile.Write(ref percent, x), limit.Token);
            else
            {
                var profile = job.ConfigurationSnapshot.Length > 0 ? JsonSerializer.Deserialize<HlsProfile>(job.ConfigurationSnapshot)! : HlsProfile.Legacy;
                var hlsOptions = new Conversion.HlsOptions(Encoders.Choose(_requestedEncoder, _working), _multiRendition, _vaapiDevice);
                var encoding = Conversion.BuildHlsAsync(source.Path, output, probe, profile, hlsOptions, x => Volatile.Write(ref percent, x), limit.Token);
                // Abgeschlossene Segmente laufen schon während der Kodierung hoch; das jeweils neueste kann noch unvollständig sein.
                while (!encoding.IsCompleted)
                {
                    await Task.WhenAny(encoding, Task.Delay(TimeSpan.FromSeconds(2), limit.Token));
                    var (speed, _) = WorkerActivity.Estimate(Volatile.Read(ref percent), duration, System.Diagnostics.Stopwatch.GetElapsedTime(started) - downloaded);
                    Volatile.Write(ref detail, $"Quelle {mediaInfo}; {hlsOptions.Encoder}{(speed is { } x ? $" {x:0.0}× Echtzeit" : "")}; Segmente hochgeladen {uploads.Count(t => t.IsCompletedSuccessfully)}/{sent.Count}");
                    State();
                    foreach (var folder in Directory.Exists(output) ? Directory.EnumerateDirectories(output) : [])
                        foreach (var segment in Directory.EnumerateFiles(folder, "seg*.m4s").OrderBy(x => x, StringComparer.Ordinal).SkipLast(1))
                            if (!encoding.IsCompleted && sent.Add(segment)) uploads.Add(UploadAsync(segment));
                }
                var result = await encoding;
                (encoder, mode) = (result.Encoder, result.Mode);
            }
            var encoded = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            Volatile.Write(ref phase, "UploadingSegments");
            Volatile.Write(ref detail, $"{encoder}; Restdateien werden hochgeladen");
            // Alles Übrige, die Master-Playlist zuletzt: erst danach ist die Ausgabe vollständig.
            var rest = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Where(x => !sent.Contains(x))
                .OrderBy(x => x.EndsWith(HlsLayout.MasterPlaylist, StringComparison.Ordinal)).ToList();
            await Task.WhenAll(uploads);
            await Task.WhenAll(rest.Where(x => !x.EndsWith(HlsLayout.MasterPlaylist, StringComparison.Ordinal)).Select(UploadAsync));
            foreach (var master in rest.Where(x => x.EndsWith(HlsLayout.MasterPlaylist, StringComparison.Ordinal))) await UploadAsync(master);
            Volatile.Write(ref phase, "Validating");
            State();
            using (await ExpectAsync(await SendAsync($"{path}/complete", token, limit.Token))) { }
            Activity.JobFinished(claim.JobId, true, $"{claim.JobType} in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:F0} s mit {encoder}.");
            Console.WriteLine($"Job.Completed {claim.JobId} Type {claim.JobType} Encoder {encoder} Mode {mode} Cached {source.WasCached} DownloadSeconds {downloaded.TotalSeconds:F0} EncodedAtSeconds {encoded.TotalSeconds:F0} TotalSeconds {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:F0}");
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            // Defekte Dateien nicht wiederholen; Storage- und Netzfehler schon.
            var retry = e is not (InvalidDataException or ReadLimitExceededException or FormatException or IndexOutOfRangeException);
            var error = e is RequestFailedException failed ? $"Storage{failed.Status}" : e.GetType().Name;
            Console.Error.WriteLine($"Job.Failed {claim.JobId} {error} {(e is InvalidDataException ? e.Message : "")}");
            Activity.JobFinished(claim.JobId, false, $"{claim.JobType}: {error}{(retry ? " (wird wiederholt)" : "")}");
            using var _ = await SendAsync($"{path}/fail", new { fencingToken = claim.FencingToken, error, retry }, stopping);
        }
        finally
        {
            done.Cancel();
            await reporting;
            Interlocked.Decrement(ref _active);
            work.Delete(recursive: true);
        }
    }

    // Cache nutzen, sonst gezielt lesen; vollständig laden nur, wenn der Auftrag das ausdrücklich erlaubt.
    private async Task ExtractFramesAsync(Instructions job, BlobClient blob, BlobContainerClient output, string work, Action<int, int> progress, CancellationToken ct)
    {
        var plan = JsonSerializer.Deserialize<FramePlan>(job.ConfigurationSnapshot)!;
        var match = new BlobRequestConditions { IfMatch = new ETag($"\"{job.SourceETag}\"") };
        var key = SourceCache.Key(blob.Uri, job.SourceETag);
        var extension = MediaFormats.Extension(job.SourceBlob);
        var folder = Path.Combine(work, "frames");
        int Count(double seconds) => FrameCounts.For(seconds, plan.Profile, plan.MaxFrames);
        FrameManifest manifest;
        using (var cached = _cache.TryAcquire(key, extension)
            ?? (plan.AllowFullDownload ? await _cache.AcquireAsync(key, extension, partial => blob.DownloadToAsync(partial, new BlobDownloadToOptions { Conditions = match }, ct), ct) : null))
        {
            if (cached is not null)
            {
                var size = new FileInfo(cached.Path).Length;
                manifest = await FrameExtraction.RunAsync(cached.Path, plan, folder, size, Count, progress, ct);
                if (!cached.WasCached) manifest = manifest with { Metrics = manifest.Metrics with { CacheHit = false } };
                else manifest = manifest with { Metrics = manifest.Metrics with { SourceBytesRead = 0 } };
            }
            else
            {
                var length = (await blob.GetPropertiesAsync(match, ct)).Value.ContentLength;
                await using var proxy = new RangeProxy(length, plan.MaxSourceBytes, plan.MaxRangeRequests, async (offset, count, token) =>
                    (await blob.DownloadContentAsync(new BlobDownloadOptions { Range = new HttpRange(offset, count), Conditions = match }, token)).Value.Content.ToArray());
                try { manifest = await FrameExtraction.RunAsync(proxy.Url, plan, folder, length, Count, progress, ct); }
                catch (InvalidDataException) when (proxy.LimitExceeded) { throw new ReadLimitExceededException(); }
                if (proxy.LimitExceeded) throw new ReadLimitExceededException();
                manifest = manifest with { Metrics = manifest.Metrics with { CacheHit = false, SourceBytesRead = proxy.BytesRead, RangeRequestCount = proxy.Requests } };
            }
        }
        foreach (var frame in manifest.Frames)
            await output.GetBlobClient(frame.Blob).UploadAsync(Path.Combine(folder, frame.Blob), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "image/jpeg" } }, ct);
        // Das Manifest zuletzt: erst damit ist der Satz vollständig.
        await output.GetBlobClient("manifest.json").UploadAsync(BinaryData.FromObjectAsJson(manifest), new BlobUploadOptions(), ct);
    }

    // Meldet unabhängig von FFmpeg und verlängert dabei die Lease; verliert der Worker sie, bricht er ab.
    private async Task ReportLoopAsync(string path, Claim claim, Func<int> percent, Func<(string Phase, string Detail)> state, CancellationTokenSource job, CancellationToken done)
    {
        while (true)
        {
            try
            {
                for (var i = 0; i < 5; i++) { await Task.Delay(TimeSpan.FromSeconds(1), done); state(); }
                using var response = await SendAsync($"{path}/progress", new { fencingToken = claim.FencingToken, stage = claim.JobType, progress = percent(), phase = state().Phase, detail = state().Detail }, done);
                if (response?.StatusCode == HttpStatusCode.Conflict) { job.Cancel(); return; }
            }
            catch (OperationCanceledException) { return; }
            catch (HttpRequestException) { }
        }
    }

    private static async Task<HttpResponseMessage> ExpectAsync(HttpResponseMessage? response)
    {
        if (response is { IsSuccessStatusCode: true }) return response;
        var status = response is null ? "NotRegistered" : ((int)response.StatusCode).ToString();
        response?.Dispose();
        await Task.CompletedTask;
        throw new HttpRequestException($"Portal {status}");
    }

    /// <summary>POST mit Inhalt, GET ohne. Wartet bei 429 gemäß Retry-After; null, solange nicht registriert.</summary>
    private async Task<HttpResponseMessage?> SendAsync(string path, object? body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (await IdentityAsync(ct) is not { } identity) return null;
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, "api/workers/v1/" + path);
            if (body is not null) request.Content = JsonContent.Create(body);
            request.Headers.Add("X-Worker-Id", identity.WorkerId);
            request.Headers.Add("X-Worker-Key", identity.Secret);
            var response = await _http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 5)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10);
                response.Dispose();
                await Task.Delay(wait, ct);
                continue;
            }
            // Schlüssel ungültig: erst neu registrieren, wenn ein neuer Code bereitliegt.
            if (response.StatusCode == HttpStatusCode.Unauthorized) await ReRegisterAsync(identity, ct);
            return response;
        }
    }

    private async Task<WorkerIdentity?> IdentityAsync(CancellationToken ct)
    {
        if (_identity is not null) return _identity;
        await _registering.WaitAsync(ct);
        try
        {
            _identity ??= identities.Load();
            if (_identity is null) await RegisterAsync(ct);
            return _identity;
        }
        finally { _registering.Release(); }
    }

    private async Task ReRegisterAsync(WorkerIdentity rejected, CancellationToken ct)
    {
        await _registering.WaitAsync(ct);
        try
        {
            if (_identity != rejected) return;
            // Nur der mitgelieferte Worker kann sich mit einem Bootstrap-Code selbst erneuern; ein externer wurde widerrufen.
            if (bootstrapFile is null) Console.Error.WriteLine("Worker.Rejected Das Portal lehnt den Schlüssel ab. Neu registrieren: rvp-worker register");
            else await RegisterAsync(ct);
        }
        finally { _registering.Release(); }
    }

    private async Task RegisterAsync(CancellationToken ct)
    {
        if (bootstrapFile is null || !File.Exists(bootstrapFile)) return;
        var bootstrap = JsonSerializer.Deserialize<Bootstrap>(await File.ReadAllTextAsync(bootstrapFile, ct))!;
        using var response = await _http.PostAsJsonAsync("api/workers/v1/register", new { bootstrap.WorkerId, bootstrap.Code }, ct);
        if (!response.IsSuccessStatusCode) return;
        _identity = (await response.Content.ReadFromJsonAsync<WorkerIdentity>(ct))!;
        identities.Save(_identity);
        Console.WriteLine("Worker.Registered");
    }
}
