using System.Xml.Linq;
using RetroVideoPortal.Transcoder;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class SetupTests
{
    [Theory]
    [InlineData("", true, true)]
    [InlineData("", false, false)]
    [InlineData(" J ", false, true)]
    [InlineData("nein", true, false)]
    [InlineData("vielleicht", false, false)]
    public void AnswersFallBackToTheDefault(string answer, bool fallback, bool expected) => Assert.Equal(expected, Setup.ParseAnswer(answer, fallback));

    [Fact]
    public void AutostartEntriesEscapeThePath()
    {
        Assert.Equal("\"C:\\a b\\rvp-worker-tray.exe\"", Autostart.WindowsCommand("C:\\a b\\rvp-worker-tray.exe", AgentMode.Tray));
        Assert.EndsWith("run --notify", Autostart.WindowsCommand("x.exe", AgentMode.Background));
        var plist = Autostart.LaunchAgent("/Users/a&<b>/rvp-worker", AgentMode.Background);
        var values = XDocument.Parse(plist[(plist.IndexOf("<plist", StringComparison.Ordinal))..]).Descendants("string").Select(x => x.Value).ToList();
        Assert.Contains("/Users/a&<b>/rvp-worker", values);
        Assert.Contains("run", values);
        Assert.Contains("Exec=\"/home/a b/%%x\\\"y\"", Autostart.DesktopEntry("/home/a b/%x\"y"));
        Assert.Contains("ExecStart=\"/home/a b/rvp-worker\" run --notify", Autostart.SystemdUnit("/home/a b/rvp-worker"));
    }

    [Fact]
    public void UserPathKeepsForeignEntries()
    {
        const string path = "%USERPROFILE%\\tools;C:\\x;";
        var added = CommandLine.Edit(path, "C:\\rvp\\bin", add: true);
        Assert.Equal("%USERPROFILE%\\tools;C:\\x;C:\\rvp\\bin", added);
        Assert.Equal(added, CommandLine.Edit(added, "C:\\RVP\\bin\\", add: true).Replace("C:\\RVP\\bin\\", "C:\\rvp\\bin"));
        Assert.Equal("%USERPROFILE%\\tools;C:\\x", CommandLine.Edit(added, "C:\\rvp\\bin", add: false));
    }

    [Fact]
    public void OnlyWorkerProcessesAreStopped()
    {
        Assert.True(Setup.IsWorkerProcess("rvp-worker-tray"));
        Assert.True(Setup.IsWorkerProcess("rvp-worker-win-x64 (1)"));
        Assert.False(Setup.IsWorkerProcess("ffmpeg"));
        Assert.False(Setup.IsWorkerProcess("explorer"));
    }

    [Fact]
    public void TrayIsFoundUnderItsDownloadName()
    {
        var directory = Directory.CreateTempSubdirectory("setup-").FullName;
        Assert.Null(Setup.FindTray(directory, ".exe"));
        File.WriteAllText(Path.Combine(directory, "rvp-worker-tray-win-x64 (1).exe"), "");
        Assert.NotNull(Setup.FindTray(directory, ".exe"));
    }
}

public sealed class BuildInfoTests
{
    [Fact]
    public void VersionKeepsAShortCommit()
    {
        Assert.Equal("1.1.0+abcdef1", BuildInfo.Short("1.1.0+abcdef1234567890"));
        Assert.Equal("1.1.0", BuildInfo.Short("1.1.0"));
    }

    [Fact]
    public void StatisticsOnlyShowMeasuredValues()
    {
        var activity = new WorkerActivity();
        Assert.DoesNotContain(activity.Snapshot().Statistics(DateTimeOffset.UtcNow), x => x.StartsWith("CPU") || x.StartsWith("Verarbeitet"));
        activity.JobStarted("a", "hls");
        activity.JobUpdate("a", "EncodingHls", 50, "", 60);
        activity.JobFinished("a", true, "fertig");
        var snapshot = activity.Snapshot();
        Assert.Equal(60, snapshot.VideoSeconds);
        Assert.Single(snapshot.Recent);
    }
}
