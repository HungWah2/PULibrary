using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;

namespace PULibrary.Controllers;

public partial class AdminController : Controller
{
    // GET: /Admin/Users
    public async Task<IActionResult> Users()
    {
        ViewBag.Roles = await _context.Roles.ToListAsync();
        var users = await _context.Users
            .Include(u => u.Role).ThenInclude(r => r!.Policy)
            .Include(u => u.Loans)
            .ToListAsync();
        return View(users);
    }

    // POST: /Admin/UpdateUser
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateUser(int userId, string? name, string? email, string? phone, string? status, short roleId)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user == null)
        {
            TempData["ErrorMessage"] = $"User #{userId} not found.";
            return RedirectToAction(nameof(Users));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            TempData["ErrorMessage"] = "Full name is required.";
            return RedirectToAction(nameof(Users));
        }

        string cleanName = name.Trim();
        if (cleanName.Length > 30)
        {
            TempData["ErrorMessage"] = "Full name cannot exceed 30 characters.";
            return RedirectToAction(nameof(Users));
        }

        string cleanEmail = (email ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanEmail))
        {
            TempData["ErrorMessage"] = "Email address is required.";
            return RedirectToAction(nameof(Users));
        }

        if (cleanEmail.Length > 100)
        {
            TempData["ErrorMessage"] = "Email address cannot exceed 100 characters.";
            return RedirectToAction(nameof(Users));
        }

        if (!new EmailAddressAttribute().IsValid(cleanEmail))
        {
            TempData["ErrorMessage"] = "Please provide a valid email address.";
            return RedirectToAction(nameof(Users));
        }

        string normalizedEmail = cleanEmail.ToLower();
        bool emailExists = await _context.Users.AnyAsync(u => u.UserId != userId && u.Email.ToLower() == normalizedEmail);
        if (emailExists)
        {
            TempData["ErrorMessage"] = "This email address is already associated with another account.";
            return RedirectToAction(nameof(Users));
        }

        string? newPhone = null;
        if (!string.IsNullOrWhiteSpace(phone))
        {
            var digits = new string(phone.Where(char.IsDigit).ToArray());
            if (digits.Length != 10)
            {
                TempData["ErrorMessage"] = "Phone number must be exactly 10 digits (e.g. 0912345678).";
                return RedirectToAction(nameof(Users));
            }
            newPhone = digits;
        }

        string normalizedStatus;
        if (string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase))
        {
            normalizedStatus = "Active";
        }
        else if (string.Equals(status, "Suspend", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(status, "Suspended", StringComparison.OrdinalIgnoreCase))
        {
            normalizedStatus = "Suspend";
        }
        else
        {
            TempData["ErrorMessage"] = "Invalid account status.";
            return RedirectToAction(nameof(Users));
        }

        var role = await _context.Roles.FindAsync(roleId);
        if (role == null)
        {
            TempData["ErrorMessage"] = "Selected role does not exist.";
            return RedirectToAction(nameof(Users));
        }

        int? sessionUserId = HttpContext.Session.GetInt32("UserId");
        if (sessionUserId == userId && (normalizedStatus != "Active" || roleId < 3))
        {
            TempData["ErrorMessage"] = "You cannot suspend your own account or remove your own staff privileges.";
            return RedirectToAction(nameof(Users));
        }

        if (user.RoleId == 4 && user.Status == "Active" && (roleId != 4 || normalizedStatus != "Active"))
        {
            bool otherActiveAdminExists = await _context.Users.AnyAsync(u => u.UserId != userId && u.RoleId == 4 && u.Status == "Active");
            if (!otherActiveAdminExists)
            {
                TempData["ErrorMessage"] = "Cannot demote or suspend the last active Admin account.";
                return RedirectToAction(nameof(Users));
            }
        }

        user.Name = cleanName;
        user.Email = cleanEmail;
        if (newPhone != null)
        {
            user.Phone = newPhone;
        }
        user.Status = normalizedStatus;
        user.RoleId = roleId;

        // Ensure updated_at > created_at for updated_after check constraint
        var now = DateTime.Now;
        user.UpdatedAt = now > user.CreatedAt ? now : user.CreatedAt.AddSeconds(1);

        await _context.SaveChangesAsync();

        if (sessionUserId == user.UserId)
        {
            HttpContext.Session.SetString("UserName", user.Name);
            HttpContext.Session.SetString("UserRole", role.RoleName);
            HttpContext.Session.SetInt32("RoleId", user.RoleId);
        }

        TempData["SuccessMessage"] = $"User #{userId} ({user.Name}) account customized successfully!";
        return RedirectToAction(nameof(Users));
    }

    // GET: /Admin/Policies
    public async Task<IActionResult> Policies()
    {
        var roles = await _context.Roles
            .Include(r => r.Policy)
            .Include(r => r.Users)
            .ToListAsync();
        return View(roles);
    }

    // POST: /Admin/UpdatePolicy
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePolicy(short policyId, short loanDays, short maxLoans, short maxRenewals)
    {
        var policy = await _context.Policies.FindAsync(policyId);
        if (policy == null)
        {
            TempData["ErrorMessage"] = "Borrowing policy not found.";
            return RedirectToAction(nameof(Policies));
        }

        if (loanDays < 1 || loanDays > 365)
        {
            TempData["ErrorMessage"] = "Loan days must be between 1 and 365.";
            return RedirectToAction(nameof(Policies));
        }

        if (maxLoans < 1 || maxLoans > 100)
        {
            TempData["ErrorMessage"] = "Max loans must be between 1 and 100.";
            return RedirectToAction(nameof(Policies));
        }

        if (maxRenewals < 0 || maxRenewals > 50)
        {
            TempData["ErrorMessage"] = "Max renewals must be between 0 and 50.";
            return RedirectToAction(nameof(Policies));
        }

        policy.LoanDays = loanDays;
        policy.MaxLoans = maxLoans;
        policy.MaxRenewals = maxRenewals;
        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = "Borrowing policy updated successfully!";
        return RedirectToAction(nameof(Policies));
    }
}
