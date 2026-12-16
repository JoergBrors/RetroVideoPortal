using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Web;

public sealed record JobClaimRequest(string[]? JobTypes);
public sealed record BenchmarkRequest(double Score);
public sealed record WorkerRegisterRequest(string WorkerId, string Code);
public sealed record CommandOutputRequest(string? Output, bool Done);
public sealed record WorkerHeartbeatRequest(string? Platform, string? Version, string? Encoders, string? Name = null, WorkerMetrics? Metrics = null);
public sealed record JobReportRequest(long FencingToken, string? Stage, int Progress, string? Phase = null, string? Detail = null);
public sealed record JobFailRequest(long FencingToken, string? Error, bool Retry);
public sealed record JobTokenRequest(long FencingToken);

/// <summary>
/// Worker-API v1, standardmäßig nicht registriert (Workers:ApiEnabled). Authentifizierung über die
/// Kopfzeilen X-Worker-Id und X-Worker-Key, nie über Benutzer-Cookies.
/// </summary>
public static class WorkerApi
{
    public static void MapWorkerApi(this WebApplication app, bool allowHttp)
    {
        var api = app.MapGroup("/api/workers/v1").AllowAnonymous().RequireRateLimiting("general-api")
            .AddEndpointFilter(async (context, next) => allowHttp || context.HttpContext.Request.IsHttps
                ? await next(context) : Results.StatusCode(StatusCodes.Status403Forbidden));

        api.MapPost("/register", async (WorkerRegisterRequest request, WorkerRegistry registry, CancellationToken ct) =>
            await registry.RegisterAsync(request.WorkerId, request.Code, ct) is { } credential ? Results.Ok(credential) : Results.Unauthorized());

        api.MapPost("/heartbeat", async (WorkerHeartbeatRequest request, HttpContext http, WorkerRegistry registry, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            await registry.HeartbeatAsync(worker.WorkerId, request.Platform ?? "", request.Version ?? "", request.Encoders ?? "", ct, request.Name, request.Metrics);
            var command = await registry.TakeCommandAsync(worker.WorkerId, ct);
            return Results.Ok(new { worker.Draining, Command = command is null ? null : new { command.Id, Kind = command.Kind.ToString(), command.MaxJobs, command.Seconds } });
        });

        api.MapPost("/capabilities", async (WorkerHeartbeatRequest request, HttpContext http, WorkerRegistry registry, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            await registry.HeartbeatAsync(worker.WorkerId, request.Platform ?? "", request.Version ?? "", request.Encoders ?? "", ct, request.Name, request.Metrics);
            return Results.Ok();
        });

        api.MapPost("/commands/{id}/output", async (string id, CommandOutputRequest request, HttpContext http, WorkerRegistry registry, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : await registry.ReportCommandAsync(worker.WorkerId, id, request.Output, request.Done, ct) ? Results.Ok() : Results.Conflict());

        api.MapPost("/benchmark", async (BenchmarkRequest request, HttpContext http, WorkerRegistry registry, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : await registry.SetBenchmarkAsync(worker.WorkerId, request.Score, ct) ? Results.Ok() : Results.Conflict());

        // Der Worker meldet sich selbst ab; sein Schlüssel ist danach ungültig.
        api.MapPost("/unregister", async (HttpContext http, WorkerRegistry registry, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : await registry.RevokeAsync(worker.WorkerId, ct) ? Results.Ok() : Results.Conflict());

        api.MapGet("/configuration", async (HttpContext http, WorkerRegistry registry, TranscodeSettingsService settings, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            var s = settings.Current;
            // Globale Werte; ein Deployment-Limit des Workers (Umgebung) kann sie nur verkleinern bzw. vergrößern (Mindestplatz).
            return Results.Ok(new
            {
                Mode = s.Mode.ToString(), worker.Draining, s.Paused, ConfigurationVersion = s.Version,
                LeaseSeconds = (int)TranscodeJobQueue.Lease.TotalSeconds, s.HeartbeatSeconds, s.PollIntervalSeconds,
                s.Encoder, s.UploadParallelism, s.CacheSizeGb, s.MinFreeDiskGb, s.RetentionHours, JobTimeoutMinutes = settings.EffectiveJobTimeoutMinutes()
            });
        });

        api.MapPost("/jobs/claim", async (JobClaimRequest? request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, TranscodeSettingsService settings, IConfiguration config, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            if (worker.Draining || settings.Current.Paused || !WorkerModes.Allows(settings.Current.Mode, worker.IsLocal)) return Results.NoContent();
            // HLS_AZURE_ENABLED=false: keine Konvertierung gegen den Azure-Storage.
            if (WorkerStorage.Identity(config).StartsWith("azure:", StringComparison.Ordinal) && !config.GetValue("Workers:AzureEnabled", true)) return Results.NoContent();
            // Bei lokalem Storage braucht ein externer Worker eine von außen erreichbare Adresse; ohne sie bekäme er Aufträge, die er nie bearbeiten kann.
            if (!worker.IsLocal && WorkerStorage.Identity(config) == "local" && TranscodePublisher.TransferEndpoint(config, settings.Current) is null) return Results.NoContent();
            var now = TimeProvider.System.GetUtcNow();
            var online = (await registry.ListAsync(ct)).Where(w => TranscodeStatistics.IsOnline(w, now) && !w.Draining && w.Platform != RetroVideoPortal.Infrastructure.Ai.Analysis.AppleAgentProvider.Platform).ToList();
            var strategy = settings.Current.Strategy;
            var job = await queue.ClaimAsync(worker.WorkerId, WorkerStorage.Identity(config), ct, request?.JobTypes,
                candidate => Scheduling.MayClaim(strategy, worker, online, candidate, now));
            // Ohne Besitzerkennung: der Worker braucht sie nicht.
            return job is null ? Results.NoContent() : Results.Ok(new { job.JobId, job.JobType, job.FencingToken, job.SourceETag, job.OutputGeneration, job.LeaseExpiresUtc });
        });

        api.MapPost("/jobs/{id}/start", async (string id, JobTokenRequest request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : Result(await queue.StartAsync(id, worker.WorkerId, request.FencingToken, ct)));

        api.MapPost("/jobs/{id}/renew", async (string id, JobTokenRequest request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : Result(await queue.RenewAsync(id, worker.WorkerId, request.FencingToken, ct)));

        api.MapGet("/jobs/{id}/instructions", async (string id, long fencingToken, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            return await queue.GetHeldAsync(id, worker.WorkerId, fencingToken, ct) is not { } job ? Results.Conflict()
                : Results.Ok(new { job.JobId, job.JobType, job.SourceBlob, job.SourceETag, job.OutputGeneration, job.ConfigurationVersion, job.ConfigurationSnapshot });
        });

        api.MapPost("/jobs/{id}/credentials", async (string id, JobTokenRequest request, HttpContext http, WorkerRegistry registry, IServiceProvider services, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            return await services.GetRequiredService<TranscodePublisher>().CredentialsAsync(id, worker, request.FencingToken, ct) is { } credentials
                ? Results.Ok(credentials) : Results.Conflict();
        });

        api.MapPost("/jobs/{id}/progress", async (string id, JobReportRequest request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : Result(await ReportAsync(id, worker.WorkerId, request, queue, http.RequestServices.GetService<TranscodePublisher>(), ct)));

        api.MapPost("/jobs/{id}/complete", async (string id, JobTokenRequest request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            // Ohne Publisher (reine API-Tests) gibt es keine Ausgabe zu prüfen.
            if (http.RequestServices.GetService<TranscodePublisher>() is { } publisher)
            {
                if (await queue.RenewAsync(id, worker.WorkerId, request.FencingToken, ct) is not { } job) return Results.Conflict();
                if (!await publisher.PublishAsync(job, ct)) return Results.UnprocessableEntity();
            }
            return Result(await queue.CompleteAsync(id, worker.WorkerId, request.FencingToken, ct));
        });

        api.MapPost("/jobs/{id}/fail", async (string id, JobFailRequest request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : Result(await queue.FailAsync(id, worker.WorkerId, request.FencingToken, request.Error ?? "", request.Retry, ct)));
    }

    private static async Task<TranscodeJob?> ReportAsync(string id, string workerId, JobReportRequest request, TranscodeJobQueue queue, TranscodePublisher? publisher, CancellationToken ct)
    {
        var job = await queue.ReportAsync(id, workerId, request.FencingToken, request.Stage ?? "", request.Progress, ct, request.Phase ?? "", request.Detail ?? "");
        if (job is not null && publisher is not null) await publisher.WriteStatusAsync(job, ct);
        return job;
    }

    private static Task<WorkerRecord?> Authenticate(HttpContext http, WorkerRegistry registry, CancellationToken ct) =>
        registry.AuthenticateAsync(http.Request.Headers["X-Worker-Id"].ToString(), http.Request.Headers["X-Worker-Key"].ToString(), ct);

    // 409: Lease abgelaufen, Token veraltet oder Job nicht (mehr) diesem Worker zugeteilt.
    private static IResult Result(TranscodeJob? job) => job is null ? Results.Conflict() : Results.Ok(new { job.State, job.LeaseExpiresUtc });
}
