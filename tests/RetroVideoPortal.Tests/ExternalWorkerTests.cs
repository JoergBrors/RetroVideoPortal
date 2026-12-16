using RetroVideoPortal.Transcoder;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class ExternalWorkerTests
{
    [Theory]
    [InlineData("https://portal.example.org", false, true)]
    [InlineData("http://portal.example.org", false, false)]
    [InlineData("http://portal.example.org", true, false)]
    [InlineData("http://localhost:8080", false, false)]
    [InlineData("http://localhost:8080", true, true)]
    [InlineData("http://127.0.0.1:8080", true, true)]
    [InlineData("ftp://localhost", true, false)]
    public void PortalMustUseHttpsExceptForExplicitLocalhostTests(string url, bool allowInsecure, bool accepted) =>
        Assert.Equal(accepted, Cli.IsAcceptablePortal(new Uri(url), allowInsecure));

    [Fact]
    public void ProtectedFileStoreKeepsSecretsOutOfTheConfigFile()
    {
        var home = Directory.CreateTempSubdirectory("rvp-home-").FullName;
        try
        {
            var configPath = Path.Combine(home, "worker.json");
            new WorkerConfig("https://p/", "abc", "Test").Write(configPath);
            var identities = new ExternalIdentityStore(configPath, new ProtectedFileSecretStore(home));
            Assert.Null(identities.Load());

            identities.Save(new WorkerIdentity("abc", "geheim-123"));
            Assert.Equal(new WorkerIdentity("abc", "geheim-123"), identities.Load());
            Assert.DoesNotContain("geheim-123", File.ReadAllText(configPath));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Directory.GetFiles(home, "secret-*").Single()));

            identities.Delete();
            Assert.Null(identities.Load());
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    [Fact]
    public void DpapiStoreEncryptsTheSecretOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var home = Directory.CreateTempSubdirectory("rvp-dpapi-").FullName;
        try
        {
            var store = new DpapiSecretStore(home);
            store.Set("w1", "geheim-456");
            Assert.Equal("geheim-456", store.Get("w1"));
            Assert.DoesNotContain("geheim-456", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Directory.GetFiles(home).Single())));
            store.Delete("w1");
            Assert.Null(store.Get("w1"));
        }
        finally { Directory.Delete(home, recursive: true); }
    }

    [Fact]
    public void FileIdentityStoreRoundTripsForTheDockerWorker()
    {
        var directory = Directory.CreateTempSubdirectory("rvp-id-").FullName;
        try
        {
            var store = new FileIdentityStore(directory);
            Assert.Null(store.Load());
            store.Save(new WorkerIdentity("id", "secret"));
            Assert.Equal("secret", store.Load()!.Secret);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
