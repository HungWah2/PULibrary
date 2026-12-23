using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;

namespace PULibrary.Controllers;

public partial class AdminController : Controller
{
    // GET: /Admin/Copies
    public async Task<IActionResult> Copies(string? status, string? condition, string? search, int page = 1, int pageSize = 8)
    {
        pageSize = NormalizePageSize(pageSize);

        var query = _context.BookCopies
            .Include(c => c.Book)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(c => c.Book!.Title.ToLower().Contains(term) ||
                                     c.ShelfLocation.ToLower().Contains(term) ||
                                     c.CopyId.ToString().Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(status) && status != "All")
        {
            query = query.Where(c => c.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(condition) && condition != "All")
        {
            query = query.Where(c => c.CopyCondition == condition);
        }

        query = query.OrderBy(c => c.BookId).ThenBy(c => c.CopyId);

        int totalCount = await query.CountAsync();
        int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        page = Math.Max(1, Math.Min(page, totalPages));

        var copies = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        ViewBag.Search = search;
        ViewBag.Status = status;
        ViewBag.Condition = condition;
        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalCount = totalCount;
        ViewBag.PageSize = pageSize;
        ViewBag.Books = await _context.Books.OrderBy(b => b.Title).ToListAsync();

        return View(copies);
    }

    // POST: /Admin/AddCopy
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddCopy(int bookId, string? shelfLocation, string? copyCondition)
    {
        bool bookExists = await _context.Books.AnyAsync(b => b.BookId == bookId);
        if (!bookExists)
        {
            TempData["ErrorMessage"] = $"Book #{bookId} was not found.";
            return RedirectToAction(nameof(Copies));
        }

        if (string.IsNullOrWhiteSpace(shelfLocation))
        {
            TempData["ErrorMessage"] = "Shelf location cannot be empty.";
            return RedirectToAction(nameof(Copies));
        }

        string cleanShelf = shelfLocation.Trim();
        if (cleanShelf.Length > 255)
        {
            TempData["ErrorMessage"] = "Shelf location cannot exceed 255 characters.";
            return RedirectToAction(nameof(Copies));
        }

        bool shelfExists = await _context.BookCopies.AnyAsync(c => c.ShelfLocation.ToLower() == cleanShelf.ToLower());
        if (shelfExists)
        {
            TempData["ErrorMessage"] = $"Shelf location '{cleanShelf}' is already assigned to another physical copy. Each shelf location must be unique.";
            return RedirectToAction(nameof(Copies));
        }

        string cleanCondition = string.IsNullOrWhiteSpace(copyCondition) ? "Good" : copyCondition.Trim();
        if (!ValidCopyConditions.Contains(cleanCondition))
        {
            TempData["ErrorMessage"] = "Invalid copy condition selected.";
            return RedirectToAction(nameof(Copies));
        }

        var copy = new BookCopy
        {
            BookId = bookId,
            ShelfLocation = cleanShelf,
            CopyCondition = cleanCondition,
            Status = "Available"
        };

        _context.BookCopies.Add(copy);
        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Physical copy #{copy.CopyId} added at shelf location '{copy.ShelfLocation}'!";
        return RedirectToAction(nameof(Copies));
    }

    // POST: /Admin/DeleteCopy
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCopy(int copyId)
    {
        var copy = await _context.BookCopies
            .Include(c => c.Loans)
            .Include(c => c.FulfilledReservations)
            .FirstOrDefaultAsync(c => c.CopyId == copyId);

        if (copy == null)
        {
            TempData["ErrorMessage"] = "Copy not found.";
            return RedirectToAction(nameof(Copies));
        }

        if (copy.Status == "Borrowed" || copy.Loans.Any(l => l.ReturnedAt == null))
        {
            TempData["ErrorMessage"] = $"Cannot delete physical copy #{copyId} because it is currently borrowed.";
            return RedirectToAction(nameof(Copies));
        }

        if (copy.Status == "Reserved" || copy.FulfilledReservations.Any(r => r.Status == "READY"))
        {
            TempData["ErrorMessage"] = $"Cannot delete physical copy #{copyId} because it is currently reserved for a reader.";
            return RedirectToAction(nameof(Copies));
        }

        // Detach historical reservations referencing this copy (fk_res_copy) before deleting
        foreach (var res in copy.FulfilledReservations)
        {
            res.FulfilledCopyId = null;
        }

        _context.Loans.RemoveRange(copy.Loans);
        _context.BookCopies.Remove(copy);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Physical copy #{copyId} removed from inventory.";
        return RedirectToAction(nameof(Copies));
    }

    // POST: /Admin/UpdateCopyCondition
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateCopyCondition(int copyId, string? condition, string? status)
    {
        var copy = await _context.BookCopies
            .Include(c => c.Loans)
            .Include(c => c.FulfilledReservations)
            .FirstOrDefaultAsync(c => c.CopyId == copyId);

        if (copy == null)
        {
            TempData["ErrorMessage"] = $"Copy #{copyId} not found.";
            return RedirectToAction(nameof(Copies));
        }

        string cleanCondition = (condition ?? "").Trim();
        string cleanStatus = (status ?? "").Trim();

        if (!ValidCopyConditions.Contains(cleanCondition))
        {
            TempData["ErrorMessage"] = "Invalid copy condition.";
            return RedirectToAction(nameof(Copies));
        }

        if (!ValidCopyStatuses.Contains(cleanStatus))
        {
            TempData["ErrorMessage"] = "Invalid copy status.";
            return RedirectToAction(nameof(Copies));
        }

        bool hasActiveLoan = copy.Loans.Any(l => l.ReturnedAt == null);
        bool hasActiveHold = copy.FulfilledReservations.Any(r => r.Status == "READY")
                             || (copy.Status == "Reserved" && copy.FulfilledReservations.Any(r => r.Status == "FULFILLED"));

        if (hasActiveLoan && cleanStatus != "Borrowed")
        {
            TempData["ErrorMessage"] = $"Cannot change copy #{copyId} from Borrowed while an active loan exists.";
            return RedirectToAction(nameof(Copies));
        }

        if (!hasActiveLoan && cleanStatus == "Borrowed")
        {
            TempData["ErrorMessage"] = $"Cannot mark copy #{copyId} as Borrowed without an active loan record. Use the Circulation desk instead.";
            return RedirectToAction(nameof(Copies));
        }

        if (hasActiveHold && cleanStatus != "Reserved")
        {
            TempData["ErrorMessage"] = $"Cannot change copy #{copyId} from Reserved while an active hold exists.";
            return RedirectToAction(nameof(Copies));
        }

        if (!hasActiveHold && cleanStatus == "Reserved")
        {
            TempData["ErrorMessage"] = $"Cannot mark copy #{copyId} as Reserved without an active reservation hold.";
            return RedirectToAction(nameof(Copies));
        }

        copy.CopyCondition = cleanCondition;
        copy.Status = cleanStatus;
        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Copy #{copyId} updated!";
        return RedirectToAction(nameof(Copies));
    }
}
