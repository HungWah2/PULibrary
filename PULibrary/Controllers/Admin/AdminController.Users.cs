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
    public async Task<IActionResult> UpdateUser(int userId, string name, string email, string phone, string status, short roleId)
    {
        var user = await _context.Users.FindAsync(userId);
        if (user != null)
        {
            user.Name = name.Trim().Length > 30 ? name.Trim().Substring(0, 30) : name.Trim();
            user.Email = email.Trim().Length > 100 ? email.Trim().Substring(0, 100) : email.Trim();
            if (!string.IsNullOrWhiteSpace(phone))
            {
                var digits = new string(phone.Where(char.IsDigit).ToArray());
                if (digits.Length > 10) digits = digits.Substring(0, 10);
                user.Phone = digits.PadRight(10, '0');
            }
            // Database constraint status_enum allows only 'Active' or 'Suspend'
            user.Status = string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase) ? "Active" : "Suspend";
            user.RoleId = roleId;

            // Ensure updated_at > created_at for updated_after check constraint
            var now = DateTime.Now;
            user.UpdatedAt = now > user.CreatedAt ? now : user.CreatedAt.AddSeconds(1);

            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"User #{userId} ({user.Name}) account customized successfully!";
        }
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
    public async Task<IActionResult> UpdatePolicy(short policyId, short loanDays, short maxLoans, short maxRenewals)
    {
        var policy = await _context.Policies.FindAsync(policyId);
        if (policy != null)
        {
            policy.LoanDays = loanDays;
            policy.MaxLoans = maxLoans;
            policy.MaxRenewals = maxRenewals;
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = "Borrowing policy updated successfully!";
        }
        return RedirectToAction(nameof(Policies));
    }
}
