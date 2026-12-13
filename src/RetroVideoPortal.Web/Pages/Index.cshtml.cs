using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Identity;
using RetroVideoPortal.Infrastructure.Persistence;
using System.ComponentModel.DataAnnotations;

namespace RetroVideoPortal.Web.Pages;

[EnableRateLimiting("login")]
public class IndexModel(UserManager<PortalUser> users, SignInManager<PortalUser> signInManager) : PageModel
{
    [BindProperty] public LoginInput Input { get; set; } = new();
    public IList<string> Roles { get; private set; } = [];
    public string? LoginError { get; private set; }
    public string ReturnUrl { get; private set; } = "/";

    public async Task OnGetAsync(string? returnUrl = null)
    {
        ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl! : "/";
        var user = await users.GetUserAsync(User);
        if (user is not null) Roles = await users.GetRolesAsync(user);
    }

    public async Task<IActionResult> OnPostLoginAsync(string? returnUrl = null)
    {
        ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl! : "/";
        if (!ModelState.IsValid) return Page();
        var user = await users.FindByEmailAsync(Input.Email.Trim());
        if (user is null || user.IsDisabled)
        {
            LoginError = "Anmeldung nicht möglich. Bitte Zugangsdaten prüfen oder den Administrator kontaktieren.";
            return Page();
        }
        var result = await signInManager.PasswordSignInAsync(user, Input.Password, Input.RememberMe, lockoutOnFailure: true);
        if (result.Succeeded)
        {
            if (user.MustChangePassword) return RedirectToPage("/Account/ChangeTemporaryPassword", new { area = "Identity" });
            return LocalRedirect(ReturnUrl);
        }
        LoginError = result.IsLockedOut
            ? "Zu viele Fehlversuche. Bitte 15 Minuten warten."
            : "Anmeldung nicht möglich. Bitte Zugangsdaten prüfen oder den Administrator kontaktieren.";
        return Page();
    }

    public sealed class LoginInput
    {
        [Required, EmailAddress] public string Email { get; set; } = "";
        [Required, DataType(DataType.Password)] public string Password { get; set; } = "";
        public bool RememberMe { get; set; }
    }
}
