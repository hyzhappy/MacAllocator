using System.Security.Claims;
using MacAllocator.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MacAllocator.Pages.Admin;

public class LoginModel(IConfiguration configuration) : PageModel
{
    public IActionResult OnGet()
    {
        return User.Identity?.IsAuthenticated == true ? RedirectToPage("Index") : Page();
    }

    public async Task<IActionResult> OnPostAsync([FromForm] string? adminKey)
    {
        if (!AdminKeyAuthenticationHandler.Matches(configuration, adminKey))
        {
            ModelState.Clear();
            ModelState.AddModelError("", "管理员密钥无效，请检查后重试。");
            return Page();
        }

        var admin = AdminKeyAuthenticationHandler.Principal(AdminPages.Scheme);
        ((ClaimsIdentity)admin.Identity!).AddClaim(new Claim("version", AdminPages.KeyVersion(configuration)));
        await HttpContext.SignInAsync(AdminPages.Scheme, admin);
        return RedirectToPage("Index");
    }
}
