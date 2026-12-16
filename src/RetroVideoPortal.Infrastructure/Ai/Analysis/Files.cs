using System.Collections.Concurrent;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs.Models;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Storage;

namespace RetroVideoPortal.Infrastructure.Ai.Analysis;

/// <summary>Private Ablage für Bilder (im Ausgabecontainer des Extraktionsauftrags) und für Ergebnisse.</summary>
public interface IAnalysisFiles
{
    Task<byte[]?> ReadFrameFileAsync(TranscodeJob extraction, string name, CancellationToken ct);
    Task DeleteFramesAsync(TranscodeJob extraction, CancellationToken ct);
    Task<string?> ReadAsync(string name, CancellationToken ct);
    Task WriteAsync(string name, string content, CancellationToken ct);
    Task DeleteAsync(string name, CancellationToken ct);
    Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct);
}

public sealed class BlobAnalysisFiles(BlobVideoStorage blobs) : IAnalysisFiles
{
    private const string Container = "ai-analysis";

    public async Task<byte[]?> ReadFrameFileAsync(TranscodeJob extraction, string name, CancellationToken ct)
    {
        var blob = blobs.GetContainer(HlsLayout.GenerationContainerFor(extraction.SourceBlob, extraction.OutputGeneration)).GetBlobClient(name);
        try
        {
            if ((await blob.GetPropertiesAsync(cancellationToken: ct)).Value.ContentLength > 8 * 1024 * 1024) return null;
            return (await blob.DownloadContentAsync(ct)).Value.Content.ToArray();
        }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }

    public async Task DeleteFramesAsync(TranscodeJob extraction, CancellationToken ct) =>
        await blobs.GetContainer(HlsLayout.GenerationContainerFor(extraction.SourceBlob, extraction.OutputGeneration)).DeleteIfExistsAsync(cancellationToken: ct);

    public async Task<string?> ReadAsync(string name, CancellationToken ct)
    {
        try { return (await blobs.GetContainer(Container).GetBlobClient(name).DownloadContentAsync(ct)).Value.Content.ToString(); }
        catch (RequestFailedException e) when (e.Status == 404) { return null; }
    }

    public async Task WriteAsync(string name, string content, CancellationToken ct)
    {
        var container = blobs.GetContainer(Container);
        await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);
        await container.GetBlobClient(name).UploadAsync(BinaryData.FromString(content), overwrite: true, ct);
    }

    public async Task DeleteAsync(string name, CancellationToken ct)
    {
        try { await blobs.GetContainer(Container).GetBlobClient(name).DeleteIfExistsAsync(cancellationToken: ct); }
        catch (RequestFailedException e) when (e.Status == 404) { }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct)
    {
        var names = new List<string>();
        try
        {
            await foreach (var blob in blobs.GetContainer(Container).GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix, ct)) names.Add(blob.Name);
        }
        catch (RequestFailedException e) when (e.Status == 404) { }
        return names;
    }
}

/// <summary>Für Tests.</summary>
public sealed class MemoryAnalysisFiles : IAnalysisFiles
{
    public ConcurrentDictionary<string, string> Texts { get; } = new();
    public ConcurrentDictionary<string, byte[]> Frames { get; } = new();
    public void AddFrames(TranscodeJob extraction, FrameManifest manifest)
    {
        Frames[extraction.JobId + "/manifest.json"] = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonSerializerOptions.Web);
        foreach (var frame in manifest.Frames) Frames[extraction.JobId + "/" + frame.Blob] = [0xFF, 0xD8, 0xFF, 0xD9];
    }
    public Task<byte[]?> ReadFrameFileAsync(TranscodeJob extraction, string name, CancellationToken ct) => Task.FromResult(Frames.GetValueOrDefault(extraction.JobId + "/" + name));
    public Task DeleteFramesAsync(TranscodeJob extraction, CancellationToken ct)
    {
        foreach (var key in Frames.Keys.Where(k => k.StartsWith(extraction.JobId + "/", StringComparison.Ordinal))) Frames.TryRemove(key, out _);
        return Task.CompletedTask;
    }
    public Task<string?> ReadAsync(string name, CancellationToken ct) => Task.FromResult(Texts.GetValueOrDefault(name));
    public Task WriteAsync(string name, string content, CancellationToken ct) { Texts[name] = content; return Task.CompletedTask; }
    public Task DeleteAsync(string name, CancellationToken ct) { Texts.TryRemove(name, out _); return Task.CompletedTask; }
    public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(Texts.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray());
}
