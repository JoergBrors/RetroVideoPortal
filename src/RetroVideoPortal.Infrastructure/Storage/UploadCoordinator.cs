using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Persistence;

namespace RetroVideoPortal.Infrastructure.Storage;

public sealed class UploadCoordinator(PortalDbContext db, BlobVideoStorage blobs, IPortalStore store, IConfiguration config)
{
    private readonly long _maxFileBytes = config.GetValue<long>("Uploads:MaxFileBytes", 2L * 1024 * 1024 * 1024);
    private readonly long _ownerQuota = config.GetValue<long>("Uploads:MaxBytesPerUser", 10L * 1024 * 1024 * 1024);
    private readonly int _blockSize = config.GetValue("Uploads:BlockSizeBytes", 8 * 1024 * 1024);
    private readonly int _parallelism = config.GetValue("Uploads:Parallelism", 4);
    private readonly int _sessionHours = config.GetValue("Uploads:SessionHours", 24);

    public async Task<UploadStartResponse> StartAsync(string ownerId, UploadStartRequest request, CancellationToken ct)
    {
        var fileName = Path.GetFileName(request.FileName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(fileName) || !fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Version 0.1 akzeptiert ausschließlich MP4-Dateien.");
        if (request.SizeBytes < 16 || request.SizeBytes > _maxFileBytes)
            throw new InvalidDataException($"Die Datei muss zwischen 16 Byte und {_maxFileBytes} Byte groß sein.");
        var title = (request.Title ?? "").Trim();
        if (title.Length is < 1 or > 120) throw new InvalidDataException("Der Titel muss 1 bis 120 Zeichen lang sein.");
        if (request.Description?.Length > 2000) throw new InvalidDataException("Die Beschreibung darf höchstens 2000 Zeichen umfassen.");

        UploadSessionEntity session;
        if (!string.IsNullOrWhiteSpace(request.ExistingUploadId))
        {
            session = await db.UploadSessions.SingleOrDefaultAsync(x => x.Id == request.ExistingUploadId && x.OwnerId == ownerId, ct)
                ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
            if (session.ExpiresUtc <= DateTimeOffset.UtcNow || session.Status is UploadStatus.Finalized or UploadStatus.Cancelled or UploadStatus.Expired)
                throw new InvalidOperationException("Die Upload-Sitzung ist abgelaufen oder geschlossen.");
            if (session.SizeBytes != request.SizeBytes || !string.Equals(session.FileName, fileName, StringComparison.Ordinal))
                throw new InvalidDataException("Die ausgewählte Datei stimmt nicht mit der gespeicherten Upload-Sitzung überein.");
        }
        else
        {
            var videos = await store.ListVideosAsync(ownerId, includeArchived: true, ct);
            var active = await db.UploadSessions.Where(x => x.OwnerId == ownerId && x.ExpiresUtc > DateTimeOffset.UtcNow && x.Status != UploadStatus.Finalized)
                .SumAsync(x => (long?)x.SizeBytes, ct) ?? 0;
            if (videos.Sum(x => x.SizeBytes) + active + request.SizeBytes > _ownerQuota)
                throw new InvalidDataException("Das konfigurierte Speicherlimit für diesen Benutzer würde überschritten.");
            session = new UploadSessionEntity
            {
                Id = Guid.NewGuid().ToString("N"), OwnerId = ownerId,
                TempBlobName = ownerId + "/" + Guid.NewGuid().ToString("N") + ".mp4",
                FileName = fileName, Title = title, Description = request.Description?.Trim() ?? "",
                SizeBytes = request.SizeBytes, CreatedUtc = DateTimeOffset.UtcNow,
                ExpiresUtc = DateTimeOffset.UtcNow.AddHours(_sessionHours), Status = UploadStatus.Created
            };
            db.UploadSessions.Add(session);
        }
        session.Status = UploadStatus.Uploading;
        await db.SaveChangesAsync(ct);
        var sas = blobs.CreateWriteSas(session.TempBlobName, out var expires);
        var uploaded = await blobs.ListUncommittedBlockIdsAsync(session.TempBlobName, ct);
        return new UploadStartResponse(session.Id, sas.ToString(), expires, _blockSize, _parallelism, uploaded);
    }

    public async Task<VideoVersion> CompleteAsync(string ownerId, string uploadId, CancellationToken ct)
    {
        var session = await db.UploadSessions.SingleOrDefaultAsync(x => x.Id == uploadId && x.OwnerId == ownerId, ct)
            ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
        if (session.ExpiresUtc <= DateTimeOffset.UtcNow) throw new InvalidOperationException("Die Upload-Sitzung ist abgelaufen.");
        if (session.Status == UploadStatus.Finalized) throw new InvalidOperationException("Diese Upload-Sitzung wurde bereits finalisiert.");
        session.Status = UploadStatus.Validating;
        await db.SaveChangesAsync(ct);
        var videoId = Guid.NewGuid().ToString("N");
        var finalBlobName = ownerId + "/" + videoId + ".mp4";
        try
        {
            var verified = await blobs.ValidateAndPromoteAsync(session.TempBlobName, finalBlobName, session.SizeBytes, ct);
            var video = new VideoVersion(videoId, ownerId, session.Title, session.Description, finalBlobName,
                session.FileName, verified.Size, verified.Sha256, 1, DateTimeOffset.UtcNow);
            await store.AddVideoAsync(video, ct);
            session.Status = UploadStatus.Finalized;
            await db.SaveChangesAsync(ct);
            return video;
        }
        catch
        {
            session.Status = UploadStatus.Failed;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task CancelAsync(string ownerId, string uploadId, CancellationToken ct)
    {
        var session = await db.UploadSessions.SingleOrDefaultAsync(x => x.Id == uploadId && x.OwnerId == ownerId, ct)
            ?? throw new KeyNotFoundException("Die Upload-Sitzung wurde nicht gefunden.");
        if (session.Status == UploadStatus.Finalized) throw new InvalidOperationException("Finalisierte Versionen können nicht als Upload abgebrochen werden.");
        session.Status = UploadStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        await blobs.DeleteAsync(blobs.TemporaryContainerName, session.TempBlobName, ct);
    }
}
