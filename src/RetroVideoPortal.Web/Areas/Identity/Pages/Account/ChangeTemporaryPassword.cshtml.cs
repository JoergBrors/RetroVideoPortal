using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using RetroVideoPortal.Infrastructure.Persistence;

namespace RetroVideoPortal.Web.Areas.Identity.Pages.Account;

public sealed class ChangeTemporaryPasswordModel(UserManager<PortalUser> users, SignInManager<PortalUser> signIn) : PageModel
{
    [BindProperty] public PasswordInput Input { get; set; } = new();
    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        if (Input.NewPassword != Input.ConfirmPassword) { ModelState.AddModelError(string.Empty, "Die Kennwörter stimmen nicht überein."); return Page(); }
        var result = await users.ChangePasswordAsync(user, Input.CurrentPassword, Input.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors) ModelState.AddModelError(string.Empty, error.Description);
            return Page();
        }
        user.MustChangePassword = false;
        await users.UpdateAsync(user);
        await users.UpdateSecurityStampAsync(user);
        await signIn.RefreshSignInAsync(user);
        return RedirectToPage("/Index");
    }

    public sealed class PasswordInput
    {
        [Required] public string CurrentPassword { get; set; } = "";
        [Required, MinLength(12)] public string NewPassword { get; set; } = "";
        [Required] public string ConfirmPassword { get; set; } = "";
    }
}
