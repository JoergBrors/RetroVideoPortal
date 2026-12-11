using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RetroVideoPortal.Core;
using RetroVideoPortal.Infrastructure.Persistence;
using RetroVideoPortal.Infrastructure.Storage;
using Xunit;

namespace RetroVideoPortal.Tests;

public sealed class UploadSessionQueriesTests
{
    [Fact]
    public async Task QuotaAndCleanupQueriesEvaluateExpiryAgainstSqliteRows()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<PortalDbContext>().UseSqlite(connection).Options;
        await using var db = new PortalDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var now = DateTimeOffset.UtcNow;
        db.UploadSessions.AddRange(
            Session("active", "owner-1", 100, now.AddHours(1), UploadStatus.Uploading),
            Session("expired", "owner-1", 200, now.AddMinutes(-1), UploadStatus.Failed),
            Session("finalized", "owner-1", 300, now.AddHours(1), UploadStatus.Finalized),
            Session("other-owner", "owner-2", 400, now.AddHours(1), UploadStatus.Uploading));
        await db.SaveChangesAsync();

        var activeBytes = await UploadSessionQueries.SumActiveBytesAsync(db, "owner-1", now);
        var expired = await UploadSessionQueries.GetExpiredAsync(db, now);

        Assert.Equal(100, activeBytes);
        Assert.Single(expired);
        Assert.Equal("expired", expired[0].Id);
    }

    private static UploadSessionEntity Session(string id, string ownerId, long size, DateTimeOffset expires, UploadStatus status) => new()
    {
        Id = id,
        OwnerId = ownerId,
        SizeBytes = size,
        ExpiresUtc = expires,
        Status = status
    };
}
