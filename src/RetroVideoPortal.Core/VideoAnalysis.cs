namespace RetroVideoPortal.Core;

public enum AiJobState
{
    Pending, WaitingForProvider, WaitingForBudget, ExtractingFrames, FramesReady, Submitting, SubmissionUncertain,
    BatchSubmitted, LocalProcessing, Completed, ReviewRequired, BudgetExceeded, RetryScheduled, Failed, Cancelled, Expired
}

public enum PrivacyProfile { LocalOnly, Private, EURestricted, Standard, Public }
public enum ProviderStrategy { Disabled, LocalOnly, LocalFirst, LowestCost, BestQuality, GoogleOnly, OpenAIOnly, AzureOnly, AppleOnly, Manual, XaiOnly }
public enum AnalysisProfile { Economy, Standard, Detailed }

public sealed record AiFrame(string Id, double TimestampSeconds, int Bytes, int Width, int Height, string Sha256, string Reason, string Blob);

/// <summary>Messwerte der Extraktion; <c>SourceBytesRead</c> ist gezählt, nicht geschätzt.</summary>
public sealed record ExtractionMetrics(long SourceFileSize, long SourceBytesRead, int RangeRequestCount, bool CacheHit,
    double DurationSeconds, double CpuSeconds, int FrameCount, long ImageBytes)
{
    public long DownloadSavings => Math.Max(0, SourceFileSize - SourceBytesRead);
}

public sealed record FrameManifest(int Version, double VideoDurationSeconds, IReadOnlyList<AiFrame> Frames, ExtractionMetrics Metrics, IReadOnlyList<string> Limitations);

/// <summary>Was der Worker zum Extrahieren braucht; steht als Snapshot im Auftrag.</summary>
public sealed record FramePlan(AnalysisProfile Profile, int MaxFrames = 480, int MaxImageDimension = 640, int JpegQuality = 75,
    bool RemoveBlackFrames = true, bool RemoveDuplicateFrames = true, bool SceneDetection = false,
    bool AllowFullDownload = false, long MaxSourceBytes = 512L * 1024 * 1024, int MaxRangeRequests = 4000);

public static class FrameCounts
{
    public const int ExtractionVersion = 1;
    private static readonly (double Seconds, int Economy, int Standard, int Detailed)[] Table =
    [
        (30, 4, 8, 15), (60, 6, 12, 30), (300, 15, 30, 60), (600, 20, 40, 90),
        (1800, 40, 80, 180), (3600, 60, 120, 240), (5400, 90, 180, 360), (7200, 120, 240, 480)
    ];

    /// <summary>Linear zwischen den Stützstellen, darunter/darüber der Randwert; nie mehr als <paramref name="max"/>.</summary>
    public static int For(double seconds, AnalysisProfile profile, int max)
    {
        int Value(int i) => profile switch { AnalysisProfile.Economy => Table[i].Economy, AnalysisProfile.Detailed => Table[i].Detailed, _ => Table[i].Standard };
        var count = (double)Value(0);
        if (seconds >= Table[^1].Seconds) count = Value(Table.Length - 1);
        else
            for (var i = 1; i < Table.Length; i++)
                if (seconds > Table[i - 1].Seconds && seconds <= Table[i].Seconds)
                    count = Value(i - 1) + (Value(i) - Value(i - 1)) * (seconds - Table[i - 1].Seconds) / (Table[i].Seconds - Table[i - 1].Seconds);
        return Math.Clamp((int)Math.Round(count), 1, Math.Max(1, max));
    }
}

public sealed record AiScene(double StartSeconds, double EndSeconds, string Description, IReadOnlyList<string> EvidenceFrameIds);

public sealed record AiAnalysisMetadata(string Provider, string Model, string Deployment, string AnalysisMode, int FrameCount,
    double VideoDurationSeconds, string AnalysisProfile, string PromptVersion, DateTimeOffset CreatedAtUtc,
    long? InputTokens, long? OutputTokens, decimal? EstimatedCostUsd, bool LocalProcessing);

/// <summary>Anbieterunabhängiges Ergebnis, Schema 1.0. Alle Texte sind nicht vertrauenswürdige Daten.</summary>
public sealed record VideoAnalysisResult(string SchemaVersion, string VideoVersionId, string Language, string SuggestedTitle,
    string ShortDescription, string LongDescription, string SocialDescription, IReadOnlyList<string> Keywords,
    IReadOnlyList<string> Categories, IReadOnlyList<string> Genres, IReadOnlyList<string> VisibleObjects,
    IReadOnlyList<string> VisibleLocations, IReadOnlyList<string> VisibleText, IReadOnlyList<string> ContentHints,
    IReadOnlyList<AiScene> Scenes, double? SuggestedThumbnailTimestamp, IReadOnlyList<string> AnalysisLimitations,
    AiAnalysisMetadata AnalysisMetadata);

public sealed record AiAnalysisJob(
    string JobId, string VideoVersionId, string OwnerId, string SourceBlob, string SourceETag,
    string ProviderId, string Model, string Deployment, AnalysisProfile Profile, string Language, PrivacyProfile Privacy,
    DateTimeOffset CreatedUtc, AiJobState State = AiJobState.Pending, DateTimeOffset? NextAttemptUtc = null, int Attempt = 0,
    string BatchId = "", string BatchFiles = "", int Stage = 0, int Requests = 0, int FrameCount = 0, double VideoDurationSeconds = 0,
    decimal ReservedUsd = 0, decimal EstimatedUsd = 0, decimal CalculatedUsd = 0, long InputTokens = 0, long OutputTokens = 0,
    string ResultBlob = "", string Error = "", DateTimeOffset? CompletedUtc = null, DateTimeOffset? UpdatedUtc = null,
    string ExtractionJobId = "", ExtractionMetrics? Extraction = null, int ManualRating = 0, long InputBytes = 0)
{
    public bool IsFinished => State is AiJobState.Completed or AiJobState.ReviewRequired or AiJobState.Failed or AiJobState.Cancelled
        or AiJobState.Expired or AiJobState.BudgetExceeded;
    /// <summary>Ab hier liegen Daten beim Anbieter: kein stiller Anbieterwechsel, kein blindes erneutes Senden.</summary>
    public bool DataSent => BatchId.Length > 0 || State is AiJobState.Submitting or AiJobState.SubmissionUncertain or AiJobState.BatchSubmitted;
}

/// <summary>Freigaben je Videoversion. Standard: keine externe Verarbeitung.</summary>
public sealed record VideoAiState(string VideoVersionId, string OwnerId, PrivacyProfile Privacy = PrivacyProfile.Private,
    string AcceptedShortDescription = "", IReadOnlyList<string>? AcceptedKeywords = null);

public static class PrivacyRules
{
    /// <summary>Technisch durchgesetzt vor jedem Versand, unabhängig von der Anbieterwahl.</summary>
    public static bool Allows(PrivacyProfile privacy, bool providerIsLocal, bool providerIsEuRegion, bool allowCloudProcessing) =>
        providerIsLocal || allowCloudProcessing && privacy switch
        {
            PrivacyProfile.Standard or PrivacyProfile.Public => true,
            PrivacyProfile.EURestricted => providerIsEuRegion,
            _ => false
        };
}
