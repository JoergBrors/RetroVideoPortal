using Microsoft.AspNetCore.Identity;

namespace RetroVideoPortal.Infrastructure.Persistence;

public sealed class PortalUser : IdentityUser
{
    public bool IsDisabled { get; set; }
    public bool MustChangePassword { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
}
