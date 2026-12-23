using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;
using PULibrary.Services;

namespace PULibrary.Controllers;

public partial class AccountController : Controller
{
    // GET: /Account/SignIn
    [HttpGet]
    public async Task<IActionResult> SignIn(string? returnUrl)
    {
        ViewBag.ReturnUrl = returnUrl;
        ViewBag.IsDevelopment = _env.IsDevelopment();

        if (_env.IsDevelopment())
        {
            ViewBag.QuickUsers = await _context.Users.Include(u => u.Role).ToListAsync();
        }
        else
        {
            ViewBag.QuickUsers = new List<User>();
        }

        return View();
    }

    // POST: /Account/SignIn
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SignIn(string? username, string? password, string? returnUrl)
    {
        ViewBag.ReturnUrl = returnUrl;
        ViewBag.IsDevelopment = _env.IsDevelopment();

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            ModelState.AddModelError("", "Please enter both username and password.");
            await PopulateQuickUsersIfDevelopment();
            return View();
        }

        var normalizedUsername = username.Trim().ToLower();
        var user = await _context.Users
            .Include(u => u.Role)
            .FirstOrDefaultAsync(u => u.Username.ToLower() == normalizedUsername);

        // Security check 1: Check account existence & Active status
        if (user == null || user.Status != "Active")
        {
            ModelState.AddModelError("", "We couldn't sign you in. Check your username and password, then try again.");
            await PopulateQuickUsersIfDevelopment();
            return View();
        }

        // Security check 2: Verify password using BCrypt (or legacy compatibility)
        if (!PasswordHelper.VerifyPassword(password, user.PasswordHash, out bool needsRehash))
        {
            ModelState.AddModelError("", "We couldn't sign you in. Check your username and password, then try again.");
            await PopulateQuickUsersIfDevelopment();
            return View();
        }

        // Seamless transparent migration: if legacy password was verified, upgrade to secure BCrypt hash
        if (needsRehash)
        {
            user.PasswordHash = PasswordHelper.HashPassword(password);
            var now = DateTime.Now;
            user.UpdatedAt = now > user.CreatedAt ? now : user.CreatedAt.AddSeconds(1);
            await _context.SaveChangesAsync();
        }

        // Establish secure session
        HttpContext.Session.SetInt32("UserId", user.UserId);
        HttpContext.Session.SetString("UserName", user.Name);
        HttpContext.Session.SetString("UserRole", user.Role?.RoleName ?? "Member");
        HttpContext.Session.SetInt32("RoleId", user.RoleId);

        if (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        if (user.RoleId >= 3) // Librarian or Admin
        {
            return RedirectToAction("Dashboard", "Admin");
        }

        return RedirectToAction("Index", "Catalog");
    }

}
