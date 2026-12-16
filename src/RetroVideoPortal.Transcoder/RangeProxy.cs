using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Lokaler Lese-Adapter zwischen FFmpeg und dem Blob: liest blockweise per HTTP-Range, zählt jede Anfrage und jedes Byte,
/// behält gelesene Blöcke und bricht am Limit ab. Die SAS-Adresse bleibt im Prozess und erscheint nie in FFmpeg-Argumenten.
/// </summary>
public sealed class RangeProxy : IAsyncDisposable
{
    private const int BlockSize = 512 * 1024;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) + "/source.mp4";
    private readonly Func<long, long, CancellationToken, Task<byte[]>> _read;
    private readonly long _length, _maxBytes;
    private readonly int _maxRequests;
    private readonly Dictionary<long, byte[]> _blocks = [];
    private readonly Queue<long> _order = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public long BytesRead { get; private set; }
    public int Requests { get; private set; }
    public bool LimitExceeded { get; private set; }
    public string Url { get; }

    /// <param name="read">Liest <c>count</c> Bytes ab <c>offset</c> aus der Quelle.</param>
    public RangeProxy(long length, long maxBytes, int maxRequests, Func<long, long, CancellationToken, Task<byte[]>> read)
    {
        (_length, _maxBytes, _maxRequests, _read) = (length, maxBytes, maxRequests, read);
        _listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}{_path}";
        _loop = AcceptAsync();
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { return; }
            _ = ServeAsync(client);
        }
    }

    // Eine Anfrage je Verbindung; nur GET/HEAD auf den zufälligen Pfad.
    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            var header = new byte[8192];
            var used = 0;
            while (!Encoding.ASCII.GetString(header, 0, used).Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var n = await stream.ReadAsync(header.AsMemory(used), _stop.Token);
                if (n == 0 || (used += n) == header.Length) return;
            }
            var lines = Encoding.ASCII.GetString(header, 0, used).Split("\r\n");
            var request = lines[0].Split(' ');
            Task Head(string status, string extra) => stream.WriteAsync(
                Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{extra}Accept-Ranges: bytes\r\nConnection: close\r\n\r\n"), _stop.Token).AsTask();
            if (request.Length < 2 || request[1] != _path) { await Head("404 Not Found", "Content-Length: 0\r\n"); return; }
            long from = 0, to = _length - 1;
            var range = lines.FirstOrDefault(l => l.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase));
            if (range is not null)
            {
                var parts = range[13..].Split('-');
                if (long.TryParse(parts[0], out var a)) from = a;
                if (parts.Length > 1 && long.TryParse(parts[1], out var b)) to = Math.Min(b, _length - 1);
                if (from >= _length) { await Head("416 Range Not Satisfiable", $"Content-Range: bytes */{_length}\r\nContent-Length: 0\r\n"); return; }
            }
            await Head(range is null ? "200 OK" : "206 Partial Content",
                $"Content-Length: {to - from + 1}\r\n" + (range is null ? "" : $"Content-Range: bytes {from}-{to}/{_length}\r\n"));
            if (request[0] == "HEAD") return;
            // FFmpeg trennt die Verbindung, sobald es genug hat; danach wird kein weiterer Block mehr geholt.
            for (var position = from; position <= to; )
            {
                var block = await BlockAsync(position / BlockSize, _stop.Token);
                if (block is null) return;
                var offset = (int)(position % BlockSize);
                var count = (int)Math.Min(block.Length - offset, to - position + 1);
                if (count <= 0) return;
                await stream.WriteAsync(block.AsMemory(offset, count), _stop.Token);
                position += count;
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
    }

    private async Task<byte[]?> BlockAsync(long index, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_blocks.TryGetValue(index, out var cached)) return cached;
            var offset = index * BlockSize;
            var count = Math.Min(BlockSize, _length - offset);
            if (Requests >= _maxRequests || BytesRead + count > _maxBytes) { LimitExceeded = true; return null; }
            Requests++;
            var data = await _read(offset, count, ct);
            BytesRead += data.Length;
            _blocks[index] = data;
            _order.Enqueue(index);
            // Höchstens 64 MiB im Speicher.
            if (_order.Count > 128) _blocks.Remove(_order.Dequeue());
            return data;
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        await _loop;
    }
}

/// <summary>Das Leselimit wurde erreicht; der Auftrag wird nicht mit einem Volldownload fortgesetzt.</summary>
public sealed class ReadLimitExceededException() : Exception("Leselimit für die Quelle überschritten.");
