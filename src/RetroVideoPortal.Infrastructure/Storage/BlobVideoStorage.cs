using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Microsoft.Extensions.Logging;
using Azure.Storage.Blobs.Specialized;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Security;
using System.Diagnostics;

namespace RetroVideoPortal.Infrastructure.Storage;

public sealed record BlobPromotionResult(long Size, string Brand, string SourceETag, string ETag, string ContentType, string CopyOperationId = "");
public sealed record StaleStagingBlob(string Name, DateTimeOffset LastModifiedUtc);

public sealed class BlobVideoStorage(BlobServiceClient service, IConfiguration configuration, ILogger<BlobVideoStorage> logger)
{
    // Keep existing defaults so current local storage remains addressable.
    private readonly string _temporaryContainer = configuration["Storage:Containers:Uploads"] ?? configuration["Storage:TemporaryContainer"] ?? "video-temp";
    private readonly string _videoContainer = configuration["Storage:Containers:Finalized"] ?? configuration["Storage:VideoContainer"] ?? "videos-private";
    private readonly string? _publicBlobEndpoint = configuration["Storage:PublicBlobEndpoint"];
    private readonly int _uploadSasMinutes = Math.Clamp(configuration.GetValue("Storage:Sas:UploadLifetimeMinutes", 30), 5, 120);
    private readonly int _uploadMaximumLifetimeMinutes = Math.Clamp(configuration.GetValue("Storage:Sas:UploadMaximumLifetimeMinutes", 120), 5, 1440);
    private readonly int _copySourceSasMinutes = Math.Clamp(configuration.GetValue("Storage:Sas:CopySourceLifetimeMinutes", 120), 10, 720);
    private readonly int _playbackSasMinutes = Math.Clamp(configuration.GetValue("Storage:Sas:PlaybackLifetimeMinutes", configuration.GetValue("Playback:SasMinutes", 15)), 2, 120);
    private readonly int _downloadSasMinutes = Math.Clamp(configuration.GetValue("Storage:Sas:DownloadLifetimeMinutes", 15), 2, 120);
    private readonly bool _requireHttps = configuration.GetValue("Storage:Sas:RequireHttps", true);
    private readonly bool _useEntra = string.Equals(configuration["Storage:AuthMode"], "Entra", StringComparison.OrdinalIgnoreCase);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await service.GetBlobContainerClient(_temporaryContainer).CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);
        await service.GetBlobContainerClient(_videoContainer).CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);
        // Entra data-plane identities should not need storage-account management
        // permissions merely to start the portal, so CORS is only verified (read-only),
        // never written. Configure it once in the Azure portal.
        if (_useEntra) { await VerifyCorsAsync(ct); return; }
        await ApplyCorsAsync(service, ct);
    }

    /// <summary>
    /// Setzt die Browser-CORS-Regel des Portals. Beim lokalen Storage beim Start, in Azure nur auf
    /// ausdrückliche Admin-Aktion (benötigt Schreibrecht auf die Blob-Diensteigenschaften).
    /// </summary>
    public async Task ApplyCorsAsync(BlobServiceClient target, CancellationToken ct = default)
    {
        var properties = (await target.GetPropertiesAsync(cancellationToken: ct)).Value;
        var (_, rule) = BuildCorsRule();
        properties.Cors = MergeCorsRules(properties.Cors, rule);
        await target.SetPropertiesAsync(properties, cancellationToken: ct);
    }

    /// <summary>Fremde Regeln bleiben; Regeln, die nur Portal-Ursprünge betreffen, werden ersetzt.</summary>
    public static List<BlobCorsRule> MergeCorsRules(IEnumerable<BlobCorsRule> existing, BlobCorsRule rule)
    {
        var origins = ParseOrigins(rule.AllowedOrigins);
        var merged = existing.Where(other => !ParseOrigins(other.AllowedOrigins).IsSubsetOf(origins)).ToList();
        merged.Insert(0, rule);
        return merged;
    }

    /// <summary>
    /// Read-only CORS check for Entra mode. Never throws and never blocks startup: a missing
    /// permission or rule is reported in the log so the operator can fix it in Azure.
    /// </summary>
    private async Task VerifyCorsAsync(CancellationToken ct)
    {
        try
        {
            var (origins, required) = BuildCorsRule();
            var rules = (await service.GetPropertiesAsync(cancellationToken: ct)).Value.Cors;
            var requiredMethods = Split(required.AllowedMethods);
            var requiredHeaders = Split(required.AllowedHeaders);
            var missing = new List<string>();
            foreach (var origin in origins)
            {
                var covering = rules.Where(r => ParseOrigins(r.AllowedOrigins).Contains(origin) || r.AllowedOrigins.Trim() == "*").ToArray();
                var methods = covering.SelectMany(r => Split(r.AllowedMethods)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var headers = covering.SelectMany(r => Split(r.AllowedHeaders)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var wildcardHeaders = covering.Any(r => r.AllowedHeaders.Trim() == "*");
                if (covering.Length == 0) missing.Add($"{origin}: keine CORS-Regel");
                else
                {
                    var m = requiredMethods.Where(x => !methods.Contains(x)).ToArray();
                    var h = wildcardHeaders ? Array.Empty<string>() : requiredHeaders.Where(x => !headers.Contains(x)).ToArray();
                    if (m.Length > 0) missing.Add($"{origin}: Methoden fehlen ({string.Join(',', m)})");
                    if (h.Length > 0) missing.Add($"{origin}: Header fehlen ({string.Join(',', h)})");
                }
            }
            if (missing.Count == 0)
                logger.LogInformation("Storage.CorsVerified Entra Origins {Origins}", string.Join(',', origins));
            else
                logger.LogWarning("Storage.CorsMisconfigured Entra {Problems}. Browser-Uploads und -Streaming schlagen fehl, bis Blob-CORS im Azure-Portal ergänzt ist: Origins {Origins}, Methoden {Methods}, Header {Headers}.",
                    string.Join("; ", missing), string.Join(',', origins), required.AllowedMethods, required.AllowedHeaders);
        }
        catch (RequestFailedException e) when (e.Status is 401 or 403)
        {
            logger.LogWarning("Storage.CorsUnverifiable Entra: Die Identität darf die Blob-Diensteigenschaften nicht lesen (HTTP {Status}). CORS manuell im Azure-Portal prüfen: Origin {Origin}.",
                e.Status, configuration["Portal:PublicOrigin"] ?? "http://localhost:8080");
        }
        catch (Exception e) when (e is RequestFailedException or InvalidOperationException or HttpRequestException)
        {
            logger.LogWarning("Storage.CorsUnverifiable Entra ({ErrorType}); Start wird nicht blockiert.", e.GetType().Name);
        }
    }

    private (HashSet<string> Origins, BlobCorsRule Rule) BuildCorsRule()
    {
        var configuredOrigin = configuration["Portal:PublicOrigin"];
        var origin = configuredOrigin ?? "http://localhost:8080";
        // A CORS origin is scheme://host[:port] only; a path would never match the Origin header.
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var portalOrigin))
            throw new InvalidOperationException("Portal:PublicOrigin ist keine gültige absolute URL.");
        var allowedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { portalOrigin.GetLeftPart(UriPartial.Authority) };
        // The portal is commonly opened as either localhost or 127.0.0.1 on a developer workstation.
        var loopbackAlias = portalOrigin.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            ? "127.0.0.1"
            : portalOrigin.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ? "localhost" : null;
        if (loopbackAlias is not null)
            allowedOrigins.Add(new UriBuilder(portalOrigin) { Host = loopbackAlias }.Uri.GetLeftPart(UriPartial.Authority));
        if (portalOrigin.Scheme == Uri.UriSchemeHttp && !portalOrigin.IsLoopback)
            logger.LogWarning("Storage.CorsOriginInsecure Origin {Origin}: Produktivbetrieb sollte eine HTTPS-Origin verwenden.", portalOrigin.GetLeftPart(UriPartial.Authority));
        if (configuredOrigin is null)
            logger.LogWarning("Storage.CorsOriginDefaulted Portal:PublicOrigin ist nicht gesetzt; Standard http://localhost:8080 wird für CORS verwendet.");
        return (allowedOrigins, new BlobCorsRule
        {
            AllowedOrigins = string.Join(',', allowedOrigins),
            AllowedMethods = "GET,HEAD,PUT,OPTIONS",
            AllowedHeaders = "content-type,range,x-ms-version,x-ms-blob-content-type,x-ms-blob-type,x-ms-date,x-ms-client-request-id",
            ExposedHeaders = "etag,content-range,content-length,accept-ranges,x-ms-request-id,x-ms-blob-type",
            MaxAgeInSeconds = 1800
        });
    }

    private static string[] Split(string? value) => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static HashSet<string> ParseOrigins(string? value) => Split(value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public async Task<Uri> CreateWriteSasAsync(string tempBlobName, DateTimeOffset now, DateTimeOffset sessionCreatedUtc, Action<DateTimeOffset> setExpiry, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tempBlobName) || tempBlobName.StartsWith('/') || tempBlobName.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException("Der Uploadpfad ist ungültig.");
        // StartsOn is backdated one minute for storage clock skew, so subtract
        // that minute from se to keep the effective lifetime within the limits.
        var maximumExpiresUtc = sessionCreatedUtc.AddMinutes(_uploadMaximumLifetimeMinutes - 1);
        var expiresUtc = new[] { now.AddMinutes(_uploadSasMinutes - 1), maximumExpiresUtc }.Min();
        if (expiresUtc <= now) throw new InvalidOperationException("Die maximale Upload-SAS-Lebensdauer ist erreicht.");
        setExpiry(expiresUtc);
        var client = TempBlob(tempBlobName);
        var sas = new BlobSasBuilder
        {
            BlobContainerName = _temporaryContainer,
            BlobName = tempBlobName,
            Resource = "b",
            StartsOn = now.AddMinutes(-1),
            ExpiresOn = expiresUtc,
            Protocol = _requireHttps ? SasProtocol.Https : SasProtocol.HttpsAndHttp
        };
        // Put Block and Put Block List require Write; Create allows creating this blob.
        sas.SetPermissions(BlobSasPermissions.Create | BlobSasPermissions.Write);
        return ToBrowserUri(await GenerateSasUriAsync(client, sas, ct));
    }

    public Task<Uri> CreateReadSasAsync(string videoBlobName, DateTimeOffset shareExpiresUtc, Action<DateTimeOffset> setExpiry, CancellationToken ct = default)
        => CreateReadSasAsync(videoBlobName, shareExpiresUtc, download: false, null, setExpiry, ct);

    public Task<Uri> CreateDownloadSasAsync(string videoBlobName, DateTimeOffset shareExpiresUtc, Action<DateTimeOffset> setExpiry, CancellationToken ct = default, string? downloadFileName = null)
        => CreateReadSasAsync(videoBlobName, shareExpiresUtc, download: true, downloadFileName, setExpiry, ct);

    /// <summary>
    /// Builds the signed Content-Disposition for downloads. Without a filename the
    /// browser would save the internal blob name (for example version-001.mp4).
    /// </summary>
    public static string AttachmentDisposition(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? "").Trim();
        name = new string(name.Where(c => !char.IsControl(c) && c is not ('"' or '\\' or ';' or '/')).ToArray());
        if (name.Length > 150) name = name[..(char.IsHighSurrogate(name[149]) ? 149 : 150)];
        if (string.IsNullOrWhiteSpace(name)) return "attachment";
        var ascii = new string(name.Select(c => c is >= ' ' and <= '~' ? c : '_').ToArray());
        return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{EncodeRfc5987(name)}";
    }

    private static string EncodeRfc5987(string value)
    {
        // Uri.EscapeDataString leaves ' ( ) * unescaped; they are not RFC 5987 attr-chars.
        return Uri.EscapeDataString(value).Replace("'", "%27").Replace("(", "%28").Replace(")", "%29").Replace("*", "%2A");
    }

    private async Task<Uri> CreateReadSasAsync(string videoBlobName, DateTimeOffset shareExpiresUtc, bool download, string? downloadFileName, Action<DateTimeOffset> setExpiry, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var requestedLifetime = download ? _downloadSasMinutes : _playbackSasMinutes;
        var expiresUtc = new[] { now.AddMinutes(requestedLifetime - 1), shareExpiresUtc }.Min();
        if (expiresUtc <= now) throw new InvalidOperationException("Die Freigabe ist abgelaufen.");
        setExpiry(expiresUtc);
        // WMV kann kein Browser abspielen: Wiedergabe nutzt die MP4-Kopie des Konverters, Download das Original.
        var containerName = _videoContainer;
        var blobName = videoBlobName;
        if (!download && MediaFormats.IsWmv(videoBlobName)) (containerName, blobName) = (await ResolveHlsContainerAsync(videoBlobName, HlsLayout.PlayablePointer, ct), MediaFormats.PlayableCopy);
        var sas = new BlobSasBuilder
        {
            BlobContainerName = containerName,
            BlobName = blobName,
            Resource = "b",
            StartsOn = now.AddMinutes(-1),
            ExpiresOn = expiresUtc,
            Protocol = _requireHttps ? SasProtocol.Https : SasProtocol.HttpsAndHttp,
            ContentDisposition = download ? AttachmentDisposition(downloadFileName) : null
        };
        sas.SetPermissions(BlobSasPermissions.Read);
        return ToBrowserUri(await GenerateSasUriAsync(service.GetBlobContainerClient(containerName).GetBlobClient(blobName), sas, ct));
    }

    public async Task<IReadOnlyList<string>> ListUncommittedBlockIdsAsync(string tempBlobName, CancellationToken ct = default)
    {
        try
        {
            var response = await TempBlob(tempBlobName).GetBlockListAsync(BlockListTypes.All, cancellationToken: ct);
            return response.Value.UncommittedBlocks.Concat(response.Value.CommittedBlocks).Select(x => x.Name).Distinct(StringComparer.Ordinal).ToArray();
        }
        catch (RequestFailedException e) when (e.Status == 404) { return []; }
    }

    public async Task<BlobPromotionResult> ValidateAndPromoteAsync(
        string uploadId, string tempBlobName, string finalBlobName, long expectedSize,
        Func<string, long, CancellationToken, Task>? onFinalizing = null,
        Func<string, CancellationToken, Task>? onCopyStarted = null,
        CancellationToken ct = default)
    {
        var source = TempBlob(tempBlobName);
        var destination = service.GetBlobContainerClient(_videoContainer).GetBlockBlobClient(finalBlobName);
        // Check the deterministic final path first: a previous verification may
        // have completed the storage copy before the portal process persisted COMPLETED.
        if (await destination.ExistsAsync(ct))
        {
            var existing = (await destination.GetPropertiesAsync(cancellationToken: ct)).Value;
            if (existing.BlobCopyStatus == CopyStatus.Pending)
                throw new UploadVerificationInProgressException("Die storage-interne Kopie läuft noch.");
            if (existing.BlobCopyStatus is CopyStatus.Failed or CopyStatus.Aborted)
            {
                await destination.DeleteIfExistsAsync(DeleteSnapshotsOption.None,
                    new BlobRequestConditions { IfMatch = existing.ETag }, ct);
            }
            else
            {
                if (existing.ContentLength != expectedSize || existing.BlobType != BlobType.Block ||
                    !string.Equals(existing.ContentType, MediaFormats.ContentType(finalBlobName), StringComparison.OrdinalIgnoreCase) ||
                    (existing.BlobCopyStatus is not null && existing.BlobCopyStatus != CopyStatus.Success))
                    throw new InvalidOperationException("Die vorhandene Zielversion passt nicht zu dieser Upload-Sitzung.");
                var existingHeader = (await destination.DownloadContentAsync(
                    new BlobDownloadOptions { Range = new HttpRange(0, 64 * 1024) }, ct)).Value.Content.ToArray();
                var existingBrand = MediaFormats.Validate(finalBlobName, existingHeader);
                var oldSourceEtag = existing.Metadata.TryGetValue("sourceetag", out var sourceEtag) ? sourceEtag : "";
                if (onFinalizing is not null) await onFinalizing(oldSourceEtag, existing.ContentLength, ct);
                logger.LogInformation("Upload.VerificationSucceeded ActualBytes {ActualBytes} ETag {ETag} ReusedExistingVersion {ReusedExistingVersion}",
                    existing.ContentLength, existing.ETag.ToString(), true);
                return new(existing.ContentLength, existingBrand, oldSourceEtag, existing.ETag.ToString(), existing.ContentType);
            }
        }
        var properties = (await source.GetPropertiesAsync(cancellationToken: ct)).Value;
        logger.LogInformation("Upload.BlobPropertiesReceived ExpectedBytes {ExpectedBytes} ActualBytes {ActualBytes} BlobType {BlobType} ETag {ETag}",
            expectedSize, properties.ContentLength, properties.BlobType, properties.ETag.ToString());
        if (properties.ContentLength != expectedSize)
            throw new InvalidDataException("Die tatsächlich gespeicherte Größe stimmt nicht mit dem Upload überein.");
        if (expectedSize < 16) throw new InvalidDataException("Die Datei ist zu klein für einen gültigen MP4-Container.");
        if (properties.BlobType != BlobType.Block)
            throw new InvalidDataException("Der Upload ist kein Block-Blob.");
        var contentType = MediaFormats.ContentType(finalBlobName);
        if (!string.Equals(properties.ContentType, contentType, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Der Storage-Content-Type ist nicht {contentType}.");

        // Verify a bounded byte range; the portal never downloads the full video.
        var header = (await source.DownloadContentAsync(new BlobDownloadOptions { Range = new HttpRange(0, 64 * 1024) }, ct)).Value.Content.ToArray();
        var brand = MediaFormats.Validate(finalBlobName, header);

        if (onFinalizing is not null) await onFinalizing(properties.ETag.ToString(), properties.ContentLength, ct);
        var copyOperationId = "";

        var readSas = new BlobSasBuilder
        {
            BlobContainerName = _temporaryContainer,
            BlobName = tempBlobName,
            Resource = "b",
            StartsOn = DateTimeOffset.UtcNow.AddMinutes(-1),
            ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(_copySourceSasMinutes - 1),
            Protocol = _requireHttps ? SasProtocol.Https : SasProtocol.HttpsAndHttp
        };
        readSas.SetPermissions(BlobSasPermissions.Read);
        var sourceUri = await GenerateSasUriAsync(source, readSas, ct);
        // Azurite's whole-blob Copy Blob path works reliably for small objects;
        // use it below the known emulator copy-size boundary. Both paths remain
        // storage-to-storage and keep video bytes out of the web process.
        var wholeBlobCopy = expectedSize <= 512L * 1024 * 1024;
        var copyStartedTimestamp = Stopwatch.GetTimestamp();
        if (wholeBlobCopy)
        {
            var copy = await destination.StartCopyFromUriAsync(sourceUri, new BlobCopyFromUriOptions
            {
                SourceConditions = new BlobRequestConditions { IfMatch = properties.ETag },
                DestinationConditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                Metadata = new Dictionary<string, string> { ["sourceetag"] = properties.ETag.ToString() }
            }, ct);
            if (onCopyStarted is not null) await onCopyStarted(copy.Id, ct);
            copyOperationId = copy.Id;
            await copy.WaitForCompletionAsync(ct);
        }
        else
        {
            const int copyBlockSize = 8 * 1024 * 1024;
            var blockCount = checked((int)Math.Ceiling(expectedSize / (double)copyBlockSize));
            var blockIds = Enumerable.Range(0, blockCount)
                .Select(index => Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($"copy-{index:D8}"))).ToArray();
            await Parallel.ForEachAsync(Enumerable.Range(0, blockCount),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (index, token) => await destination.StageBlockFromUriAsync(sourceUri, blockIds[index],
                    new StageBlockFromUriOptions
                    {
                        SourceRange = new HttpRange((long)index * copyBlockSize,
                            Math.Min(copyBlockSize, expectedSize - (long)index * copyBlockSize)),
                        SourceConditions = new RequestConditions { IfMatch = properties.ETag }
                    }, token));
            await destination.CommitBlockListAsync(blockIds, new CommitBlockListOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                Metadata = new Dictionary<string, string> { ["sourceetag"] = properties.ETag.ToString() }
            }, ct);
        }
        logger.LogInformation("Upload.StorageCopyCompleted UploadId {UploadId} Method {Method} DurationMs {DurationMs} SizeBytes {SizeBytes} CopyOperationId {CopyOperationId}",
            uploadId, wholeBlobCopy ? "StartCopyFromUri" : "StageBlockFromUri", Stopwatch.GetElapsedTime(copyStartedTimestamp).TotalMilliseconds,
            expectedSize, copyOperationId);
        var finalProperties = (await destination.GetPropertiesAsync(cancellationToken: ct)).Value;
        var sourceAfterCopy = (await source.GetPropertiesAsync(cancellationToken: ct)).Value;
        if (finalProperties.ContentLength != expectedSize || finalProperties.BlobType != BlobType.Block ||
            sourceAfterCopy.ETag != properties.ETag || finalProperties.ContentType != contentType ||
            (wholeBlobCopy && finalProperties.CopyStatus != CopyStatus.Success))
        {
            await destination.DeleteIfExistsAsync(DeleteSnapshotsOption.None,
                new BlobRequestConditions { IfMatch = finalProperties.ETag }, ct);
            throw new IOException("Die Videoversion änderte sich während der Prüfung oder wurde nicht vollständig übernommen.");
        }
        logger.LogInformation("Upload.VerificationSucceeded ActualBytes {ActualBytes} ETag {ETag} ReusedExistingVersion {ReusedExistingVersion}",
            finalProperties.ContentLength, finalProperties.ETag.ToString(), false);
        return new(finalProperties.ContentLength, brand, properties.ETag.ToString(), finalProperties.ETag.ToString(), finalProperties.ContentType, copyOperationId);
    }
    public async Task DeleteAsync(string container, string blobName, CancellationToken ct = default) =>
        await service.GetBlobContainerClient(container).GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: ct);

    public async Task<IReadOnlyList<StaleStagingBlob>> ListStaleStagingBlobsAsync(
        DateTimeOffset olderThanUtc, int maxCount = 100, CancellationToken ct = default)
    {
        var candidates = new List<StaleStagingBlob>();
        var container = service.GetBlobContainerClient(_temporaryContainer);
        var limit = Math.Clamp(maxCount, 1, 500);
        await foreach (var item in container.GetBlobsAsync(cancellationToken: ct))
        {
            var lastModified = item.Properties.LastModified;
            if (lastModified is null || lastModified.Value > olderThanUtc) continue;
            candidates.Add(new StaleStagingBlob(item.Name, lastModified.Value));
            if (candidates.Count >= limit) break;
        }
        return candidates;
    }

    public async Task SaveThumbnailAsync(string videoBlobName, ReadOnlyMemory<byte> jpeg, CancellationToken ct = default)
    {
        if (!VideoThumbnails.IsJpeg(jpeg.Span)) throw new InvalidDataException("Das Vorschaubild ist kein gültiges JPEG oder zu groß.");
        using var stream = new MemoryStream(jpeg.ToArray(), writable: false);
        await VideoBlob(VideoThumbnails.BlobNameFor(videoBlobName)).UploadAsync(stream, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "image/jpeg", CacheControl = "private, max-age=3600" }
        }, ct);
    }

    public async Task<byte[]?> ReadThumbnailAsync(string videoBlobName, CancellationToken ct = default)
    {
        try { return (await VideoBlob(VideoThumbnails.BlobNameFor(videoBlobName)).DownloadContentAsync(ct)).Value.Content.ToArray(); }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }

    public Task DeleteThumbnailAsync(string videoBlobName, CancellationToken ct = default) =>
        DeleteAsync(_videoContainer, VideoThumbnails.BlobNameFor(videoBlobName), ct);

    public BlobContainerClient GetContainer(string name) => service.GetBlobContainerClient(name);

    /// <summary>Nur-Lese-SAS für genau einen HLS-Container (kein Auflisten); in Azure als User-Delegation-SAS.</summary>
    public async Task<Uri> CreateContainerReadSasAsync(string containerName, DateTimeOffset expiresUtc, CancellationToken ct = default)
    {
        if (!containerName.StartsWith(HlsLayout.ContainerPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Container-SAS ist nur für HLS-Container vorgesehen.");
        var sas = new BlobSasBuilder
        {
            BlobContainerName = containerName, Resource = "c",
            StartsOn = DateTimeOffset.UtcNow.AddMinutes(-1), ExpiresOn = expiresUtc,
            Protocol = _requireHttps ? SasProtocol.Https : SasProtocol.HttpsAndHttp
        };
        sas.SetPermissions(BlobContainerSasPermissions.Read);
        var container = service.GetBlobContainerClient(containerName);
        if (!_useEntra) return ToBrowserUri(container.GenerateSasUri(sas));
        var key = (await service.GetUserDelegationKeyAsync(sas.StartsOn, sas.ExpiresOn, ct)).Value;
        return ToBrowserUri(container.GenerateUserDelegationSasUri(sas, key));
    }

    /// <summary>Veröffentlichter Ausgabecontainer; ohne Zeiger der Grundcontainer des bisherigen Konverters.</summary>
    public async Task<string> ResolveHlsContainerAsync(string videoBlobName, string pointer, CancellationToken ct = default)
    {
        var fallback = HlsLayout.ContainerFor(videoBlobName);
        try
        {
            var name = (await service.GetBlobContainerClient(fallback).GetBlobClient(pointer).DownloadContentAsync(ct)).Value.Content.ToString();
            return name.Length == fallback.Length && name.StartsWith(HlsLayout.ContainerPrefix, StringComparison.Ordinal) && name[HlsLayout.ContainerPrefix.Length..].All(Uri.IsHexDigit) ? name : fallback;
        }
        catch (Azure.RequestFailedException e) when (e.Status == 404) { return fallback; }
    }

    /// <summary>SAS für genau einen Konvertierungsauftrag: Quelle lesen, Ausgabecontainer beschreiben.</summary>
    public async Task<(Uri Source, Uri Output)> CreateTranscodeSasAsync(string videoBlobName, string outputContainer, DateTimeOffset expiresUtc, Uri? transferEndpoint, CancellationToken ct = default)
    {
        if (!outputContainer.StartsWith(HlsLayout.ContainerPrefix, StringComparison.Ordinal)) throw new InvalidOperationException("Ungültiger Ausgabecontainer.");
        var protocol = _requireHttps ? SasProtocol.Https : SasProtocol.HttpsAndHttp;
        var starts = DateTimeOffset.UtcNow.AddMinutes(-1);
        var read = new BlobSasBuilder { BlobContainerName = _videoContainer, BlobName = videoBlobName, Resource = "b", StartsOn = starts, ExpiresOn = expiresUtc, Protocol = protocol };
        read.SetPermissions(BlobSasPermissions.Read);
        var source = await GenerateSasUriAsync(VideoBlob(videoBlobName), read, ct);
        var write = new BlobSasBuilder { BlobContainerName = outputContainer, Resource = "c", StartsOn = starts, ExpiresOn = expiresUtc, Protocol = protocol };
        write.SetPermissions(BlobContainerSasPermissions.Create | BlobContainerSasPermissions.Write);
        var container = service.GetBlobContainerClient(outputContainer);
        var output = !_useEntra ? container.GenerateSasUri(write)
            : container.GenerateUserDelegationSasUri(write, (await service.GetUserDelegationKeyAsync(starts, expiresUtc, ct)).Value);
        if (transferEndpoint is null) return (source, output);
        Uri Move(Uri uri) => new UriBuilder(uri) { Scheme = transferEndpoint.Scheme, Host = transferEndpoint.Host, Port = transferEndpoint.Port }.Uri;
        return (Move(source), Move(output));
    }

    public BlobClient GetVideoClient(string blobName) => VideoBlob(blobName);
    public string TemporaryContainerName => _temporaryContainer;
    public string VideoContainerName => _videoContainer;

    private async Task<Uri> GenerateSasUriAsync(Azure.Storage.Blobs.Specialized.BlobBaseClient blob, BlobSasBuilder builder, CancellationToken ct)
    {
        if (!_useEntra) return blob.GenerateSasUri(builder);
        var now = DateTimeOffset.UtcNow;
        var startsOn = builder.StartsOn;
        var keyExpiry = builder.ExpiresOn;
        var key = (await service.GetUserDelegationKeyAsync(startsOn, keyExpiry, ct)).Value;
        return blob.GenerateUserDelegationSasUri(builder, key);
    }

    private Uri ToBrowserUri(Uri signed)
    {
        if (string.IsNullOrWhiteSpace(_publicBlobEndpoint)) return signed;
        var browserEndpoint = new Uri(_publicBlobEndpoint);
        // Eine SAS gilt nur für den Speicher, der sie signiert hat. Ein Azure-Endpunkt vor einer lokal
        // signierten SAS (oder umgekehrt ein Loopback-Endpunkt vor einer Azure-SAS) wäre immer ungültig.
        if (IsAzureBlobHost(browserEndpoint) && !IsAzureBlobHost(signed))
        {
            logger.LogError("Storage.EndpointMismatch PublicHost {PublicHost} SigningHost {SigningHost}", browserEndpoint.Host, signed.Host);
            throw new InvalidOperationException("Speicherkonfiguration widersprüchlich: Der öffentliche Blob-Endpunkt zeigt auf Azure, das Portal nutzt aber den lokalen Storage. Im Adminbereich entweder auf Azure-Storage umschalten oder den lokalen Endpunkt eintragen.");
        }
        if (IsAzureBlobHost(signed) && browserEndpoint.IsLoopback) return signed;
        return new UriBuilder(signed) { Scheme = browserEndpoint.Scheme, Host = browserEndpoint.Host, Port = browserEndpoint.Port }.Uri;
    }
    private static bool IsAzureBlobHost(Uri uri) => uri.Host.Contains(".blob.core.", StringComparison.OrdinalIgnoreCase);
    private BlockBlobClient TempBlob(string name) => service.GetBlobContainerClient(_temporaryContainer).GetBlockBlobClient(name);
    private BlobClient VideoBlob(string name) => service.GetBlobContainerClient(_videoContainer).GetBlobClient(name);

}

public static class Mp4BrandValidator
{
    private static readonly HashSet<string> SupportedBrands = new(StringComparer.Ordinal)
    {
        "isom", "iso2", "iso5", "iso6", "mp41", "mp42", "mp71", "avc1", "M4V ", "F4V ", "F4P ", "dash", "MSNV", "M4VH", "M4VP"
    };

    public static string Validate(ReadOnlySpan<byte> data)
    {
        // Inspect ISO-BMFF top-level boxes instead of trusting filename or browser MIME.
        var offset = 0;
        while (offset + 8 <= data.Length)
        {
            var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            var type = System.Text.Encoding.ASCII.GetString(data.Slice(offset + 4, 4));
            var headerSize = 8;
            ulong actualSize = size;
            if (size == 1 && offset + 16 <= data.Length)
            {
                actualSize = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(data.Slice(offset + 8, 8));
                headerSize = 16;
            }
            if (type == "ftyp")
            {
                if (actualSize < (ulong)headerSize + 8 || offset + headerSize + 8 > data.Length)
                    throw new InvalidDataException("Die MP4-Dateitypbox ist unvollständig.");
                var majorBrand = System.Text.Encoding.ASCII.GetString(data.Slice(offset + headerSize, 4));
                if (SupportedBrands.Contains(majorBrand)) return majorBrand;

                // Some editors use a private major brand while declaring a
                // standard MP4 profile among the compatible brands.
                var boxEnd = actualSize > (ulong)(data.Length - offset)
                    ? data.Length
                    : offset + (int)actualSize;
                for (var brandOffset = offset + headerSize + 8; brandOffset + 4 <= boxEnd; brandOffset += 4)
                {
                    var compatibleBrand = System.Text.Encoding.ASCII.GetString(data.Slice(brandOffset, 4));
                    if (SupportedBrands.Contains(compatibleBrand)) return compatibleBrand;
                }
                throw new InvalidDataException($"Die MP4-Datei deklariert die Hauptmarke '{majorBrand}', aber keine unterstützte kompatible MP4-Marke.");
            }
            if (actualSize < (ulong)headerSize || actualSize > (ulong)(data.Length - offset)) break;
            offset += (int)actualSize;
        }
        throw new InvalidDataException("Kein unterstützter MP4-Container erkannt. MOV/QuickTime und andere Formate werden nicht als MP4 akzeptiert.");
    }
}
