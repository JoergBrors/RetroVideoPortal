using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Transcoder;

/// <summary>Worker, der Aufträge über die Portal-API holt. Er kennt weder Portaldaten noch Storage-Schlüssel.</summary>
public sealed class ApiWorker(Uri portal, string identityDirectory, string bootstrapFile, string workDirectory)
{
    private sealed record Identity(string WorkerId, string Secret);
    private sealed record Bootstrap(string WorkerId, string Code);
    private sealed record Claim(string JobId, string JobType, long FencingToken);
    private sealed record Instructions(string SourceBlob, string SourceETag, string ConfigurationSnapshot);
    private sealed record Credentials(Uri SourceUrl, Uri OutputUrl);

    private readonly HttpClient _http = new() { BaseAddress = portal, Timeout = TimeSpan.FromMinutes(2) };
    private readonly string _identityFile = Path.Combine(identityDirectory, "worker.json");
    private readonly TimeSpan _poll = Seconds("WORKER_POLL_INTERVAL_SECONDS", 10, 2, 300);
    private readonly TimeSpan _heartbeat = Seconds("WORKER_HEARTBEAT_SECONDS", 15, 5, 60);
    private readonly TimeSpan _timeout = TimeSpan.FromMinutes(int.TryParse(Environment.GetEnvironmentVariable("Hls__TimeoutMinutes"), out var m) ? Math.Max(5, m) : 180);
    private readonly SemaphoreSlim _registering = new(1, 1);
    private Identity? _identity;

    private static TimeSpan Seconds(string name, int fallback, int min, int max) =>
        TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable(name), out var value) ? Math.Clamp(value, min, max) : fallback);

    public async Task RunAsync(CancellationToken ct)
    {
        // Reste eines abgebrochenen Laufs verwerfen.
        foreach (var directory in Directory.EnumerateDirectories(workDirectory, "job-*")) Directory.Delete(directory, recursive: true);
        // Der zweite Kanal nimmt nur die schnelle MP4, damit sie nicht hinter einer langen Konvertierung wartet.
        await Task.WhenAll(HeartbeatLoopAsync(ct), ClaimLoopAsync(["hls", "mp4"], ct), ClaimLoopAsync(["mp4"], ct));
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var response = await SendAsync("heartbeat", new { platform = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, version = "1", encoders = "libx264" }, ct);
                // Für den Container-Healthcheck.
                if (response?.IsSuccessStatusCode == true) await File.WriteAllTextAsync(Path.Combine(workDirectory, "heartbeat"), "", ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { Console.Error.WriteLine($"Worker.HeartbeatFailed {e.GetType().Name}"); }
            await Task.Delay(_heartbeat, ct);
        }
    }

    private async Task ClaimLoopAsync(string[] jobTypes, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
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

    private async Task RunJobAsync(Claim claim, CancellationToken stopping)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(_timeout);
        var work = Directory.CreateDirectory(Path.Combine(workDirectory, $"job-{claim.JobId}-{claim.FencingToken}"));
        var path = $"jobs/{claim.JobId}";
        var token = new { fencingToken = claim.FencingToken };
        var percent = 0;
        using var done = new CancellationTokenSource();
        var reporting = ReportLoopAsync(path, claim, () => Volatile.Read(ref percent), limit, done.Token);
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
            var source = Path.Combine(work.FullName, "source" + MediaFormats.Extension(job.SourceBlob));
            await new BlobClient(credentials.SourceUrl, options).DownloadToAsync(source,
                new BlobDownloadToOptions { Conditions = new BlobRequestConditions { IfMatch = new ETag($"\"{job.SourceETag}\"") } }, limit.Token);

            var output = work.CreateSubdirectory("out").FullName;
            if (claim.JobType == "mp4") await Conversion.CreatePlayableAsync(source, output, x => Volatile.Write(ref percent, x), limit.Token);
            else
            {
                var profile = job.ConfigurationSnapshot.Length > 0 ? JsonSerializer.Deserialize<HlsProfile>(job.ConfigurationSnapshot)! : HlsProfile.Legacy;
                await Conversion.BuildHlsAsync(source, output, profile, x => Volatile.Write(ref percent, x), limit.Token);
            }

            var container = new BlobContainerClient(credentials.OutputUrl, options);
            // Die Master-Playlist zuletzt.
            foreach (var file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).OrderBy(x => x.EndsWith(HlsLayout.MasterPlaylist, StringComparison.Ordinal)))
            {
                var name = Path.GetRelativePath(output, file).Replace('\\', '/');
                await container.GetBlobClient(name).UploadAsync(file, new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = Conversion.ContentType(name) } }, limit.Token);
            }
            using (await ExpectAsync(await SendAsync($"{path}/complete", token, limit.Token))) { }
            Console.WriteLine($"Job.Completed {claim.JobId} Type {claim.JobType} Seconds {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:F0}");
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            // Defekte Dateien nicht wiederholen; Storage- und Netzfehler schon.
            var retry = e is not (InvalidDataException or FormatException or IndexOutOfRangeException);
            var error = e is RequestFailedException failed ? $"Storage{failed.Status}" : e.GetType().Name;
            Console.Error.WriteLine($"Job.Failed {claim.JobId} {error} {(e is InvalidDataException ? e.Message : "")}");
            using var _ = await SendAsync($"{path}/fail", new { fencingToken = claim.FencingToken, error, retry }, stopping);
        }
        finally
        {
            done.Cancel();
            await reporting;
            work.Delete(recursive: true);
        }
    }

    // Meldet unabhängig von FFmpeg und verlängert dabei die Lease; verliert der Worker sie, bricht er ab.
    private async Task ReportLoopAsync(string path, Claim claim, Func<int> percent, CancellationTokenSource job, CancellationToken done)
    {
        while (true)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), done);
                using var response = await SendAsync($"{path}/progress", new { fencingToken = claim.FencingToken, stage = claim.JobType, progress = percent() }, done);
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

    private async Task<Identity?> IdentityAsync(CancellationToken ct)
    {
        if (_identity is not null) return _identity;
        await _registering.WaitAsync(ct);
        try
        {
            if (_identity is null && File.Exists(_identityFile)) _identity = JsonSerializer.Deserialize<Identity>(await File.ReadAllTextAsync(_identityFile, ct));
            if (_identity is null) await RegisterAsync(ct);
            return _identity;
        }
        finally { _registering.Release(); }
    }

    private async Task ReRegisterAsync(Identity rejected, CancellationToken ct)
    {
        await _registering.WaitAsync(ct);
        try { if (_identity == rejected) await RegisterAsync(ct); }
        finally { _registering.Release(); }
    }

    private async Task RegisterAsync(CancellationToken ct)
    {
        if (!File.Exists(bootstrapFile)) return;
        var bootstrap = JsonSerializer.Deserialize<Bootstrap>(await File.ReadAllTextAsync(bootstrapFile, ct))!;
        using var response = await _http.PostAsJsonAsync("api/workers/v1/register", new { bootstrap.WorkerId, bootstrap.Code }, ct);
        if (!response.IsSuccessStatusCode) return;
        _identity = (await response.Content.ReadFromJsonAsync<Identity>(ct))!;
        await File.WriteAllTextAsync(_identityFile, JsonSerializer.Serialize(_identity), ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_identityFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Console.WriteLine("Worker.Registered");
    }
}
