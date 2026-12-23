using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;
using PULibrary.Services;

namespace PULibrary.Controllers;

public partial class AccountController : Controller
{
    // GET: /Account/Register
    [HttpGet]
    public IActionResult Register()
    {
        return View();
    }

    // POST: /Account/Register
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(string? name, string? username, string? email, string? phone, string? password, string? confirmPassword)
    {
        ViewBag.Name = name;
        ViewBag.Username = username;
        ViewBag.Email = email;
        ViewBag.Phone = phone;

        // 1. Validate required fields
        if (string.IsNullOrWhiteSpace(name))
        {
            ModelState.AddModelError("name", _locale["Msg.Reg.NameRequired"]);
        }
        else if (name.Trim().Length > 30)
        {
            ModelState.AddModelError("name", _locale["Msg.Reg.NameMax"]);
        }

        // 2. Validate username
        string normalizedUsername = "";
        if (string.IsNullOrWhiteSpace(username))
        {
            ModelState.AddModelError("username", _locale["Msg.Reg.UsernameRequired"]);
        }
        else
        {
            normalizedUsername = username.Trim().ToLower();
            if (normalizedUsername.Length < 3 || normalizedUsername.Length > 20)
            {
                ModelState.AddModelError("username", _locale["Msg.Reg.UsernameLength"]);
            }
            else if (!Regex.IsMatch(normalizedUsername, @"^[a-z0-9_.-]+$"))
            {
                ModelState.AddModelError("username", _locale["Msg.Reg.UsernameChars"]);
            }
            else
            {
                var exists = await _context.Users.AnyAsync(u => u.Username.ToLower() == normalizedUsername);
                if (exists)
                {
                    ModelState.AddModelError("username", _locale.Format("Msg.Reg.UsernameTaken", username.Trim()));
                }
            }
        }

        // 3. Validate email
        var cleanEmail = (email ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanEmail))
        {
            ModelState.AddModelError("email", _locale["Msg.Reg.EmailRequired"]);
        }
        else if (cleanEmail.Length > 100)
        {
            ModelState.AddModelError("email", _locale["Msg.Reg.EmailMax"]);
        }
        else if (!new EmailAddressAttribute().IsValid(cleanEmail))
        {
            ModelState.AddModelError("email", _locale["Msg.Reg.EmailInvalid"]);
        }
        else
        {
            var normalizedEmail = cleanEmail.ToLower();
            var emailExists = await _context.Users.AnyAsync(u => u.Email.ToLower() == normalizedEmail);
            if (emailExists)
            {
                ModelState.AddModelError("email", _locale["Msg.Reg.EmailExists"]);
            }
        }

        // 4. Validate phone number (must be exact 10 digits as required by database schema)
        var phoneDigits = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (string.IsNullOrWhiteSpace(phone) || phoneDigits.Length != 10)
        {
            ModelState.AddModelError("phone", _locale["Msg.Reg.PhoneInvalid"]);
        }

        // 5. Validate password
        if (string.IsNullOrWhiteSpace(password))
        {
            ModelState.AddModelError("password", _locale["Msg.Reg.PasswordRequired"]);
        }
        else if (password.Trim().Length < 6)
        {
            ModelState.AddModelError("password", _locale["Msg.Reg.PasswordMin"]);
        }
        else if (Encoding.UTF8.GetByteCount(password.Trim()) > PasswordHelper.MaxPasswordBytes)
        {
            ModelState.AddModelError("password", _locale["Msg.Reg.PasswordMax"]);
        }
        else if (password != confirmPassword)
        {
            ModelState.AddModelError("confirmPassword", _locale["Msg.Reg.PasswordMismatch"]);
        }

        if (!ModelState.IsValid)
        {
            return View();
        }

        // Security check: newly registered users are ALWAYS assigned RoleId = 1 (Member / Reader).
        // Higher privileges (Researcher, Librarian, Admin) must be granted by administrators in the portal.
        const short standardMemberRoleId = 1;
        var memberRole = await _context.Roles.FindAsync(standardMemberRoleId);
        if (memberRole == null)
        {
            ModelState.AddModelError("", _locale["Msg.Reg.RoleMissing"]);
            return View();
        }

        var newUser = new User
        {
            Username = normalizedUsername,
            PasswordHash = PasswordHelper.HashPassword(password!),
            Name = name!.Trim(),
            Phone = phoneDigits,
            Email = cleanEmail,
            Status = "Active",
            RoleId = standardMemberRoleId,
            CreatedAt = DateTime.Now
        };

        _context.Users.Add(newUser);
        await _context.SaveChangesAsync();

        // Load role navigation property
        await _context.Entry(newUser).Reference(u => u.Role).LoadAsync();

        // Auto sign in new reader
        HttpContext.Session.SetInt32("UserId", newUser.UserId);
        HttpContext.Session.SetString("UserName", newUser.Name);
        HttpContext.Session.SetString("UserRole", newUser.Role?.RoleName ?? "Member");
        HttpContext.Session.SetInt32("RoleId", newUser.RoleId);

        TempData["WelcomeMessage"] = _locale.Format("Msg.Reg.Welcome", newUser.Name);
        return RedirectToAction("Index", "Catalog");
    }

}
