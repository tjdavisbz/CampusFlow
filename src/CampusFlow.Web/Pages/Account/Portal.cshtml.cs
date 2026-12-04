using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CampusFlow.Web.Pages.Account;

[AllowAnonymous]
[RequireHttps]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PortalModel : PageModel
{
    public string SignInUrl { get; private set; } = "/Account/MicrosoftLogin";

    public IActionResult OnGet(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true) return LocalRedirect("/");
        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            SignInUrl += Microsoft.AspNetCore.Http.QueryString.Create("returnUrl", returnUrl);
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return Page();
    }
}
