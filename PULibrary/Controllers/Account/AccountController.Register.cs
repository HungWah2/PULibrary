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
            ModelState.AddModelError("name", "Full name is required.");
        }
        else if (name.Trim().Length > 30)
        {
            ModelState.AddModelError("name", "Full name cannot exceed 30 characters.");
        }

        // 2. Validate username
        string normalizedUsername = "";
        if (string.IsNullOrWhiteSpace(username))
        {
            ModelState.AddModelError("username", "Username is required.");
        }
        else
        {
            normalizedUsername = username.Trim().ToLower();
            if (normalizedUsername.Length < 3 || normalizedUsername.Length > 20)
            {
                ModelState.AddModelError("username", "Username must be between 3 and 20 characters.");
            }
            else if (!Regex.IsMatch(normalizedUsername, @"^[a-z0-9_.-]+$"))
            {
                ModelState.AddModelError("username", "Username can only contain letters, numbers, dots, hyphens, and underscores.");
            }
            else
            {
                var exists = await _context.Users.AnyAsync(u => u.Username.ToLower() == normalizedUsername);
                if (exists)
                {
                    ModelState.AddModelError("username", $"The username '{username.Trim()}' is already taken. Please choose another.");
                }
            }
        }

        // 3. Validate email
        var cleanEmail = (email ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanEmail))
        {
            ModelState.AddModelError("email", "Email address is required.");
        }
        else if (cleanEmail.Length > 100)
        {
            ModelState.AddModelError("email", "Email address cannot exceed 100 characters.");
        }
        else if (!new EmailAddressAttribute().IsValid(cleanEmail))
        {
            ModelState.AddModelError("email", "Please provide a valid email address (e.g. reader@example.com).");
        }
        else
        {
            var normalizedEmail = cleanEmail.ToLower();
            var emailExists = await _context.Users.AnyAsync(u => u.Email.ToLower() == normalizedEmail);
            if (emailExists)
            {
                ModelState.AddModelError("email", "An account with this email address already exists.");
            }
        }

        // 4. Validate phone number (must be exact 10 digits as required by database schema)
        var phoneDigits = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (string.IsNullOrWhiteSpace(phone) || phoneDigits.Length != 10)
        {
            ModelState.AddModelError("phone", "Phone number must be exactly 10 digits (e.g. 0912345678).");
        }

        // 5. Validate password
        if (string.IsNullOrWhiteSpace(password))
        {
            ModelState.AddModelError("password", "Password is required.");
        }
        else if (password.Trim().Length < 6)
        {
            ModelState.AddModelError("password", "Password must be at least 6 characters long.");
        }
        else if (Encoding.UTF8.GetByteCount(password.Trim()) > PasswordHelper.MaxPasswordBytes)
        {
            ModelState.AddModelError("password", "Password cannot exceed 72 bytes.");
        }
        else if (password != confirmPassword)
        {
            ModelState.AddModelError("confirmPassword", "Passwords do not match. Please verify and try again.");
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
            ModelState.AddModelError("", "Registration is temporarily unavailable because the default Member role is not configured.");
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

        TempData["WelcomeMessage"] = $"Welcome to JingYi Public Library, {newUser.Name}! Your reader card has been issued.";
        return RedirectToAction("Index", "Catalog");
    }

}
