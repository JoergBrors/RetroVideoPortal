namespace RetroVideoPortal.Core;

/// <summary>
/// Die vollständige Liste der Befehle, die das Portal an einen Worker schicken kann. Es gibt bewusst keine freie Eingabe: übertragen werden nur
/// der Name aus dieser Liste und eng begrenzte Zahlen. Nichts davon wird als Programmname oder Argument an eine Shell gegeben.
/// </summary>
public enum WorkerCommandKind { Doctor, Status, Benchmark, DetectEncoders, ClearCache, Pause, Resume }

public enum WorkerCommandState { Pending, Running, Done }

public sealed record WorkerCommand(string Id, WorkerCommandKind Kind, DateTimeOffset CreatedUtc, WorkerCommandState State = WorkerCommandState.Pending,
    int MaxJobs = 1, int Seconds = 10, string Output = "", DateTimeOffset? FinishedUtc = null)
{
    public const int MaxOutput = 16_000;
    /// <summary>Nach dieser Zeit wird ein nicht abgeholter Befehl nicht mehr ausgeliefert.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public static WorkerCommand Create(WorkerCommandKind kind, int maxJobs, int seconds, DateTimeOffset now) =>
        new(Guid.NewGuid().ToString("N"), kind, now, MaxJobs: maxJobs is 2 or 4 ? maxJobs : 1, Seconds: Math.Clamp(seconds, 5, 30));

    public static string Clean(string? output) => new((output ?? "").Where(c => c is '\n' or '\t' || !char.IsControl(c)).Take(MaxOutput).ToArray());
}
