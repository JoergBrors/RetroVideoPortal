using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Web;

public sealed record WorkerRegisterRequest(string WorkerId, string Code);
public sealed record WorkerHeartbeatRequest(string? Platform, string? Version, string? Encoders);
public sealed record JobReportRequest(long FencingToken, string? Stage, int Progress);
public sealed record JobFailRequest(long FencingToken, string? Error, bool Retry);
public sealed record JobCompleteRequest(long FencingToken);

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
            await registry.HeartbeatAsync(worker.WorkerId, request.Platform ?? "", request.Version ?? "", request.Encoders ?? "", ct);
            return Results.Ok(new { worker.Draining });
        });

        api.MapPost("/jobs/claim", async (HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, IConfiguration config, CancellationToken ct) =>
        {
            if (await Authenticate(http, registry, ct) is not { } worker) return Results.Unauthorized();
            if (worker.Draining) return Results.NoContent();
            var job = await queue.ClaimAsync(worker.WorkerId, StorageIdentity(config), ct);
            // Ohne Besitzerkennung: der Worker braucht sie nicht.
            return job is null ? Results.NoContent() : Results.Ok(new { job.JobId, job.FencingToken, job.SourceETag, job.OutputGeneration, job.LeaseExpiresUtc });
        });

        api.MapPost("/jobs/{id}/progress", async (string id, JobReportRequest request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : Result(await queue.ReportAsync(id, worker.WorkerId, request.FencingToken, request.Stage ?? "", request.Progress, ct)));

        api.MapPost("/jobs/{id}/complete", async (string id, JobCompleteRequest request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : Result(await queue.CompleteAsync(id, worker.WorkerId, request.FencingToken, ct)));

        api.MapPost("/jobs/{id}/fail", async (string id, JobFailRequest request, HttpContext http, WorkerRegistry registry, TranscodeJobQueue queue, CancellationToken ct) =>
            await Authenticate(http, registry, ct) is not { } worker ? Results.Unauthorized()
            : Result(await queue.FailAsync(id, worker.WorkerId, request.FencingToken, request.Error ?? "", request.Retry, ct)));
    }

    public static string StorageIdentity(IConfiguration config) =>
        string.Equals(config["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase) ? "azure:" + config["Storage:AccountName"] : "local";

    private static Task<WorkerRecord?> Authenticate(HttpContext http, WorkerRegistry registry, CancellationToken ct) =>
        registry.AuthenticateAsync(http.Request.Headers["X-Worker-Id"].ToString(), http.Request.Headers["X-Worker-Key"].ToString(), ct);

    // 409: Lease abgelaufen, Token veraltet oder Job nicht (mehr) diesem Worker zugeteilt.
    private static IResult Result(TranscodeJob? job) => job is null ? Results.Conflict() : Results.Ok(new { job.State, job.LeaseExpiresUtc });
}
