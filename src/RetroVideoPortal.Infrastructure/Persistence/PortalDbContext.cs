using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using RetroVideoPortal.Core;

namespace RetroVideoPortal.Infrastructure.Persistence;

public sealed class PortalDbContext(DbContextOptions<PortalDbContext> options)
    : IdentityDbContext<PortalUser, IdentityRole, string>(options)
{
    public DbSet<UploadSessionEntity> UploadSessions => Set<UploadSessionEntity>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<UploadSessionEntity>().HasKey(x => x.Id);
        builder.Entity<UploadSessionEntity>().HasIndex(x => new { x.OwnerId, x.Status, x.ExpiresUtc });
        builder.Entity<UploadSessionEntity>().Property(x => x.Status).HasConversion<string>();
    }
}

public sealed class UploadSessionEntity
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string OwnerId { get; set; } = "";
    public string TempBlobName { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresUtc { get; set; }
    public UploadStatus Status { get; set; } = UploadStatus.Created;
}
