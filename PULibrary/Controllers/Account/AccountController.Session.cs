using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;
using PULibrary.Services;

namespace PULibrary.Controllers;

public partial class AccountController : Controller
{
    // Quick switch session for testing convenience - STRICTLY LIMITED TO DEVELOPMENT ENVIRONMENT
    [HttpGet]
    public async Task<IActionResult> QuickSwitch(int id, string? returnUrl)
    {
        // Block quick switch entirely in production / staging
        if (!_env.IsDevelopment())
        {
            return NotFound();
        }

        var user = await _context.Users.Include(u => u.Role).FirstOrDefaultAsync(u => u.UserId == id);
        if (user == null)
        {
            return NotFound();
        }

        if (user.Status != "Active")
        {
            TempData["ErrorMessage"] = "Cannot quick-switch to a suspended account.";
            return RedirectToAction(nameof(SignIn));
        }

        HttpContext.Session.SetInt32("UserId", user.UserId);
        HttpContext.Session.SetString("UserName", user.Name);
        HttpContext.Session.SetString("UserRole", user.Role?.RoleName ?? "Member");
        HttpContext.Session.SetInt32("RoleId", user.RoleId);

        if (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        if (user.RoleId >= 3)
        {
            return RedirectToAction("Dashboard", "Admin");
        }
        return RedirectToAction("Index", "Catalog");
    }

    // POST: /Account/SignOut (Secured with CSRF)
    [HttpPost]
    [ValidateAntiForgeryToken]
    public new IActionResult SignOut()
    {
        HttpContext.Session.Clear();
        return RedirectToAction(nameof(SignIn));
    }

    // GET: /Account/SignOut or /Account/Logout fallback
    [HttpGet]
    public IActionResult Logout()
    {
        HttpContext.Session.Clear();
        return RedirectToAction(nameof(SignIn));
    }

}
