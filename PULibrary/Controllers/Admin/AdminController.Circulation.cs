using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;

namespace PULibrary.Controllers;

public partial class AdminController : Controller
{
    // GET: /Admin/Loans
    public async Task<IActionResult> Loans(string? filter, int page = 1, int pageSize = 8)
    {
        pageSize = NormalizePageSize(pageSize);

        var query = _context.Loans
            .Include(l => l.User)
            .Include(l => l.Copy).ThenInclude(c => c!.Book)
            .Include(l => l.ProcessedByUser)
            .AsQueryable();

        var now = DateTime.Now;
        if (filter == "overdue")
        {
            query = query.Where(l => l.ReturnedAt == null && l.DueAt < now);
        }
        else if (filter == "active")
        {
            query = query.Where(l => l.ReturnedAt == null);
        }
        else if (filter == "returned")
        {
            query = query.Where(l => l.ReturnedAt != null);
        }

        query = query.OrderByDescending(l => l.BorrowedAt);

        int totalCount = await query.CountAsync();
        int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        page = Math.Max(1, Math.Min(page, totalPages));

        var loans = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        ViewBag.CurrentFilter = filter ?? "all";
        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalCount = totalCount;
        ViewBag.AllLoansCount = await _context.Loans.CountAsync();
        ViewBag.PageSize = pageSize;

        return View(loans);
    }

    // GET: /Admin/Circulation
    public async Task<IActionResult> Circulation()
    {
        var users = await _context.Users
            .Include(u => u.Role).ThenInclude(r => r!.Policy)
            .Where(u => u.Status == "Active")
            .OrderBy(u => u.Name)
            .ToListAsync();

        var availableCopies = await _context.BookCopies
            .Include(c => c.Book)
            .Where(c => c.Status == "Available" && c.CopyCondition != "Damaged")
            .OrderBy(c => c.Book!.Title)
            .ToListAsync();

        var activeLoans = await _context.Loans
            .Include(l => l.User)
            .Include(l => l.Copy).ThenInclude(c => c!.Book)
            .Where(l => l.ReturnedAt == null)
            .OrderBy(l => l.DueAt)
            .ToListAsync();

        var fulfilledReservations = await _context.Reservations
            .Include(r => r.User)
            .Include(r => r.Book)
            .Include(r => r.FulfilledCopy)
            .Where(r => r.FulfilledCopy != null && r.FulfilledCopy.Status == "Reserved"
                        && (r.Status == "READY" || r.Status == "FULFILLED"))
            .OrderBy(r => r.ReservedAt)
            .ToListAsync();

        var vm = new CirculationDeskViewModel
        {
            ActiveUsers = users,
            AvailableCopies = availableCopies,
            ActiveLoans = activeLoans,
            FulfilledReservations = fulfilledReservations
        };

        return View(vm);
    }

    // POST: /Admin/CheckOutReservation
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckOutReservation(int reservationId)
    {
        var res = await _context.Reservations
            .Include(r => r.User).ThenInclude(u => u!.Role).ThenInclude(ro => ro!.Policy)
            .Include(r => r.User).ThenInclude(u => u!.Loans)
            .Include(r => r.FulfilledCopy)
            .FirstOrDefaultAsync(r => r.ReservationId == reservationId);

        if (res == null || res.FulfilledCopy == null || res.User == null
            || res.FulfilledCopy.Status != "Reserved"
            || (res.Status != "READY" && res.Status != "FULFILLED"))
        {
            TempData["ErrorMessage"] = "Held reservation not found or already checked out.";
            return RedirectToAction(nameof(Circulation));
        }

        if (res.User.Status != "Active")
        {
            TempData["ErrorMessage"] = "Cannot check out hold because the reader account is suspended.";
            return RedirectToAction(nameof(Circulation));
        }

        if (res.FulfilledCopy.CopyCondition == "Damaged")
        {
            TempData["ErrorMessage"] = "Cannot check out a damaged copy while it is in repair.";
            return RedirectToAction(nameof(Circulation));
        }

        var policy = res.User.Role?.Policy;
        var activeLoansCount = res.User.Loans.Count(l => l.ReturnedAt == null);
        if (policy != null && activeLoansCount >= policy.MaxLoans)
        {
            TempData["ErrorMessage"] = $"Reader has reached their maximum borrowing limit of {policy.MaxLoans} books.";
            return RedirectToAction(nameof(Circulation));
        }

        bool copyHasActiveLoan = await _context.Loans.AnyAsync(l => l.CopyId == res.FulfilledCopy.CopyId && l.ReturnedAt == null);
        if (copyHasActiveLoan)
        {
            TempData["ErrorMessage"] = "This copy already has an active loan record.";
            return RedirectToAction(nameof(Circulation));
        }

        int loanDays = (policy != null && policy.LoanDays > 0) ? policy.LoanDays : 14;
        var now = DateTime.Now;

        var loan = new Loan
        {
            UserId = res.UserId,
            CopyId = res.FulfilledCopyId!.Value,
            BorrowedAt = now,
            DueAt = now.AddDays(loanDays),
            RenewalCount = 0,
            ProcessedBy = await ResolveSessionStaffUserIdAsync()
        };

        // res_status_enum allows: PENDING, READY, FULFILLED, CANCELLED, REJECTED
        res.FulfilledCopy.Status = "Borrowed";
        res.Status = "FULFILLED";

        _context.Loans.Add(loan);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Reserved copy #{loan.CopyId} checked out to {res.User.Name}! Due date: {loan.DueAt:dd MMM yyyy}.";
        return RedirectToAction(nameof(Circulation));
    }

    // POST: /Admin/IssueBook
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> IssueBook(int userId, int copyId)
    {
        var user = await _context.Users
            .Include(u => u.Role).ThenInclude(r => r!.Policy)
            .Include(u => u.Loans)
            .FirstOrDefaultAsync(u => u.UserId == userId);

        if (user == null || user.Status != "Active")
        {
            TempData["ErrorMessage"] = "Reader not found or account is suspended.";
            return RedirectToAction(nameof(Circulation));
        }

        var policy = user.Role?.Policy;
        var activeLoansCount = user.Loans.Count(l => l.ReturnedAt == null);
        if (policy != null && activeLoansCount >= policy.MaxLoans)
        {
            TempData["ErrorMessage"] = $"Reader has reached their maximum borrowing limit of {policy.MaxLoans} books.";
            return RedirectToAction(nameof(Circulation));
        }

        var copy = await _context.BookCopies.FindAsync(copyId);
        if (copy == null || copy.Status != "Available")
        {
            TempData["ErrorMessage"] = "Selected copy is not available for loan.";
            return RedirectToAction(nameof(Circulation));
        }

        if (copy.CopyCondition == "Damaged")
        {
            TempData["ErrorMessage"] = "Cannot issue a damaged copy while it is in repair.";
            return RedirectToAction(nameof(Circulation));
        }

        bool copyHasActiveLoan = await _context.Loans.AnyAsync(l => l.CopyId == copyId && l.ReturnedAt == null);
        if (copyHasActiveLoan)
        {
            TempData["ErrorMessage"] = "Selected copy already has an active loan record.";
            return RedirectToAction(nameof(Circulation));
        }

        int loanDays = (policy != null && policy.LoanDays > 0) ? policy.LoanDays : 14;
        var now = DateTime.Now;
        var loan = new Loan
        {
            UserId = userId,
            CopyId = copyId,
            RenewalCount = 0,
            BorrowedAt = now,
            DueAt = now.AddDays(loanDays),
            ProcessedBy = await ResolveSessionStaffUserIdAsync()
        };

        copy.Status = "Borrowed";
        _context.Loans.Add(loan);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Loan {loan.LoanId} successfully created for {user.Name}! Due date: {loan.DueAt:dd MMM yyyy}.";
        return RedirectToAction(nameof(Circulation));
    }

    // POST: /Admin/ReturnLoan
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReturnLoan(int loanId, string? returnUrl)
    {
        var loan = await _context.Loans
            .Include(l => l.Copy)
            .FirstOrDefaultAsync(l => l.LoanId == loanId);

        if (loan == null)
        {
            TempData["ErrorMessage"] = "Loan not found.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        if (loan.ReturnedAt != null)
        {
            TempData["ErrorMessage"] = $"Loan #{loanId} has already been returned.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        var now = DateTime.Now;
        loan.ReturnedAt = now >= loan.BorrowedAt ? now : loan.BorrowedAt.AddSeconds(1);
        if (loan.Copy != null)
        {
            loan.Copy.Status = "Available";
        }

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Loan {loanId} successfully marked as returned!";

        return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
    }

    // POST: /Admin/RenewLoan
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RenewLoan(int loanId, string? returnUrl)
    {
        var loan = await _context.Loans
            .Include(l => l.User).ThenInclude(u => u!.Role).ThenInclude(r => r!.Policy)
            .FirstOrDefaultAsync(l => l.LoanId == loanId);

        if (loan == null)
        {
            TempData["ErrorMessage"] = "Loan not found.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
        }

        if (loan.ReturnedAt != null)
        {
            TempData["ErrorMessage"] = $"Cannot renew loan #{loanId} because it has already been returned.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
        }

        if (loan.User == null || loan.User.Status != "Active")
        {
            TempData["ErrorMessage"] = "Cannot renew loan because the reader account is suspended or missing.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
        }

        var policy = loan.User.Role?.Policy;
        var maxRenewals = policy?.MaxRenewals ?? 1;
        if (loan.RenewalCount >= maxRenewals)
        {
            TempData["ErrorMessage"] = $"Cannot renew: Maximum renewals ({maxRenewals}) reached for this reader's role.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
        }

        int extensionDays = (policy != null && policy.LoanDays > 0) ? policy.LoanDays : 14;
        loan.RenewalCount++;
        loan.DueAt = loan.DueAt.AddDays(extensionDays);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Loan {loanId} renewed! New due date: {loan.DueAt:dd MMM yyyy}. Renewal count: {loan.RenewalCount}/{maxRenewals}.";
        return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
    }

    // GET: /Admin/Reservations
    public async Task<IActionResult> Reservations()
    {
        var reservations = await _context.Reservations
            .Include(r => r.User)
            .Include(r => r.Book)
            .Include(r => r.FulfilledCopy)
            .OrderByDescending(r => r.ReservedAt)
            .ToListAsync();

        ViewBag.AvailableCopies = await _context.BookCopies
            .Where(c => c.Status == "Available" && c.CopyCondition != "Damaged")
            .ToListAsync();

        return View(reservations);
    }

    // POST: /Admin/FulfillReservation
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> FulfillReservation(int reservationId, int? copyId, string? returnUrl)
    {
        var res = await _context.Reservations
            .Include(r => r.Book)
            .Include(r => r.User)
            .FirstOrDefaultAsync(r => r.ReservationId == reservationId);

        if (res == null)
        {
            TempData["ErrorMessage"] = "Reservation not found.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        if (res.Status != "PENDING")
        {
            TempData["ErrorMessage"] = "Only pending reservations can be fulfilled.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        if (res.User == null || res.User.Status != "Active")
        {
            TempData["ErrorMessage"] = "Cannot fulfill reservation for a suspended or missing reader.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        BookCopy? copy;
        if (copyId.HasValue)
        {
            copy = await _context.BookCopies.FindAsync(copyId.Value);
            if (copy == null || copy.BookId != res.BookId || copy.Status != "Available" || copy.CopyCondition == "Damaged")
            {
                TempData["ErrorMessage"] = "Selected copy is not valid, available, or undamaged for this book.";
                return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
            }
            bool copyHasActiveLoan = await _context.Loans.AnyAsync(l => l.CopyId == copy.CopyId && l.ReturnedAt == null);
            if (copyHasActiveLoan)
            {
                TempData["ErrorMessage"] = "Selected copy already has an active loan record.";
                return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
            }
        }
        else
        {
            copy = await _context.BookCopies
                .FirstOrDefaultAsync(c => c.BookId == res.BookId
                                          && c.Status == "Available"
                                          && c.CopyCondition != "Damaged"
                                          && !_context.Loans.Any(l => l.CopyId == c.CopyId && l.ReturnedAt == null));
        }

        if (copy == null)
        {
            TempData["ErrorMessage"] = "No available copy found to fulfill this reservation.";
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        res.FulfilledCopyId = copy.CopyId;
        res.Status = "READY";
        copy.Status = "Reserved";

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Reservation {reservationId} fulfilled with Copy {copy.CopyId}!";

        return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
    }
}
