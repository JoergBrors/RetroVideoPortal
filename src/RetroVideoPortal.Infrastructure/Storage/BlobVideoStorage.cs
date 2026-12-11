using System.Security.Cryptography;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Azure.Storage.Blobs.Specialized;

namespace RetroVideoPortal.Infrastructure.Storage;

public sealed class BlobVideoStorage(BlobServiceClient service, IConfiguration configuration)
{
    private readonly string _temporaryContainer = configuration["Storage:TemporaryContainer"] ?? "video-temp";
    private readonly string _videoContainer = configuration["Storage:VideoContainer"] ?? "videos-private";
    private readonly string? _publicBlobEndpoint = configuration["Storage:PublicBlobEndpoint"];
    private readonly int _sasMinutes = configuration.GetValue("Uploads:SasMinutes", 60);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await service.GetBlobContainerClient(_temporaryContainer).CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);
        await service.GetBlobContainerClient(_videoContainer).CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);
        var properties = (await service.GetPropertiesAsync(cancellationToken: ct)).Value;
        var origin = configuration["Portal:PublicOrigin"] ?? "http://localhost:8080";
        properties.Cors = [new BlobCorsRule
        {
            AllowedOrigins = origin,
            AllowedMethods = "PUT,OPTIONS",
            AllowedHeaders = "content-type,x-ms-version",
            ExposedHeaders = "etag,x-ms-request-id",
            MaxAgeInSeconds = 1800
        }];
        await service.SetPropertiesAsync(properties, cancellationToken: ct);
    }

    public Uri CreateWriteSas(string tempBlobName, out DateTimeOffset expiresUtc)
    {
        var client = TempBlob(tempBlobName);
        expiresUtc = DateTimeOffset.UtcNow.AddMinutes(_sasMinutes);
        var sas = new BlobSasBuilder
        {
            BlobContainerName = _temporaryContainer,
            BlobName = tempBlobName,
            Resource = "b",
            StartsOn = DateTimeOffset.UtcNow.AddMinutes(-5),
            ExpiresOn = expiresUtc
        };
        sas.SetPermissions(BlobSasPermissions.Create | BlobSasPermissions.Write);
        var signed = client.GenerateSasUri(sas);
        if (string.IsNullOrWhiteSpace(_publicBlobEndpoint)) return signed;
        var browserEndpoint = new Uri(_publicBlobEndpoint);
        return new UriBuilder(signed) { Scheme = browserEndpoint.Scheme, Host = browserEndpoint.Host, Port = browserEndpoint.Port }.Uri;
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

    public async Task<(long Size, string Sha256, string Brand)> ValidateAndPromoteAsync(
        string tempBlobName, string finalBlobName, long expectedSize, CancellationToken ct = default)
    {
        var source = TempBlob(tempBlobName);
        var properties = (await source.GetPropertiesAsync(cancellationToken: ct)).Value;
        if (properties.ContentLength != expectedSize)
            throw new InvalidDataException("Die tatsächlich gespeicherte Größe stimmt nicht mit dem Upload überein.");
        if (expectedSize < 16) throw new InvalidDataException("Die Datei ist zu klein für einen gültigen MP4-Container.");
        var header = (await source.DownloadContentAsync(new BlobDownloadOptions { Range = new HttpRange(0, 64 * 1024) }, ct)).Value.Content.ToArray();
        var brand = Mp4BrandValidator.Validate(header);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var stream = await source.OpenReadAsync(cancellationToken: ct))
        {
            var buffer = new byte[1024 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0) hash.AppendData(buffer, 0, read);
        }
        var digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();

        var destination = VideoBlob(finalBlobName);
        if (await destination.ExistsAsync(ct)) throw new InvalidOperationException("Versionsschlüssel existiert bereits.");
        var readSas = new BlobSasBuilder
        {
            BlobContainerName = _temporaryContainer,
            BlobName = tempBlobName,
            Resource = "b",
            StartsOn = DateTimeOffset.UtcNow.AddMinutes(-1),
            ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(10)
        };
        readSas.SetPermissions(BlobSasPermissions.Read);
        var copy = await destination.StartCopyFromUriAsync(source.GenerateSasUri(readSas), cancellationToken: ct);
        await copy.WaitForCompletionAsync(ct);
        var copyStatus = (await destination.GetPropertiesAsync(cancellationToken: ct)).Value.CopyStatus;
        if (copyStatus != CopyStatus.Success)
        {
            await destination.DeleteIfExistsAsync(cancellationToken: ct);
            throw new IOException("Die geprüfte Videoversion konnte nicht sicher übernommen werden.");
        }
        await TempBlob(tempBlobName).DeleteIfExistsAsync(cancellationToken: ct);
        return (properties.ContentLength, digest, brand);
    }

    public Task<Stream> OpenReadAsync(string blobName, CancellationToken ct = default) =>
        VideoBlob(blobName).OpenReadAsync(cancellationToken: ct);

    public async Task DeleteAsync(string container, string blobName, CancellationToken ct = default) =>
        await service.GetBlobContainerClient(container).GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: ct);

    public BlobClient GetVideoClient(string blobName) => VideoBlob(blobName);
    public string TemporaryContainerName => _temporaryContainer;

    private BlockBlobClient TempBlob(string name) => service.GetBlobContainerClient(_temporaryContainer).GetBlockBlobClient(name);
    private BlobClient VideoBlob(string name) => service.GetBlobContainerClient(_videoContainer).GetBlobClient(name);

}

public static class Mp4BrandValidator
{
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
                if (offset + headerSize + 4 > data.Length) break;
                var brand = System.Text.Encoding.ASCII.GetString(data.Slice(offset + headerSize, 4));
                var allowed = new HashSet<string>(StringComparer.Ordinal) { "isom", "iso2", "mp41", "mp42", "avc1", "M4V ", "dash" };
                if (!allowed.Contains(brand)) throw new InvalidDataException($"Der Container '{brand}' ist kein unterstütztes MP4-Profil.");
                return brand;
            }
            if (actualSize < (ulong)headerSize || actualSize > (ulong)(data.Length - offset)) break;
            offset += (int)actualSize;
        }
        throw new InvalidDataException("Kein unterstützter MP4-Container erkannt. MOV/QuickTime und andere Formate werden nicht als MP4 akzeptiert.");
    }
}
