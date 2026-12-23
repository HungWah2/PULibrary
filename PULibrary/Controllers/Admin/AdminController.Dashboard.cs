using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;

namespace PULibrary.Controllers;

public partial class AdminController : Controller
{
    // GET: /Admin or /Admin/Index or /Admin/Dashboard
    public async Task<IActionResult> Index()
    {
        return await Dashboard();
    }

    public async Task<IActionResult> Dashboard()
    {
        var now = DateTime.Now;

        var activeLoansQuery = _context.Loans
            .Include(l => l.User)
            .Include(l => l.Copy)
                .ThenInclude(c => c!.Book)
            .Where(l => l.ReturnedAt == null);

        var activeLoansList = await activeLoansQuery.ToListAsync();

        var overdueLoansList = activeLoansList
            .Where(l => l.DueAt < now)
            .OrderBy(l => l.DueAt)
            .ToList();

        var normalActiveLoansList = activeLoansList
            .Where(l => l.DueAt >= now)
            .OrderBy(l => l.DueAt)
            .ToList();

        var pendingRes = await _context.Reservations
            .Include(r => r.User)
            .Include(r => r.Book)
            .Where(r => r.Status == "PENDING")
            .OrderBy(r => r.ReservedAt)
            .FirstOrDefaultAsync();

        int? suggestedCopyId = null;
        if (pendingRes != null)
        {
            var avCopy = await _context.BookCopies
                .FirstOrDefaultAsync(c => c.BookId == pendingRes.BookId && c.Status == "Available" && c.CopyCondition != "Damaged");
            suggestedCopyId = avCopy?.CopyId;
        }

        var fulfilledRes = await _context.Reservations
            .Include(r => r.User)
            .Include(r => r.Book)
            .Include(r => r.FulfilledCopy)
            .Where(r => r.Status == "READY" || r.Status == "FULFILLED")
            .OrderByDescending(r => r.ReservedAt)
            .FirstOrDefaultAsync();

        var copyInRepair = await _context.BookCopies
            .Include(c => c.Book)
            .FirstOrDefaultAsync(c => c.CopyCondition == "Damaged");

        var totalCopies = await _context.BookCopies.CountAsync();
        var availableCopies = await _context.BookCopies.CountAsync(c => c.Status == "Available" && c.CopyCondition != "Damaged");
        var awaitingFulfillment = await _context.Reservations.CountAsync(r => r.Status == "PENDING");
        var copiesInRepairCount = await _context.BookCopies.CountAsync(c => c.CopyCondition == "Damaged");
        var totalBooks = await _context.Books.CountAsync();

        var vm = new AdminDashboardViewModel
        {
            ActiveLoansCount = activeLoansList.Count,
            OverdueLoansCount = overdueLoansList.Count,
            AwaitingFulfillmentCount = awaitingFulfillment,
            CopiesInRepairCount = copiesInRepairCount,
            AvailableCopiesCount = availableCopies,
            TotalCopiesCount = totalCopies,
            TotalBooksCount = totalBooks,
            OverdueLoans = overdueLoansList.Select(l => new LoanItemViewModel
            {
                LoanId = l.LoanId,
                UserId = l.UserId,
                BorrowerName = l.User?.Name ?? "Unknown",
                BookTitle = l.Copy?.Book?.Title ?? "Unknown Title",
                CopyId = l.CopyId,
                ShelfLocation = l.Copy?.ShelfLocation ?? "",
                BorrowedAt = l.BorrowedAt,
                DueAt = l.DueAt,
                RenewalCount = l.RenewalCount,
                IsOverdue = true
            }).ToList(),
            ActiveLoans = normalActiveLoansList.Select(l => new LoanItemViewModel
            {
                LoanId = l.LoanId,
                UserId = l.UserId,
                BorrowerName = l.User?.Name ?? "Unknown",
                BookTitle = l.Copy?.Book?.Title ?? "Unknown Title",
                CopyId = l.CopyId,
                ShelfLocation = l.Copy?.ShelfLocation ?? "",
                BorrowedAt = l.BorrowedAt,
                DueAt = l.DueAt,
                RenewalCount = l.RenewalCount,
                IsOverdue = false
            }).ToList(),
            PendingReservation = pendingRes == null ? null : new ReservationItemViewModel
            {
                ReservationId = pendingRes.ReservationId,
                UserId = pendingRes.UserId,
                ReaderName = pendingRes.User?.Name ?? "",
                BookId = pendingRes.BookId,
                BookTitle = pendingRes.Book?.Title ?? "",
                ReservedAt = pendingRes.ReservedAt,
                Status = pendingRes.Status,
                SuggestedAvailableCopyId = suggestedCopyId
            },
            FulfilledReservation = fulfilledRes == null ? null : new ReservationItemViewModel
            {
                ReservationId = fulfilledRes.ReservationId,
                UserId = fulfilledRes.UserId,
                ReaderName = fulfilledRes.User?.Name ?? "",
                BookId = fulfilledRes.BookId,
                BookTitle = fulfilledRes.Book?.Title ?? "",
                FulfilledCopyId = fulfilledRes.FulfilledCopyId,
                ReservedAt = fulfilledRes.ReservedAt,
                Status = fulfilledRes.Status
            },
            CopyInRepair = copyInRepair == null ? null : new BookCopyItemViewModel
            {
                CopyId = copyInRepair.CopyId,
                BookId = copyInRepair.BookId,
                BookTitle = copyInRepair.Book?.Title ?? "",
                ShelfLocation = copyInRepair.ShelfLocation,
                CopyCondition = copyInRepair.CopyCondition,
                Status = copyInRepair.Status
            }
        };

        return View("Dashboard", vm);
    }
}
