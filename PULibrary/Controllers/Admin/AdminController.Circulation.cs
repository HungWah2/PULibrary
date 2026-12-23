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
            TempData["ErrorMessage"] = _locale["Msg.Circ.HoldNotFound"];
            return RedirectToAction(nameof(Circulation));
        }

        if (res.User.Status != "Active")
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.HoldSuspended"];
            return RedirectToAction(nameof(Circulation));
        }

        if (res.FulfilledCopy.CopyCondition == "Damaged")
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.HoldDamaged"];
            return RedirectToAction(nameof(Circulation));
        }

        var policy = res.User.Role?.Policy;
        var activeLoansCount = res.User.Loans.Count(l => l.ReturnedAt == null);
        if (policy != null && activeLoansCount >= policy.MaxLoans)
        {
            TempData["ErrorMessage"] = _locale.Format("Msg.Circ.MaxLoans", policy.MaxLoans);
            return RedirectToAction(nameof(Circulation));
        }

        bool copyHasActiveLoan = await _context.Loans.AnyAsync(l => l.CopyId == res.FulfilledCopy.CopyId && l.ReturnedAt == null);
        if (copyHasActiveLoan)
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.CopyHasActiveLoan"];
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

        TempData["SuccessMessage"] = _locale.Format("Msg.Circ.HoldCheckedOut", loan.CopyId, res.User.Name, loan.DueAt.ToString("dd MMM yyyy"));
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
            TempData["ErrorMessage"] = _locale["Msg.Circ.ReaderNotFoundOrSuspended"];
            return RedirectToAction(nameof(Circulation));
        }

        var policy = user.Role?.Policy;
        var activeLoansCount = user.Loans.Count(l => l.ReturnedAt == null);
        if (policy != null && activeLoansCount >= policy.MaxLoans)
        {
            TempData["ErrorMessage"] = _locale.Format("Msg.Circ.MaxLoans", policy.MaxLoans);
            return RedirectToAction(nameof(Circulation));
        }

        var copy = await _context.BookCopies.FindAsync(copyId);
        if (copy == null || copy.Status != "Available")
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.CopyUnavailable"];
            return RedirectToAction(nameof(Circulation));
        }

        if (copy.CopyCondition == "Damaged")
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.CopyDamaged"];
            return RedirectToAction(nameof(Circulation));
        }

        bool copyHasActiveLoan = await _context.Loans.AnyAsync(l => l.CopyId == copyId && l.ReturnedAt == null);
        if (copyHasActiveLoan)
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.SelectedCopyHasLoan"];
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

        TempData["SuccessMessage"] = _locale.Format("Msg.Circ.LoanCreated", loan.LoanId, user.Name, loan.DueAt.ToString("dd MMM yyyy"));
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
            TempData["ErrorMessage"] = _locale["Msg.User.LoanNotFound"];
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        if (loan.ReturnedAt != null)
        {
            TempData["ErrorMessage"] = _locale.Format("Msg.Circ.AlreadyReturned", loanId);
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        var now = DateTime.Now;
        loan.ReturnedAt = now >= loan.BorrowedAt ? now : loan.BorrowedAt.AddSeconds(1);
        if (loan.Copy != null)
        {
            loan.Copy.Status = "Available";
        }

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = _locale.Format("Msg.Circ.Returned", loanId);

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
            TempData["ErrorMessage"] = _locale["Msg.User.LoanNotFound"];
            return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
        }

        if (loan.ReturnedAt != null)
        {
            TempData["ErrorMessage"] = _locale.Format("Msg.Circ.RenewAlreadyReturned", loanId);
            return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
        }

        if (loan.User == null || loan.User.Status != "Active")
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.RenewSuspended"];
            return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
        }

        var policy = loan.User.Role?.Policy;
        var maxRenewals = policy?.MaxRenewals ?? 1;
        if (loan.RenewalCount >= maxRenewals)
        {
            TempData["ErrorMessage"] = _locale.Format("Msg.Circ.RenewLimit", maxRenewals);
            return RedirectToLocalOrDefault(returnUrl, nameof(Circulation));
        }

        int extensionDays = (policy != null && policy.LoanDays > 0) ? policy.LoanDays : 14;
        loan.RenewalCount++;
        loan.DueAt = loan.DueAt.AddDays(extensionDays);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = _locale.Format("Msg.Circ.Renewed", loanId, loan.DueAt.ToString("dd MMM yyyy"), loan.RenewalCount, maxRenewals);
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
            TempData["ErrorMessage"] = _locale["Msg.User.ReservationNotFound"];
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        if (res.Status != "PENDING")
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.FulfillOnlyPending"];
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        if (res.User == null || res.User.Status != "Active")
        {
            TempData["ErrorMessage"] = _locale["Msg.Circ.FulfillSuspended"];
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        BookCopy? copy;
        if (copyId.HasValue)
        {
            copy = await _context.BookCopies.FindAsync(copyId.Value);
            if (copy == null || copy.BookId != res.BookId || copy.Status != "Available" || copy.CopyCondition == "Damaged")
            {
                TempData["ErrorMessage"] = _locale["Msg.Circ.FulfillInvalidCopy"];
                return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
            }
            bool copyHasActiveLoan = await _context.Loans.AnyAsync(l => l.CopyId == copy.CopyId && l.ReturnedAt == null);
            if (copyHasActiveLoan)
            {
                TempData["ErrorMessage"] = _locale["Msg.Circ.SelectedCopyHasLoan"];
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
            TempData["ErrorMessage"] = _locale["Msg.Circ.FulfillNoCopy"];
            return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
        }

        res.FulfilledCopyId = copy.CopyId;
        res.Status = "READY";
        copy.Status = "Reserved";

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = _locale.Format("Msg.Circ.Fulfilled", reservationId, copy.CopyId);

        return RedirectToLocalOrDefault(returnUrl, nameof(Dashboard));
    }
}
