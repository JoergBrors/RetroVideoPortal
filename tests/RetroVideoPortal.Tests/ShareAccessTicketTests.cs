using System.Reflection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Security;
using RetroVideoPortal.Infrastructure.Services;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class ShareAccessTicketTests
{
    [Fact]
    public void TicketIsProtectedAndCarriesShareIdAndExpiry()
    {
        using var sandbox = new TestDirectory();
        var workflow = CreateWorkflow(sandbox.Path);
        var ticket = workflow.CreateAccessTicket("share-123", DateTimeOffset.UtcNow.AddMinutes(2));

        var decoded = workflow.ReadAccessTicket(ticket);

        Assert.NotNull(decoded);
        Assert.Equal("share-123", decoded.Value.ShareId);
        Assert.True(decoded.Value.ExpiresUtc > DateTimeOffset.UtcNow);
        Assert.Null(workflow.ReadAccessTicket(ticket + "tampered"));
    }

    [Fact]
    public void TicketCannotOutliveTheShare()
    {
        using var sandbox = new TestDirectory();
        var workflow = CreateWorkflow(sandbox.Path);
        var ticket = workflow.CreateAccessTicket("expired-share", DateTimeOffset.UtcNow.AddSeconds(-1));

        Assert.Null(workflow.ReadAccessTicket(ticket));
    }

    [Fact]
    public async Task OneTimeLinkIsConsumedAfterSuccessfulCodeAndCannotBeRedeemedAgain()
    {
        using var sandbox = new TestDirectory();
        var (workflow, secrets, store) = CreateWorkflowWithStore(sandbox.Path);
        const string rawToken = "one-time-token";
        var now = DateTimeOffset.UtcNow;
        store.Share = new ShareRecord("share-1", "owner", "video-1", "video-1", "recipient@example.test", "",
            ShareMode.DeliveryOnly, now, now.AddHours(1), secrets.HashAccessToken(rawToken), false, MailStatus.Sent, false,
            OneTime: true);
        store.Challenge = new ChallengeRecord("share-1", secrets.HashCode("123456"), now.AddMinutes(10), 0, now, null);

        Assert.True(await workflow.VerifyCodeAsync(rawToken, "123456", CancellationToken.None));
        Assert.NotNull(store.Share.LinkConsumedUtc);
        Assert.False(await workflow.VerifyCodeAsync(rawToken, "123456", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.RequestCodeAsync(rawToken, CancellationToken.None));
    }

    [Fact]
    public async Task ShareCannotBeCreatedBeforeUploadSessionIsCompleted()
    {
        using var sandbox = new TestDirectory();
        var (workflow, _, store) = CreateWorkflowWithStore(sandbox.Path);
        var now = DateTimeOffset.UtcNow;
        store.UploadSession = new UploadSessionRecord("video-1", "owner", "video-1/source.mp4", "clip.mp4",
            "Clip", "", 100, now.AddMinutes(-1), now.AddHours(1), UploadStatus.Finalizing);
        var video = new VideoVersion("video-1", "owner", "Clip", "", "video-1/version-001.mp4",
            "clip.mp4", 100, "", 1, now, false, "etag", "video/mp4");

        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.CreateShareAsync("owner", video,
            "recipient@example.test", "", ShareMode.DeliveryOnly, now.AddMinutes(30), false, CancellationToken.None));
    }

    private static ShareWorkflow CreateWorkflow(string directory)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataDirectory"] = directory,
            ["Portal:BaseUrl"] = "http://localhost:8080"
        }).Build();
        var dataProtection = DataProtectionProvider.Create(new DirectoryInfo(directory));
        return new ShareWorkflow(DispatchProxy.Create<IPortalStore, UnusedPortalStore>(), new UnusedMailSender(),
            new PortalSecrets(configuration, directory), dataProtection, configuration);
    }

    private static (ShareWorkflow Workflow, PortalSecrets Secrets, WorkflowPortalStore Store) CreateWorkflowWithStore(string directory)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DataDirectory"] = directory,
            ["Portal:BaseUrl"] = "http://localhost:8080"
        }).Build();
        var secrets = new PortalSecrets(configuration, directory);
        var store = DispatchProxy.Create<IPortalStore, WorkflowPortalStore>();
        var programmableStore = (WorkflowPortalStore)(object)store;
        return (new ShareWorkflow(store, new UnusedMailSender(), secrets,
            DataProtectionProvider.Create(new DirectoryInfo(directory)), configuration), secrets, programmableStore);
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rvp-test-" + Guid.NewGuid().ToString("N"));
        public TestDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    public class UnusedPortalStore : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new NotSupportedException("Storage should not be called by ticket-only tests.");
    }

    public class WorkflowPortalStore : DispatchProxy
    {
        public ShareRecord? Share { get; set; }
        public ChallengeRecord? Challenge { get; set; }
        public UploadSessionRecord? UploadSession { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IPortalStore.FindShareByTokenDigestAsync) => Task.FromResult(Share),
            nameof(IPortalStore.GetUploadSessionAsync) => Task.FromResult(UploadSession),
            nameof(IPortalStore.GetChallengeAsync) => Task.FromResult(Challenge),
            nameof(IPortalStore.UpdateChallengeIfCurrentAsync) => UpdateChallenge((ChallengeRecord)args![0]!, (ChallengeRecord)args[1]!),
            nameof(IPortalStore.TryConsumeOneTimeLinkAsync) => ConsumeLink((DateTimeOffset)args![1]!),
            _ => throw new NotSupportedException($"Unexpected store method: {targetMethod?.Name}")
        };

        private Task<bool> UpdateChallenge(ChallengeRecord current, ChallengeRecord next)
        {
            if (Challenge != current) return Task.FromResult(false);
            Challenge = next;
            return Task.FromResult(true);
        }

        private Task<bool> ConsumeLink(DateTimeOffset consumedUtc)
        {
            if (Share is null || Share.LinkConsumedUtc.HasValue) return Task.FromResult(false);
            Share = Share with { LinkConsumedUtc = consumedUtc };
            return Task.FromResult(true);
        }
    }

    private sealed class UnusedMailSender : IPortalMailSender
    {
        public Task SendShareLinkAsync(string recipient, string title, string message, string link, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SendAccessCodeAsync(string recipient, string title, string code, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
