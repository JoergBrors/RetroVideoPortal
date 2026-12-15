using System.Diagnostics;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;

namespace RetroVideoPortal.Transcoder;

/// <summary>Misst den Durchsatz mit einer erzeugten Testquelle. Es werden nur gemessene Werte ausgegeben.</summary>
public static class Benchmark
{
    public sealed record Result(int Jobs, double WallSeconds, double Throughput);

    public static async Task<List<Result>> RunAsync(int[] levels, int seconds, TextWriter output, CancellationToken ct)
    {
        var results = new List<Result>();
        var work = Directory.CreateTempSubdirectory("rvp-bench-");
        try
        {
            var working = await Conversion.DetectEncodersAsync(Environment.GetEnvironmentVariable("WORKER_VAAPI_DEVICE") ?? "/dev/dri/renderD128", ct);
            var encoder = Encoders.Choose(Environment.GetEnvironmentVariable("WORKER_ENCODER"), working);
            var source = Path.Combine(work.FullName, "source.mp4");
            await Conversion.GenerateTestSourceAsync(source, seconds, ct);
            var probe = await Conversion.ProbeAsync(source, ct);
            var profile = TranscodeProfiles.Resolve(new TranscodeSettings(Profile: "Balanced"));
            output.WriteLine($"Messung mit synthetischer Quelle: {probe.Width}x{probe.Height}, {probe.DurationSeconds:0.#} s, Profil Balanced, Encoder {encoder}, {Environment.ProcessorCount} logische Prozessoren");
            output.WriteLine("Parallel | Dauer (s) | Durchsatz (Videosekunden je Sekunde)");
            foreach (var jobs in levels)
            {
                var watch = Stopwatch.StartNew();
                await Task.WhenAll(Enumerable.Range(0, jobs).Select(async i =>
                {
                    var target = Directory.CreateDirectory(Path.Combine(work.FullName, $"out-{jobs}-{i}")).FullName;
                    await Conversion.BuildHlsAsync(source, target, probe, profile, new Conversion.HlsOptions(encoder), _ => { }, ct);
                }));
                watch.Stop();
                var result = new Result(jobs, watch.Elapsed.TotalSeconds, jobs * probe.DurationSeconds / watch.Elapsed.TotalSeconds);
                results.Add(result);
                output.WriteLine($"{jobs,8} | {result.WallSeconds,9:0.0} | {result.Throughput,6:0.00}");
            }
            if (results.Count > 0) output.WriteLine($"Bester gemessener Durchsatz: {results.Max(r => r.Throughput):0.00} bei {results.MaxBy(r => r.Throughput)!.Jobs} parallelen Aufträgen. Das ist eine Messung dieses Laufs, keine Garantie.");
        }
        finally { work.Delete(recursive: true); }
        return results;
    }
}
