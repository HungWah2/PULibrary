using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;
using PULibrary.Services;

namespace PULibrary.Controllers;

public class CatalogController : Controller
{
    private readonly LibraryDbContext _context;
    private readonly ILocaleService _locale;

    public CatalogController(LibraryDbContext context, ILocaleService? locale = null)
    {
        _context = context;
        _locale = locale ?? LocaleService.DefaultEnglish;
    }

    // GET: /Catalog or /Catalog/Index
    public async Task<IActionResult> Index(string? search, string? category, int page = 1, int pageSize = 8)
    {
        pageSize = pageSize <= 0 ? 8 : Math.Min(pageSize, 100);

        var query = _context.Books
            .Include(b => b.AssociateBookAuthors).ThenInclude(aba => aba.Author)
            .Include(b => b.AssociateBookPublishers).ThenInclude(abp => abp.Publisher)
            .Include(b => b.AssociateBookCategories).ThenInclude(abc => abc.Category)
            .Include(b => b.Copies)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(b => b.Title.ToLower().Contains(term) ||
                                     (b.Isbn != null && b.Isbn.ToLower().Contains(term)) ||
                                     b.AssociateBookAuthors.Any(a => a.Author!.AuthorName.ToLower().Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(category) && category != "All")
        {
            query = query.Where(b => b.AssociateBookCategories.Any(c => c.Category!.CategoryName == category));
        }

        query = query.OrderBy(b => b.Title);

        int totalCount = await query.CountAsync();
        int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        page = Math.Max(1, Math.Min(page, totalPages));

        var books = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        ViewBag.Search = search;
        ViewBag.Category = category;
        ViewBag.AllCategories = await _context.Categories.Select(c => c.CategoryName).Distinct().OrderBy(c => c).ToListAsync();
        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalCount = totalCount;
        ViewBag.PageSize = pageSize;

        return View(books);
    }

    // GET: /Catalog/Detail/101 (Figma node 1:2628)
    public async Task<IActionResult> Detail(int id)
    {
        var book = await _context.Books
            .Include(b => b.AssociateBookAuthors).ThenInclude(aba => aba.Author)
            .Include(b => b.AssociateBookPublishers).ThenInclude(abp => abp.Publisher)
            .Include(b => b.AssociateBookCategories).ThenInclude(abc => abc.Category)
            .Include(b => b.Copies).ThenInclude(c => c.Loans)
            .FirstOrDefaultAsync(b => b.BookId == id);

        if (book == null)
        {
            return NotFound();
        }

        ViewBag.CurrentUserId = HttpContext.Session.GetInt32("UserId");

        return View(book);
    }

    // POST: /Catalog/Reserve
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reserve(int bookId)
    {
        int? sessionUserId = HttpContext.Session.GetInt32("UserId");
        if (!sessionUserId.HasValue)
        {
            TempData["ErrorMessage"] = _locale["Msg.Catalog.SignInToReserve"];
            return RedirectToAction("SignIn", "Account", new { returnUrl = Url?.Action(nameof(Detail), new { id = bookId }) });
        }

        var bookExists = await _context.Books.AnyAsync(b => b.BookId == bookId);
        if (!bookExists)
        {
            return NotFound();
        }

        var user = await _context.Users.FindAsync(sessionUserId.Value);
        if (user == null || user.Status != "Active")
        {
            TempData["ErrorMessage"] = _locale["Msg.Catalog.ReaderNotFoundOrSuspended"];
            return RedirectToAction(nameof(Detail), new { id = bookId });
        }

        var existingActive = await _context.Reservations
            .FirstOrDefaultAsync(r => r.UserId == sessionUserId.Value && r.BookId == bookId && (r.Status == "PENDING" || r.Status == "READY"));

        if (existingActive != null)
        {
            TempData["ErrorMessage"] = _locale["Msg.Catalog.DuplicateHold"];
            return RedirectToAction(nameof(Detail), new { id = bookId });
        }

        var res = new Reservation
        {
            UserId = sessionUserId.Value,
            BookId = bookId,
            ReservedAt = DateTime.Now,
            Status = "PENDING"
        };

        _context.Reservations.Add(res);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = _locale["Msg.Catalog.ReserveSuccess"];
        return RedirectToAction(nameof(Detail), new { id = bookId });
    }
}
