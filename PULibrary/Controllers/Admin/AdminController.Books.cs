using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;

namespace PULibrary.Controllers;

public partial class AdminController : Controller
{
    // GET: /Admin/Books
    public async Task<IActionResult> Books(string? search, string? category, string? language, string? availability, int page = 1, int pageSize = 8)
    {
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
                                     (b.Isbn != null && b.Isbn.Contains(term)) ||
                                     b.AssociateBookAuthors.Any(a => a.Author!.AuthorName.ToLower().Contains(term)) ||
                                     b.AssociateBookPublishers.Any(p => p.Publisher!.PublisherName.ToLower().Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(language) && language != "All")
        {
            query = query.Where(b => b.Language == language);
        }

        if (!string.IsNullOrWhiteSpace(category) && category != "All")
        {
            query = query.Where(b => b.AssociateBookCategories.Any(c => c.Category!.CategoryName == category));
        }

        if (availability == "Available")
        {
            query = query.Where(b => b.Copies.Any(c => c.Status == "Available"));
        }

        query = query.OrderBy(b => b.Title);

        int totalCount = await query.CountAsync();
        int totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);
        page = Math.Max(1, Math.Min(page, totalPages > 0 ? totalPages : 1));

        var books = await query.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        var allCats = await _context.Categories.Select(c => c.CategoryName).Distinct().OrderBy(c => c).ToListAsync();
        var allLangs = await _context.Books.Select(b => b.Language).Distinct().OrderBy(l => l).ToListAsync();
        var totalPhysicalCopies = await _context.BookCopies.CountAsync();

        var bookItems = books.Select(b => new BookCatalogItemViewModel
        {
            BookId = b.BookId,
            Isbn = b.Isbn,
            Title = b.Title,
            Language = b.Language,
            Edition = b.Edition,
            CoverImage = b.CoverImage,
            Authors = b.AssociateBookAuthors.Select(a => a.Author?.AuthorName ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList(),
            Publishers = b.AssociateBookPublishers.Select(p => p.Publisher?.PublisherName ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList(),
            Categories = b.AssociateBookCategories.Select(c => c.Category?.CategoryName ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList(),
            TotalCopies = b.Copies.Count,
            AvailableCopies = b.Copies.Count(c => c.Status == "Available")
        }).ToList();

        var vm = new BookCatalogViewModel
        {
            SearchQuery = search,
            SelectedCategory = category,
            SelectedLanguage = language,
            SelectedAvailability = availability,
            Books = bookItems,
            AllCategories = allCats,
            AllLanguages = allLangs,
            TotalBooksCount = totalCount,
            TotalPhysicalCopiesCount = totalPhysicalCopies,
            CurrentPage = page,
            TotalPages = totalPages,
            PageSize = pageSize
        };

        return View(vm);
    }

    // POST: /Admin/AddBook
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddBook(string title, string isbn, string language, short edition, string? description, string authorName, string publisherName, string categoryName)
    {
        var book = new Book
        {
            Title = title.Trim(),
            Isbn = string.IsNullOrWhiteSpace(isbn) ? null : isbn.Trim(),
            Language = string.IsNullOrWhiteSpace(language) ? "English" : language.Trim(),
            Edition = edition > 0 ? edition : (short)1,
            Description = description?.Trim(),
            PublishedDate = DateTime.Now
        };

        _context.Books.Add(book);
        await _context.SaveChangesAsync();

        if (!string.IsNullOrWhiteSpace(authorName))
        {
            var author = await _context.Authors.FirstOrDefaultAsync(a => a.AuthorName == authorName.Trim())
                         ?? new Author { AuthorName = authorName.Trim() };
            if (author.AuthorId == 0)
            {
                _context.Authors.Add(author);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookAuthors.Add(new AssociateBookAuthor { BookId = book.BookId, AuthorId = author.AuthorId });
        }

        if (!string.IsNullOrWhiteSpace(publisherName))
        {
            var pub = await _context.Publishers.FirstOrDefaultAsync(p => p.PublisherName == publisherName.Trim())
                      ?? new Publisher { PublisherName = publisherName.Trim() };
            if (pub.PublisherId == 0)
            {
                _context.Publishers.Add(pub);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookPublishers.Add(new AssociateBookPublisher { BookId = book.BookId, PublisherId = pub.PublisherId });
        }

        if (!string.IsNullOrWhiteSpace(categoryName))
        {
            var cat = await _context.Categories.FirstOrDefaultAsync(c => c.CategoryName == categoryName.Trim())
                      ?? new Category { CategoryName = categoryName.Trim() };
            if (cat.CategoryId == 0)
            {
                _context.Categories.Add(cat);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookCategories.Add(new AssociateBookCategory { BookId = book.BookId, CategoryId = cat.CategoryId });
        }

        // Add 1 default copy with unique shelf location
        var copy = new BookCopy
        {
            BookId = book.BookId,
            ShelfLocation = $"SH-{book.BookId:D4}-01",
            CopyCondition = "Good",
            Status = "Available"
        };
        _context.BookCopies.Add(copy);

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Book '{title}' added successfully with initial copy!";
        return RedirectToAction(nameof(Books));
    }

    // POST: /Admin/UpdateBook
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateBook(int bookId, string title, string? isbn, string language, short edition, string? description, string authorName, string publisherName, string categoryName)
    {
        var book = await _context.Books
            .Include(b => b.AssociateBookAuthors)
            .Include(b => b.AssociateBookPublishers)
            .Include(b => b.AssociateBookCategories)
            .FirstOrDefaultAsync(b => b.BookId == bookId);

        if (book == null)
        {
            TempData["ErrorMessage"] = "Book not found.";
            return RedirectToAction(nameof(Books));
        }

        book.Title = title.Trim();
        book.Isbn = string.IsNullOrWhiteSpace(isbn) ? null : isbn.Trim();
        book.Language = string.IsNullOrWhiteSpace(language) ? "English" : language.Trim();
        book.Edition = edition > 0 ? edition : (short)1;
        book.Description = description?.Trim();

        // Update Author
        if (!string.IsNullOrWhiteSpace(authorName))
        {
            var author = await _context.Authors.FirstOrDefaultAsync(a => a.AuthorName.ToLower() == authorName.Trim().ToLower())
                         ?? new Author { AuthorName = authorName.Trim() };
            if (author.AuthorId == 0)
            {
                _context.Authors.Add(author);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookAuthors.RemoveRange(book.AssociateBookAuthors);
            book.AssociateBookAuthors.Add(new AssociateBookAuthor { BookId = book.BookId, AuthorId = author.AuthorId });
        }

        // Update Publisher
        if (!string.IsNullOrWhiteSpace(publisherName))
        {
            var pub = await _context.Publishers.FirstOrDefaultAsync(p => p.PublisherName.ToLower() == publisherName.Trim().ToLower())
                      ?? new Publisher { PublisherName = publisherName.Trim() };
            if (pub.PublisherId == 0)
            {
                _context.Publishers.Add(pub);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookPublishers.RemoveRange(book.AssociateBookPublishers);
            book.AssociateBookPublishers.Add(new AssociateBookPublisher { BookId = book.BookId, PublisherId = pub.PublisherId });
        }

        // Update Category
        if (!string.IsNullOrWhiteSpace(categoryName))
        {
            var cat = await _context.Categories.FirstOrDefaultAsync(c => c.CategoryName.ToLower() == categoryName.Trim().ToLower())
                      ?? new Category { CategoryName = categoryName.Trim() };
            if (cat.CategoryId == 0)
            {
                _context.Categories.Add(cat);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookCategories.RemoveRange(book.AssociateBookCategories);
            book.AssociateBookCategories.Add(new AssociateBookCategory { BookId = book.BookId, CategoryId = cat.CategoryId });
        }

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Book #{book.BookId} '{book.Title}' updated successfully!";
        return RedirectToAction(nameof(Books));
    }

    // POST: /Admin/DeleteBook
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteBook(int bookId)
    {
        var book = await _context.Books
            .Include(b => b.Copies).ThenInclude(c => c.Loans)
            .Include(b => b.Reservations)
            .Include(b => b.AssociateBookAuthors)
            .Include(b => b.AssociateBookPublishers)
            .Include(b => b.AssociateBookCategories)
            .FirstOrDefaultAsync(b => b.BookId == bookId);

        if (book == null)
        {
            TempData["ErrorMessage"] = "Book not found.";
            return RedirectToAction(nameof(Books));
        }

        if (book.Copies.Any(c => c.Status == "Borrowed" || c.Status == "Reserved" || c.Loans.Any(l => l.ReturnedAt == null)))
        {
            TempData["ErrorMessage"] = $"Cannot delete book '{book.Title}' because copies are currently borrowed or reserved.";
            return RedirectToAction(nameof(Books));
        }

        foreach (var copy in book.Copies)
        {
            _context.Loans.RemoveRange(copy.Loans);
        }
        _context.BookCopies.RemoveRange(book.Copies);
        _context.Reservations.RemoveRange(book.Reservations);
        _context.AssociateBookAuthors.RemoveRange(book.AssociateBookAuthors);
        _context.AssociateBookPublishers.RemoveRange(book.AssociateBookPublishers);
        _context.AssociateBookCategories.RemoveRange(book.AssociateBookCategories);

        _context.Books.Remove(book);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Book '{book.Title}' deleted from collection.";
        return RedirectToAction(nameof(Books));
    }
}
