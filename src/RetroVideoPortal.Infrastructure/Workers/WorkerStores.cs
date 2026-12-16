using System.Collections.Concurrent;
using System.Text.Json;
using Azure;
using Azure.Data.Tables;

namespace RetroVideoPortal.Infrastructure.Workers;

public sealed record Versioned<T>(T Value, string ETag);

/// <summary>Kleiner Dokumentspeicher mit ETag, damit Jobübernahme und Codeverbrauch atomar sind.</summary>
public interface IDocumentStore<T> where T : class
{
    Task AddAsync(string id, T value, CancellationToken ct = default);
    Task<Versioned<T>?> GetAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<Versioned<T>>> ListAsync(CancellationToken ct = default);
    /// <returns>false, wenn der Eintrag inzwischen geändert wurde.</returns>
    Task<bool> TryUpdateAsync(string id, T value, string etag, CancellationToken ct = default);
    Task DeleteAsync(string id, CancellationToken ct = default);
}

public sealed class TableDocumentStore<T>(TableServiceClient service, string tableName) : IDocumentStore<T> where T : class
{
    private const string Partition = "items";
    private readonly TableClient _table = service.GetTableClient(tableName);
    private volatile bool _created;

    private async Task EnsureAsync(CancellationToken ct)
    {
        if (_created) return;
        await _table.CreateIfNotExistsAsync(ct);
        _created = true;
    }

    private static TableEntity Entity(string id, T value) => new(Partition, id) { ["Json"] = JsonSerializer.Serialize(value) };
    private static Versioned<T> Read(TableEntity entity) => new(JsonSerializer.Deserialize<T>(entity.GetString("Json"))!, entity.ETag.ToString());

    public async Task AddAsync(string id, T value, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await _table.AddEntityAsync(Entity(id, value), ct);
    }

    public async Task<Versioned<T>?> GetAsync(string id, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        var found = await _table.GetEntityIfExistsAsync<TableEntity>(Partition, id, cancellationToken: ct);
        return found.HasValue ? Read(found.Value!) : null;
    }

    public async Task<IReadOnlyList<Versioned<T>>> ListAsync(CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        var result = new List<Versioned<T>>();
        await foreach (var entity in _table.QueryAsync<TableEntity>(x => x.PartitionKey == Partition, cancellationToken: ct)) result.Add(Read(entity));
        return result;
    }

    public async Task<bool> TryUpdateAsync(string id, T value, string etag, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        try
        {
            await _table.UpdateEntityAsync(Entity(id, value), new ETag(etag), TableUpdateMode.Replace, ct);
            return true;
        }
        catch (RequestFailedException e) when (e.Status is 404 or 409 or 412) { return false; }
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await _table.DeleteEntityAsync(Partition, id, ETag.All, ct);
    }
}

/// <summary>Für Tests.</summary>
public sealed class MemoryDocumentStore<T> : IDocumentStore<T> where T : class
{
    private readonly ConcurrentDictionary<string, Versioned<T>> _items = new();
    public Task AddAsync(string id, T value, CancellationToken ct = default) =>
        _items.TryAdd(id, new(value, Guid.NewGuid().ToString("N"))) ? Task.CompletedTask : throw new InvalidOperationException("Eintrag existiert bereits.");
    public Task<Versioned<T>?> GetAsync(string id, CancellationToken ct = default) => Task.FromResult(_items.GetValueOrDefault(id));
    public Task<IReadOnlyList<Versioned<T>>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Versioned<T>>>(_items.Values.ToArray());
    public Task<bool> TryUpdateAsync(string id, T value, string etag, CancellationToken ct = default) =>
        Task.FromResult(_items.TryGetValue(id, out var current) && current.ETag == etag && _items.TryUpdate(id, new(value, Guid.NewGuid().ToString("N")), current));
    public Task DeleteAsync(string id, CancellationToken ct = default) { _items.TryRemove(id, out _); return Task.CompletedTask; }
}
