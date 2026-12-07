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
        int totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
        page = Math.Max(1, Math.Min(page, totalPages > 0 ? totalPages : 1));

        var loans = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        ViewBag.CurrentFilter = filter ?? "all";
        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalCount = totalCount;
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
            .Where(c => c.Status == "Available")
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
            .Include(r => r.FulfilledCopy)
            .FirstOrDefaultAsync(r => r.ReservationId == reservationId);

        if (res == null || res.FulfilledCopy == null || res.User == null
            || (res.Status != "READY" && !(res.Status == "FULFILLED" && res.FulfilledCopy.Status == "Reserved")))
        {
            TempData["ErrorMessage"] = "Held reservation not found or already checked out.";
            return RedirectToAction(nameof(Circulation));
        }

        var policy = res.User.Role?.Policy;
        int loanDays = policy?.LoanDays ?? 14;

        var loan = new Loan
        {
            UserId = res.UserId,
            CopyId = res.FulfilledCopyId!.Value,
            BorrowedAt = DateTime.Now,
            DueAt = DateTime.Now.AddDays(loanDays),
            RenewalCount = 0,
            ProcessedBy = HttpContext.Session.GetInt32("UserId") ?? 1001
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

        int loanDays = policy?.LoanDays ?? 14;
        var loan = new Loan
        {
            UserId = userId,
            CopyId = copyId,
            RenewalCount = 0,
            BorrowedAt = DateTime.Now,
            DueAt = DateTime.Now.AddDays(loanDays),
            ProcessedBy = 1001 // Staff Jamie Lee
        };

        copy.Status = "Borrowed";
        _context.Loans.Add(loan);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Loan {loan.LoanId} successfully created for {user.Name}! Due date: {loan.DueAt:dd MMM yyyy}.";
        return RedirectToAction(nameof(Circulation));
    }

    // POST: /Admin/ReturnLoan
    [HttpPost]
    public async Task<IActionResult> ReturnLoan(int loanId, string? returnUrl)
    {
        var loan = await _context.Loans
            .Include(l => l.Copy)
            .FirstOrDefaultAsync(l => l.LoanId == loanId);

        if (loan == null)
        {
            TempData["ErrorMessage"] = "Loan not found.";
            return RedirectToAction(nameof(Dashboard));
        }

        loan.ReturnedAt = DateTime.Now;
        if (loan.Copy != null)
        {
            loan.Copy.Status = "Available";
        }

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Loan {loanId} successfully marked as returned!";

        if (!string.IsNullOrEmpty(returnUrl))
        {
            return Redirect(returnUrl);
        }
        return RedirectToAction(nameof(Dashboard));
    }

    // POST: /Admin/RenewLoan
    [HttpPost]
    public async Task<IActionResult> RenewLoan(int loanId, string? returnUrl)
    {
        var loan = await _context.Loans
            .Include(l => l.User).ThenInclude(u => u!.Role).ThenInclude(r => r!.Policy)
            .FirstOrDefaultAsync(l => l.LoanId == loanId);

        if (loan == null)
        {
            TempData["ErrorMessage"] = "Loan not found.";
            return RedirectToAction(nameof(Circulation));
        }

        var policy = loan.User?.Role?.Policy;
        var maxRenewals = policy?.MaxRenewals ?? 1;
        if (loan.RenewalCount >= maxRenewals)
        {
            TempData["ErrorMessage"] = $"Cannot renew: Maximum renewals ({maxRenewals}) reached for this reader's role.";
            return RedirectToAction(nameof(Circulation));
        }

        int extensionDays = policy?.LoanDays ?? 14;
        loan.RenewalCount++;
        loan.DueAt = loan.DueAt.AddDays(extensionDays);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Loan {loanId} renewed! New due date: {loan.DueAt:dd MMM yyyy}. Renewal count: {loan.RenewalCount}/{maxRenewals}.";
        if (!string.IsNullOrEmpty(returnUrl))
        {
            return Redirect(returnUrl);
        }
        return RedirectToAction(nameof(Circulation));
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
            .Where(c => c.Status == "Available")
            .ToListAsync();

        return View(reservations);
    }

    // POST: /Admin/FulfillReservation
    [HttpPost]
    public async Task<IActionResult> FulfillReservation(int reservationId, int? copyId, string? returnUrl)
    {
        var res = await _context.Reservations
            .Include(r => r.Book)
            .FirstOrDefaultAsync(r => r.ReservationId == reservationId);

        if (res == null)
        {
            TempData["ErrorMessage"] = "Reservation not found.";
            return RedirectToAction(nameof(Dashboard));
        }

        BookCopy? copy = null;
        if (copyId.HasValue)
        {
            copy = await _context.BookCopies.FindAsync(copyId.Value);
        }
        else
        {
            copy = await _context.BookCopies.FirstOrDefaultAsync(c => c.BookId == res.BookId && c.Status == "Available");
        }

        if (copy == null)
        {
            TempData["ErrorMessage"] = "No available copy found to fulfill this reservation.";
            return RedirectToAction(nameof(Dashboard));
        }

        res.FulfilledCopyId = copy.CopyId;
        res.Status = "READY";
        copy.Status = "Reserved";

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Reservation {reservationId} fulfilled with Copy {copy.CopyId}!";

        if (!string.IsNullOrEmpty(returnUrl))
        {
            return Redirect(returnUrl);
        }
        return RedirectToAction(nameof(Dashboard));
    }
}
