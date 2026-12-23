using Microsoft.AspNetCore.Mvc;
using PULibrary.Services;

namespace PULibrary.Controllers;

public class LocaleController : Controller
{
    // POST: /Locale/Set
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Set(string? culture, string? returnUrl)
    {
        string normalized = LocaleStore.NormalizeCulture(culture);

        Response.Cookies.Append(LocaleStore.CookieName, normalized, new CookieOptions
        {
            Expires = DateTimeOffset.UtcNow.AddYears(1),
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            HttpOnly = false,
            Path = "/"
        });

        if (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        return RedirectToAction("Index", "Catalog");
    }
}
