using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using RetroVideoPortal.Infrastructure.Persistence;

namespace RetroVideoPortal.Web.Pages.Admin;

public sealed class IndexModel(UserManager<PortalUser> users, RoleManager<IdentityRole> roles,
    HealthCheckService health) : PageModel
{
    [BindProperty] public CreateInput Input { get; set; } = new();
    public List<UserRow> Users { get; private set; } = [];
    public string? Notice { get; private set; }
    public string? TemporaryPassword { get; private set; }
    public string HealthStatus { get; private set; } = "unknown";

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (!ModelState.IsValid) { await LoadAsync(); return Page(); }
        var existing = await users.FindByEmailAsync(Input.Email.Trim());
        if (existing is not null) { ModelState.AddModelError("Input.Email", "Diese E-Mail-Adresse ist bereits vorhanden."); await LoadAsync(); return Page(); }
        var roleName = Input.Role == "Admin" ? "Admin" : "Uploader";
        if (!await roles.RoleExistsAsync(roleName)) { ModelState.AddModelError("Input.Role", "Unbekannte Rolle."); await LoadAsync(); return Page(); }
        TemporaryPassword = CreatePassword();
        var user = new PortalUser { Email = Input.Email.Trim(), UserName = Input.Email.Trim(), EmailConfirmed = true, MustChangePassword = true, CreatedUtc = DateTimeOffset.UtcNow };
        var result = await users.CreateAsync(user, TemporaryPassword);
        if (result.Succeeded) result = await users.AddToRoleAsync(user, roleName);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors) ModelState.AddModelError(string.Empty, error.Description);
            TemporaryPassword = null;
        }
        else Notice = $"Benutzer {user.Email} mit Rolle {roleName} wurde angelegt.";
        Input = new();
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostToggleDisabledAsync(string userId)
    {
        var target = await users.FindByIdAsync(userId);
        if (target is null) return NotFound();
        if (target.Id == users.GetUserId(User)) { Notice = "Das eigene Konto kann hier nicht deaktiviert werden."; await LoadAsync(); return Page(); }
        if (!target.IsDisabled && await users.IsInRoleAsync(target, "Admin") && (await users.GetUsersInRoleAsync("Admin")).Count <= 1)
        { Notice = "Der letzte Administrator kann nicht deaktiviert werden."; await LoadAsync(); return Page(); }
        target.IsDisabled = !target.IsDisabled;
        await users.UpdateSecurityStampAsync(target);
        await users.UpdateAsync(target);
        Notice = target.IsDisabled ? "Benutzer deaktiviert." : "Benutzer aktiviert.";
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostToggleUploaderAsync(string userId)
    {
        var target = await users.FindByIdAsync(userId);
        if (target is null) return NotFound();
        if (await users.IsInRoleAsync(target, "Uploader")) await users.RemoveFromRoleAsync(target, "Uploader");
        else await users.AddToRoleAsync(target, "Uploader");
        await users.UpdateSecurityStampAsync(target);
        Notice = "Uploader-Rolle aktualisiert.";
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostToggleAdminAsync(string userId)
    {
        var target = await users.FindByIdAsync(userId);
        if (target is null) return NotFound();
        if (target.Id == users.GetUserId(User)) { Notice = "Das eigene Admin-Recht kann hier nicht entfernt werden."; await LoadAsync(); return Page(); }
        if (await users.IsInRoleAsync(target, "Admin"))
        {
            if ((await users.GetUsersInRoleAsync("Admin")).Count <= 1) { Notice = "Der letzte Administrator kann nicht entfernt werden."; await LoadAsync(); return Page(); }
            await users.RemoveFromRoleAsync(target, "Admin");
        }
        else await users.AddToRoleAsync(target, "Admin");
        await users.UpdateSecurityStampAsync(target);
        Notice = "Admin-Rolle aktualisiert.";
        await LoadAsync();
        return Page();
    }

    private async Task LoadAsync()
    {
        Users.Clear();
        var current = users.GetUserId(User);
        foreach (var user in await users.Users.OrderBy(x => x.Email).ToListAsync())
            Users.Add(new UserRow(user.Id, user.Email ?? "", await users.GetRolesAsync(user), user.IsDisabled, user.Id == current));
        var report = await health.CheckHealthAsync();
        HealthStatus = report.Status.ToString();
    }

    private static string CreatePassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lower = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string symbols = "!@$%*-_+?";
        const string alphabet = upper + lower + digits + symbols;
        var chars = new List<char> { Pick(upper), Pick(lower), Pick(digits), Pick(symbols) };
        while (chars.Count < 24) chars.Add(Pick(alphabet));
        return string.Concat(chars.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)));
        static char Pick(string source) => source[RandomNumberGenerator.GetInt32(source.Length)];
    }

    public sealed class CreateInput { [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.EmailAddress] public string Email { get; set; } = ""; public string Role { get; set; } = "Uploader"; }
    public sealed record UserRow(string Id, string Email, IList<string> Roles, bool Disabled, bool IsCurrent);
}
