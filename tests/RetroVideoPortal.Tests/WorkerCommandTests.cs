using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Workers;
using RetroVideoPortal.Transcoder;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class WorkerCommandTests
{
    private sealed class Target : IRemoteTarget
    {
        public readonly List<string> Calls = [];
        public Task DoctorAsync(TextWriter o) { Calls.Add("doctor"); o.Write("ok\u001b[31m\r\n"); return Task.CompletedTask; }
        public void WriteStatus(TextWriter o) => Calls.Add("status");
        public Task BenchmarkAsync(int[] levels, int seconds, TextWriter o, CancellationToken ct) { Calls.Add($"bench {string.Join('-', levels)} {seconds}"); return Task.CompletedTask; }
        public Task DetectEncodersAsync(TextWriter o, CancellationToken ct) => Task.CompletedTask;
        public void ClearCache(TextWriter o) => Calls.Add("clear");
        public void SetPaused(bool paused) => Calls.Add($"pause {paused}");
    }

    [Fact]
    public async Task OnlyListedCommandsRunWithClampedNumbersAndCleanOutput()
    {
        var target = new Target();
        var commands = new RemoteCommands(target);
        await commands.RunAsync(WorkerCommandKind.Benchmark, 9999, 9999, default);
        var output = await commands.RunAsync(WorkerCommandKind.Doctor, 1, 10, default);
        await commands.RunAsync((WorkerCommandKind)42, 1, 10, default);
        Assert.Equal(["bench 1-2-4 30", "doctor"], target.Calls);
        Assert.Equal("ok[31m\n", output);
    }

    [Fact]
    public async Task CommandIsDeliveredOnceAndOutputOnlyAcceptedForIt()
    {
        var registry = new WorkerRegistry(new MemoryDocumentStore<WorkerRecord>(), TimeProvider.System);
        var id = (await registry.CreateAsync("x", TimeSpan.FromMinutes(5))).WorkerId;
        Assert.False(await registry.QueueCommandAsync(id, (WorkerCommandKind)42, 1, 10));
        Assert.True(await registry.QueueCommandAsync(id, WorkerCommandKind.Doctor, 1, 10));
        Assert.False(await registry.QueueCommandAsync(id, WorkerCommandKind.Status, 1, 10));
        var command = (await registry.TakeCommandAsync(id))!;
        Assert.Null(await registry.TakeCommandAsync(id));
        Assert.False(await registry.ReportCommandAsync(id, "falsch", "x", true));
        Assert.True(await registry.ReportCommandAsync(id, command.Id, new string('a', 100_000), true));
        Assert.Equal(WorkerCommand.MaxOutput, (await registry.ListAsync()).Single().Command!.Output.Length);
        Assert.False(await registry.ReportCommandAsync(id, command.Id, "nochmal", true));
    }
}
