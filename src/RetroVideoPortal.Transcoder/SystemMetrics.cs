using System.Runtime.InteropServices;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Transcoder;

/// <summary>
/// Misst Systemwerte ohne zusätzliche Programme. Linux: /proc; Windows: Win32-API; andere Systeme: nur, was .NET plattformneutral liefert.
/// Nicht Messbares bleibt null und wird im Portal als „nicht verfügbar“ gezeigt.
/// </summary>
public sealed class SystemMetrics(string workDirectory, Func<int> activeJobs, int maxJobs, Func<double?> cacheMb)
{
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private (ulong Idle, ulong Total)? _previous;

    public WorkerMetrics Sample()
    {
        var (total, available) = Memory();
        long? disk = null;
        try { disk = new DriveInfo(workDirectory).AvailableFreeSpace / (1024 * 1024 * 1024); } catch (Exception e) when (e is ArgumentException or IOException) { }
        return new(Environment.ProcessorCount, Cpu(), total, available, disk, activeJobs(), maxJobs,
            (long)(DateTimeOffset.UtcNow - _started).TotalSeconds, cacheMb());
    }

    // Auslastung seit der letzten Messung; die erste Messung hat keinen Vergleichswert.
    private double? Cpu()
    {
        (ulong Idle, ulong Total)? now = OperatingSystem.IsLinux() ? LinuxCpu() : OperatingSystem.IsWindows() ? WindowsCpu() : null;
        if (now is null) return null;
        var before = _previous;
        _previous = now;
        if (before is null || now.Value.Total <= before.Value.Total) return null;
        var total = now.Value.Total - before.Value.Total;
        var idle = now.Value.Idle - before.Value.Idle;
        return Math.Round(100.0 * (total - Math.Min(idle, total)) / total, 1);
    }

    private static (ulong, ulong)? LinuxCpu()
    {
        try
        {
            var parts = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(ulong.Parse).ToArray();
            return (parts[3] + (parts.Length > 4 ? parts[4] : 0), parts.Take(8).Aggregate(0UL, (a, b) => a + b));
        }
        catch (Exception e) when (e is IOException or FormatException or IndexOutOfRangeException or InvalidOperationException) { return null; }
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private static (ulong, ulong)? WindowsCpu() => GetSystemTimes(out var idle, out var kernel, out var user) ? ((ulong)idle, (ulong)(kernel + user)) : null;

    private static (long?, long?) Memory()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var values = File.ReadLines("/proc/meminfo").Select(l => l.Split(':')).Where(x => x.Length == 2)
                    .ToDictionary(x => x[0], x => long.Parse(x[1].Trim().Split(' ')[0]) / 1024);
                return (values.GetValueOrDefault("MemTotal"), values.GetValueOrDefault("MemAvailable"));
            }
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                if (GlobalMemoryStatusEx(ref status)) return ((long)(status.TotalPhys / 1048576), (long)(status.AvailPhys / 1048576));
            }
            var info = GC.GetGCMemoryInfo();
            return (info.TotalAvailableMemoryBytes / 1048576, null);
        }
        catch (Exception e) when (e is IOException or FormatException or KeyNotFoundException) { return (null, null); }
    }
}
