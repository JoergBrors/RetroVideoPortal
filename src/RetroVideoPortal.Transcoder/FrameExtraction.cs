using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using RetroVideoPortal.Core;
using RetroVideoPortal.Transcoder;

/// <summary>
/// Holt Einzelbilder per Sprung (<c>-ss</c> vor <c>-i</c>): je Bild wird nur ab dem vorherigen Keyframe dekodiert.
/// Ton wird nie gelesen. Rotation wendet FFmpeg selbst an.
/// </summary>
public static class FrameExtraction
{
    public sealed record Probe(double Duration, int Width, int Height, string ColorTransfer)
    {
        public bool IsHdr => ColorTransfer is "smpte2084" or "arib-std-b67";

        public static Probe Parse(string json)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var video = root.GetProperty("streams").EnumerateArray().First();
            var duration = double.Parse(root.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
            return new(duration, video.GetProperty("width").GetInt32(), video.GetProperty("height").GetInt32(),
                video.TryGetProperty("color_transfer", out var t) ? t.GetString() ?? "" : "");
        }
    }

    /// <summary>Gleichmäßige Stichproben in der Mitte ihrer Abschnitte.</summary>
    public static IReadOnlyList<double> UniformTimestamps(double duration, int count) =>
        Enumerable.Range(0, count).Select(i => Math.Round((i + 0.5) * duration / count, 3)).ToArray();

    /// <summary>Differenz-Hash aus 9×8 Graustufen.</summary>
    public static ulong Hash(ReadOnlySpan<byte> gray)
    {
        ulong hash = 0;
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
                if (gray[y * 9 + x] > gray[y * 9 + x + 1]) hash |= 1UL << (y * 8 + x);
        return hash;
    }

    public static bool IsBlack(ReadOnlySpan<byte> gray)
    {
        var sum = 0;
        var max = 0;
        foreach (var value in gray) { sum += value; max = Math.Max(max, value); }
        return sum / gray.Length < 24 && max < 48;
    }

    /// <summary>Nur wenn Struktur (Hash) <em>und</em> Helligkeiten nahezu gleich sind; der grobe Hash allein verwirft zu viel.</summary>
    public static bool IsNearDuplicate(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var difference = 0;
        for (var i = 0; i < a.Length; i++) difference += Math.Abs(a[i] - b[i]);
        return difference <= a.Length * 2 && BitOperations.PopCount(Hash(a) ^ Hash(b)) <= 3;
    }

    public static async Task<FrameManifest> RunAsync(string input, FramePlan plan, string output, long sourceFileSize, Func<double, int> countFor,
        Action<int> progress, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var cpu = TimeSpan.Zero;
        var probe = Probe.Parse(System.Text.Encoding.UTF8.GetString((await ProcessAsync(Tools.Ffprobe,
            ["-v", "error", "-select_streams", "V:0", "-show_entries", "stream=width,height,color_transfer:format=duration", "-of", "json", input], ct)).Output));
        var limitations = new List<string>();
        var filters = new List<string>();
        if (probe.IsHdr) limitations.Add("HDR-Quelle: ohne Tonemapping extrahiert, Farben und Helligkeit können abweichen.");
        // Längste Seite begrenzen, Seitenverhältnis erhalten, nie vergrößern.
        var d = plan.MaxImageDimension.ToString(CultureInfo.InvariantCulture);
        filters.Add($"scale=w='min({d},iw)':h='min({d},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2");
        // JPEG-Qualität 1–100 auf die FFmpeg-Skala 31–2 abgebildet.
        var q = Math.Clamp((int)Math.Round(31 - plan.JpegQuality * 29 / 100.0), 2, 31).ToString(CultureInfo.InvariantCulture);

        var timestamps = UniformTimestamps(probe.Duration, countFor(probe.Duration));
        var frames = new List<AiFrame>();
        byte[]? last = null;
        long imageBytes = 0;
        Directory.CreateDirectory(output);
        for (var i = 0; i < timestamps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var at = timestamps[i].ToString("0.###", CultureInfo.InvariantCulture);
            var name = $"frame-{i:0000}.jpg";
            var file = Path.Combine(output, name);
            var result = await ProcessAsync(Tools.Ffmpeg, ["-nostdin", "-v", "error", "-threads", "2", "-ss", at, "-i", input,
                "-filter_complex", $"[0:V:0]split=2[a][b];[a]{string.Join(',', filters)}[img];[b]scale=9:8,format=gray[h]",
                "-map", "[img]", "-frames:v", "1", "-q:v", q, "-y", file, "-map", "[h]", "-frames:v", "1", "-f", "rawvideo", "pipe:1"], ct);
            cpu += result.Cpu;
            progress((i + 1) * 100 / timestamps.Count);
            if (!File.Exists(file) || result.Output.Length < 72) continue;
            var gray = result.Output.AsSpan(0, 72);
            if (plan.RemoveBlackFrames && IsBlack(gray) || plan.RemoveDuplicateFrames && last is not null && IsNearDuplicate(last, gray))
            {
                File.Delete(file);
                continue;
            }
            last = gray.ToArray();
            var data = await File.ReadAllBytesAsync(file, ct);
            var (width, height) = JpegSize(data);
            imageBytes += data.Length;
            frames.Add(new($"f{i:0000}", timestamps[i], data.Length, width, height, Convert.ToHexString(SHA256.HashData(data)), "uniform", name));
        }
        if (frames.Count == 0) throw new InvalidDataException("Keine brauchbaren Einzelbilder gefunden.");
        if (frames.Count < timestamps.Count) limitations.Add($"{timestamps.Count - frames.Count} schwarze oder nahezu gleiche Bilder wurden verworfen.");
        return new(FrameCounts.ExtractionVersion, probe.Duration, frames, new(sourceFileSize, sourceFileSize, 0, true,
            Stopwatch.GetElapsedTime(started).TotalSeconds, cpu.TotalSeconds, frames.Count, imageBytes), limitations);
    }

    public static (int Width, int Height) JpegSize(ReadOnlySpan<byte> data)
    {
        for (var i = 2; i + 8 < data.Length && data[i] == 0xFF; )
        {
            var marker = data[i + 1];
            if (marker is >= 0xC0 and <= 0xC3) return (data[i + 7] << 8 | data[i + 8], data[i + 5] << 8 | data[i + 6]);
            i += 2 + (data[i + 2] << 8 | data[i + 3]);
        }
        return (0, 0);
    }

    private static async Task<(byte[] Output, TimeSpan Cpu)> ProcessAsync(string tool, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Werkzeug nicht startbar.");
        try
        {
            using var output = new MemoryStream();
            var errors = process.StandardError.ReadToEndAsync(ct);
            await process.StandardOutput.BaseStream.CopyToAsync(output, ct);
            await process.WaitForExitAsync(ct);
            await errors;
            TimeSpan cpu;
            try { cpu = process.TotalProcessorTime; }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { cpu = TimeSpan.Zero; }
            return process.ExitCode == 0 ? (output.ToArray(), cpu) : throw new InvalidDataException($"{Path.GetFileNameWithoutExtension(tool)} Exit {process.ExitCode}");
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
