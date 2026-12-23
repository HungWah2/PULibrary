using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Services;

namespace PULibrary.Controllers;

public class UserController : Controller
{
    private readonly LibraryDbContext _context;

    public UserController(LibraryDbContext context)
    {
        _context = context;
    }

    // GET: /User
    public async Task<IActionResult> Index()
    {
        return await Profile(null);
    }

    // GET: /User/Profile or /User/Profile/1001
    public async Task<IActionResult> Profile(int? id)
    {
        int? sessionUserId = HttpContext.Session.GetInt32("UserId");
        int sessionRoleId = HttpContext.Session.GetInt32("RoleId") ?? 0;
        if (!sessionUserId.HasValue)
        {
            TempData["ErrorMessage"] = "Please sign in to view your profile.";
            return RedirectToAction("SignIn", "Account");
        }

        if (id.HasValue && id.Value != sessionUserId.Value && sessionRoleId < 3)
        {
            TempData["ErrorMessage"] = "Access restricted: You can only view your own profile.";
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        int targetUserId = id ?? sessionUserId.Value;

        var user = await _context.Users
            .Include(u => u.Role).ThenInclude(r => r!.Policy)
            .Include(u => u.Loans).ThenInclude(l => l.Copy).ThenInclude(c => c!.Book)
            .Include(u => u.Reservations).ThenInclude(r => r.Book)
            .Include(u => u.Reservations).ThenInclude(r => r.FulfilledCopy)
            .FirstOrDefaultAsync(u => u.UserId == targetUserId);

        if (user == null)
        {
            return NotFound();
        }

        ViewBag.ActiveLoans = user.Loans.Where(l => l.ReturnedAt == null).OrderBy(l => l.DueAt).ToList();
        ViewBag.ReturnedLoans = user.Loans.Where(l => l.ReturnedAt != null).OrderByDescending(l => l.ReturnedAt).ToList();
        ViewBag.Reservations = user.Reservations.OrderByDescending(r => r.ReservedAt).ToList();

        return View("Profile", user);
    }

    // POST: /User/Renew
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Renew(int loanId)
    {
        int? sessionUserId = HttpContext.Session.GetInt32("UserId");
        int sessionRoleId = HttpContext.Session.GetInt32("RoleId") ?? 0;
        if (!sessionUserId.HasValue)
        {
            TempData["ErrorMessage"] = "Please sign in to renew a loan.";
            return RedirectToAction("SignIn", "Account");
        }

        var loan = await _context.Loans
            .Include(l => l.User).ThenInclude(u => u!.Role).ThenInclude(r => r!.Policy)
            .FirstOrDefaultAsync(l => l.LoanId == loanId);

        if (loan == null)
        {
            TempData["ErrorMessage"] = "Loan not found.";
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (loan.UserId != sessionUserId.Value && sessionRoleId < 3)
        {
            TempData["ErrorMessage"] = "Access restricted: You can only renew your own loans.";
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (loan.ReturnedAt != null)
        {
            TempData["ErrorMessage"] = "Cannot renew a loan that has already been returned.";
            return RedirectToAction(nameof(Profile), new { id = loan.UserId });
        }

        if (loan.User == null || loan.User.Status != "Active")
        {
            TempData["ErrorMessage"] = "Account is suspended and cannot renew loans.";
            return RedirectToAction(nameof(Profile), new { id = loan.UserId });
        }

        var policy = loan.User.Role?.Policy;
        var maxRenewals = policy?.MaxRenewals ?? 1;
        if (loan.RenewalCount >= maxRenewals)
        {
            TempData["ErrorMessage"] = $"Renewal limit of {maxRenewals} reached for your reader role.";
            return RedirectToAction(nameof(Profile), new { id = loan.UserId });
        }

        int extensionDays = (policy != null && policy.LoanDays > 0) ? policy.LoanDays : 14;
        loan.RenewalCount++;
        loan.DueAt = loan.DueAt.AddDays(extensionDays);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Loan extended by {extensionDays} days! New due date is {loan.DueAt:dd MMM yyyy}.";
        return RedirectToAction(nameof(Profile), new { id = loan.UserId });
    }

    // POST: /User/CancelReservation
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelReservation(int reservationId)
    {
        int? sessionUserId = HttpContext.Session.GetInt32("UserId");
        int sessionRoleId = HttpContext.Session.GetInt32("RoleId") ?? 0;
        if (!sessionUserId.HasValue)
        {
            TempData["ErrorMessage"] = "Please sign in to cancel a reservation.";
            return RedirectToAction("SignIn", "Account");
        }

        var res = await _context.Reservations
            .Include(r => r.FulfilledCopy)
            .FirstOrDefaultAsync(r => r.ReservationId == reservationId);

        if (res == null)
        {
            TempData["ErrorMessage"] = "Reservation not found.";
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (res.UserId != sessionUserId.Value && sessionRoleId < 3)
        {
            TempData["ErrorMessage"] = "Access restricted: You can only cancel your own reservations.";
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (res.Status != "PENDING" && res.Status != "READY")
        {
            TempData["ErrorMessage"] = "Only pending or ready-for-pickup reservations can be cancelled.";
            return RedirectToAction(nameof(Profile), new { id = res.UserId });
        }

        if (res.Status == "READY")
        {
            if (res.FulfilledCopy != null && res.FulfilledCopy.Status == "Reserved")
            {
                res.FulfilledCopy.Status = "Available";
            }
            res.FulfilledCopyId = null;
        }

        res.Status = "CANCELLED";
        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Reservation #{reservationId} has been cancelled.";

        return RedirectToAction(nameof(Profile), new { id = res.UserId });
    }

    // POST: /User/UpdateProfile
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateProfile(int? userId, string? name, string? username, string? email, string? phone, string? newPassword)
    {
        int? sessionUserId = HttpContext.Session.GetInt32("UserId");
        int sessionRoleId = HttpContext.Session.GetInt32("RoleId") ?? 0;
        if (!sessionUserId.HasValue)
        {
            TempData["ErrorMessage"] = "Please sign in to update your profile.";
            return RedirectToAction("SignIn", "Account");
        }

        int targetUserId = userId ?? sessionUserId.Value;
        if (targetUserId != sessionUserId.Value && sessionRoleId < 3)
        {
            TempData["ErrorMessage"] = "Access restricted: You can only update your own profile.";
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        var user = await _context.Users.Include(u => u.Role).FirstOrDefaultAsync(u => u.UserId == targetUserId);
        if (user == null)
        {
            TempData["ErrorMessage"] = "User account not found.";
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            TempData["ErrorMessage"] = "Full name is required.";
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        var cleanName = name.Trim();
        if (cleanName.Length > 30)
        {
            TempData["ErrorMessage"] = "Full name cannot exceed 30 characters.";
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        var cleanEmail = (email ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanEmail))
        {
            TempData["ErrorMessage"] = "Email address is required.";
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        if (cleanEmail.Length > 100)
        {
            TempData["ErrorMessage"] = "Email address cannot exceed 100 characters.";
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        if (!new EmailAddressAttribute().IsValid(cleanEmail))
        {
            TempData["ErrorMessage"] = "Please provide a valid email address.";
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        var normalizedEmail = cleanEmail.ToLower();
        var emailTaken = await _context.Users.AnyAsync(u => u.UserId != targetUserId && u.Email.ToLower() == normalizedEmail);
        if (emailTaken)
        {
            TempData["ErrorMessage"] = "This email address is already associated with another account.";
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        // Validate phone when provided (must be exactly 10 digits)
        string? newPhone = null;
        if (!string.IsNullOrWhiteSpace(phone))
        {
            var digits = new string(phone.Where(char.IsDigit).ToArray());
            if (digits.Length != 10)
            {
                TempData["ErrorMessage"] = "Phone number must be exactly 10 digits (e.g. 0912345678).";
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }
            newPhone = digits;
        }

        // Validate and update username if provided
        string? newUsername = null;
        if (!string.IsNullOrWhiteSpace(username))
        {
            var cleanUsername = username.Trim().ToLower();
            bool isChangingUsername = !string.Equals(cleanUsername, user.Username, StringComparison.OrdinalIgnoreCase);

            if (cleanUsername.Length < 3 || cleanUsername.Length > 20)
            {
                TempData["ErrorMessage"] = "Username must be between 3 and 20 characters.";
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }

            if (isChangingUsername && !Regex.IsMatch(cleanUsername, @"^[a-z0-9_.-]+$"))
            {
                TempData["ErrorMessage"] = "Username can only contain letters, numbers, dots, hyphens, and underscores.";
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }

            var isTaken = await _context.Users.AnyAsync(u => u.UserId != targetUserId && u.Username.ToLower() == cleanUsername);
            if (isTaken)
            {
                TempData["ErrorMessage"] = $"The username '{cleanUsername}' is already taken by another account. Please choose a different username.";
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }

            newUsername = isChangingUsername ? cleanUsername : user.Username;
        }

        // Validate optional password change (do not silently ignore invalid passwords)
        string? newPasswordHash = null;
        if (!string.IsNullOrEmpty(newPassword))
        {
            var cleanPassword = newPassword.Trim();
            if (cleanPassword.Length < 6)
            {
                TempData["ErrorMessage"] = "New password must be at least 6 characters long.";
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }
            if (Encoding.UTF8.GetByteCount(cleanPassword) > PasswordHelper.MaxPasswordBytes)
            {
                TempData["ErrorMessage"] = "New password cannot exceed 72 bytes.";
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }
            newPasswordHash = PasswordHelper.HashPassword(cleanPassword);
        }

        user.Name = cleanName;
        user.Email = cleanEmail;
        if (newPhone != null)
        {
            user.Phone = newPhone;
        }
        if (newUsername != null)
        {
            user.Username = newUsername;
        }
        if (newPasswordHash != null)
        {
            user.PasswordHash = newPasswordHash;
        }

        // Ensure updated_at > created_at for updated_after check constraint
        var now = DateTime.Now;
        user.UpdatedAt = now > user.CreatedAt ? now : user.CreatedAt.AddSeconds(1);
        await _context.SaveChangesAsync();

        // Update session identity only when the signed-in user updated their own account
        if (sessionUserId.Value == user.UserId)
        {
            HttpContext.Session.SetInt32("UserId", user.UserId);
            HttpContext.Session.SetString("UserName", user.Name);
            HttpContext.Session.SetString("UserRole", user.Role?.RoleName ?? "Member");
            HttpContext.Session.SetInt32("RoleId", user.RoleId);
        }

        TempData["SuccessMessage"] = "Your account profile and login username have been customized successfully!";
        return RedirectToAction(nameof(Profile), new { id = user.UserId });
    }
}
