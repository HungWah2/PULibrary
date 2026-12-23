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
    private readonly ILocaleService _locale;

    public UserController(LibraryDbContext context, ILocaleService? locale = null)
    {
        _context = context;
        _locale = locale ?? LocaleService.DefaultEnglish;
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
            TempData["ErrorMessage"] = _locale["Msg.User.SignInToViewProfile"];
            return RedirectToAction("SignIn", "Account");
        }

        if (id.HasValue && id.Value != sessionUserId.Value && sessionRoleId < 3)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.ProfileAccessRestricted"];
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
            TempData["ErrorMessage"] = _locale["Msg.User.SignInToRenew"];
            return RedirectToAction("SignIn", "Account");
        }

        var loan = await _context.Loans
            .Include(l => l.User).ThenInclude(u => u!.Role).ThenInclude(r => r!.Policy)
            .FirstOrDefaultAsync(l => l.LoanId == loanId);

        if (loan == null)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.LoanNotFound"];
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (loan.UserId != sessionUserId.Value && sessionRoleId < 3)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.RenewAccessRestricted"];
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (loan.ReturnedAt != null)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.RenewAlreadyReturned"];
            return RedirectToAction(nameof(Profile), new { id = loan.UserId });
        }

        if (loan.User == null || loan.User.Status != "Active")
        {
            TempData["ErrorMessage"] = _locale["Msg.User.AccountSuspendedNoRenew"];
            return RedirectToAction(nameof(Profile), new { id = loan.UserId });
        }

        var policy = loan.User.Role?.Policy;
        var maxRenewals = policy?.MaxRenewals ?? 1;
        if (loan.RenewalCount >= maxRenewals)
        {
            TempData["ErrorMessage"] = _locale.Format("Msg.User.RenewalLimit", maxRenewals);
            return RedirectToAction(nameof(Profile), new { id = loan.UserId });
        }

        int extensionDays = (policy != null && policy.LoanDays > 0) ? policy.LoanDays : 14;
        loan.RenewalCount++;
        loan.DueAt = loan.DueAt.AddDays(extensionDays);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = _locale.Format("Msg.User.RenewSuccess", extensionDays, loan.DueAt.ToString("dd MMM yyyy"));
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
            TempData["ErrorMessage"] = _locale["Msg.User.SignInToCancel"];
            return RedirectToAction("SignIn", "Account");
        }

        var res = await _context.Reservations
            .Include(r => r.FulfilledCopy)
            .FirstOrDefaultAsync(r => r.ReservationId == reservationId);

        if (res == null)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.ReservationNotFound"];
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (res.UserId != sessionUserId.Value && sessionRoleId < 3)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.CancelAccessRestricted"];
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (res.Status != "PENDING" && res.Status != "READY")
        {
            TempData["ErrorMessage"] = _locale["Msg.User.CancelInvalidState"];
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
        TempData["SuccessMessage"] = _locale.Format("Msg.User.CancelSuccess", reservationId);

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
            TempData["ErrorMessage"] = _locale["Msg.User.SignInToUpdateProfile"];
            return RedirectToAction("SignIn", "Account");
        }

        int targetUserId = userId ?? sessionUserId.Value;
        if (targetUserId != sessionUserId.Value && sessionRoleId < 3)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.UpdateAccessRestricted"];
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        var user = await _context.Users.Include(u => u.Role).FirstOrDefaultAsync(u => u.UserId == targetUserId);
        if (user == null)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.AccountNotFound"];
            return RedirectToAction(nameof(Profile), new { id = sessionUserId.Value });
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            TempData["ErrorMessage"] = _locale["Msg.Reg.NameRequired"];
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        var cleanName = name.Trim();
        if (cleanName.Length > 30)
        {
            TempData["ErrorMessage"] = _locale["Msg.Reg.NameMax"];
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        var cleanEmail = (email ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanEmail))
        {
            TempData["ErrorMessage"] = _locale["Msg.Reg.EmailRequired"];
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        if (cleanEmail.Length > 100)
        {
            TempData["ErrorMessage"] = _locale["Msg.Reg.EmailMax"];
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        if (!new EmailAddressAttribute().IsValid(cleanEmail))
        {
            TempData["ErrorMessage"] = _locale["Msg.User.EmailInvalid"];
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        var normalizedEmail = cleanEmail.ToLower();
        var emailTaken = await _context.Users.AnyAsync(u => u.UserId != targetUserId && u.Email.ToLower() == normalizedEmail);
        if (emailTaken)
        {
            TempData["ErrorMessage"] = _locale["Msg.User.EmailInUse"];
            return RedirectToAction(nameof(Profile), new { id = targetUserId });
        }

        // Validate phone when provided (must be exactly 10 digits)
        string? newPhone = null;
        if (!string.IsNullOrWhiteSpace(phone))
        {
            var digits = new string(phone.Where(char.IsDigit).ToArray());
            if (digits.Length != 10)
            {
                TempData["ErrorMessage"] = _locale["Msg.Reg.PhoneInvalid"];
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
                TempData["ErrorMessage"] = _locale["Msg.Reg.UsernameLength"];
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }

            if (isChangingUsername && !Regex.IsMatch(cleanUsername, @"^[a-z0-9_.-]+$"))
            {
                TempData["ErrorMessage"] = _locale["Msg.Reg.UsernameChars"];
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }

            var isTaken = await _context.Users.AnyAsync(u => u.UserId != targetUserId && u.Username.ToLower() == cleanUsername);
            if (isTaken)
            {
                TempData["ErrorMessage"] = _locale.Format("Msg.User.UsernameTakenOther", cleanUsername);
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
                TempData["ErrorMessage"] = _locale["Msg.User.NewPasswordMin"];
                return RedirectToAction(nameof(Profile), new { id = targetUserId });
            }
            if (Encoding.UTF8.GetByteCount(cleanPassword) > PasswordHelper.MaxPasswordBytes)
            {
                TempData["ErrorMessage"] = _locale["Msg.User.NewPasswordMax"];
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

        TempData["SuccessMessage"] = _locale["Msg.User.ProfileUpdated"];
        return RedirectToAction(nameof(Profile), new { id = user.UserId });
    }
}
