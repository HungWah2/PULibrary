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
        pageSize = NormalizePageSize(pageSize);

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
            query = query.Where(b => b.Copies.Any(c => c.Status == "Available" && c.CopyCondition != "Damaged"));
        }

        query = query.OrderBy(b => b.Title);

        int totalCount = await query.CountAsync();
        int totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
        page = Math.Max(1, Math.Min(page, totalPages));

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
            Description = b.Description,
            Authors = b.AssociateBookAuthors.Select(a => a.Author?.AuthorName ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList(),
            Publishers = b.AssociateBookPublishers.Select(p => p.Publisher?.PublisherName ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList(),
            Categories = b.AssociateBookCategories.Select(c => c.Category?.CategoryName ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList(),
            TotalCopies = b.Copies.Count,
            AvailableCopies = b.Copies.Count(c => c.Status == "Available" && c.CopyCondition != "Damaged")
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

    private async Task<string?> ValidateBookInputAsync(
        int? existingBookId,
        string? title,
        string? isbn,
        string? language,
        short edition,
        string? authorName,
        string? publisherName,
        string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "Book title is required.";
        }
        if (title.Trim().Length > 50)
        {
            return "Book title cannot exceed 50 characters.";
        }

        if (!string.IsNullOrWhiteSpace(isbn))
        {
            string normalizedIsbn = isbn.Replace("-", "").Replace(" ", "").Trim();
            if (normalizedIsbn.Length != 13 || !normalizedIsbn.All(char.IsDigit))
            {
                return "ISBN must be exactly 13 digits.";
            }

            bool isbnExists = await _context.Books.AnyAsync(b =>
                b.Isbn != null &&
                b.Isbn.Trim() == normalizedIsbn &&
                (!existingBookId.HasValue || b.BookId != existingBookId.Value));
            if (isbnExists)
            {
                return $"A book with ISBN '{normalizedIsbn}' already exists.";
            }
        }

        string cleanLang = string.IsNullOrWhiteSpace(language) ? "English" : language.Trim();
        if (cleanLang.Length > 20)
        {
            return "Language cannot exceed 20 characters.";
        }

        if (edition < 1)
        {
            return "Edition must be at least 1.";
        }

        if (!string.IsNullOrWhiteSpace(authorName) && authorName.Trim().Length > 30)
        {
            return "Author name cannot exceed 30 characters.";
        }
        if (!string.IsNullOrWhiteSpace(publisherName) && publisherName.Trim().Length > 30)
        {
            return "Publisher name cannot exceed 30 characters.";
        }
        if (!string.IsNullOrWhiteSpace(categoryName) && categoryName.Trim().Length > 30)
        {
            return "Category name cannot exceed 30 characters.";
        }

        return null;
    }

    private static string? NormalizeIsbn(string? isbn)
    {
        if (string.IsNullOrWhiteSpace(isbn))
        {
            return null;
        }
        return isbn.Replace("-", "").Replace(" ", "").Trim();
    }

    // POST: /Admin/AddBook
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddBook(string? title, string? isbn, string? language, short edition, string? description, string? authorName, string? publisherName, string? categoryName)
    {
        string? validationError = await ValidateBookInputAsync(null, title, isbn, language, edition, authorName, publisherName, categoryName);
        if (validationError != null)
        {
            TempData["ErrorMessage"] = validationError;
            return RedirectToAction(nameof(Books));
        }

        var book = new Book
        {
            Title = title!.Trim(),
            Isbn = NormalizeIsbn(isbn),
            Language = string.IsNullOrWhiteSpace(language) ? "English" : language.Trim(),
            Edition = edition,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            PublishedDate = DateTime.Now
        };

        _context.Books.Add(book);
        await _context.SaveChangesAsync();

        if (!string.IsNullOrWhiteSpace(authorName))
        {
            var trimmedAuthor = authorName.Trim();
            var lowerAuthor = trimmedAuthor.ToLower();
            var author = await _context.Authors.FirstOrDefaultAsync(a => a.AuthorName.ToLower() == lowerAuthor)
                         ?? new Author { AuthorName = trimmedAuthor };
            if (author.AuthorId == 0)
            {
                _context.Authors.Add(author);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookAuthors.Add(new AssociateBookAuthor { BookId = book.BookId, AuthorId = author.AuthorId });
        }

        if (!string.IsNullOrWhiteSpace(publisherName))
        {
            var trimmedPub = publisherName.Trim();
            var lowerPub = trimmedPub.ToLower();
            var pub = await _context.Publishers.FirstOrDefaultAsync(p => p.PublisherName.ToLower() == lowerPub)
                      ?? new Publisher { PublisherName = trimmedPub };
            if (pub.PublisherId == 0)
            {
                _context.Publishers.Add(pub);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookPublishers.Add(new AssociateBookPublisher { BookId = book.BookId, PublisherId = pub.PublisherId });
        }

        if (!string.IsNullOrWhiteSpace(categoryName))
        {
            var trimmedCat = categoryName.Trim();
            var lowerCat = trimmedCat.ToLower();
            var cat = await _context.Categories.FirstOrDefaultAsync(c => c.CategoryName.ToLower() == lowerCat)
                      ?? new Category { CategoryName = trimmedCat };
            if (cat.CategoryId == 0)
            {
                _context.Categories.Add(cat);
                await _context.SaveChangesAsync();
            }
            _context.AssociateBookCategories.Add(new AssociateBookCategory { BookId = book.BookId, CategoryId = cat.CategoryId });
        }

        // Add 1 default copy with a collision-free unique shelf location
        int shelfIndex = 1;
        string shelfLocation;
        do
        {
            shelfLocation = $"SH-{book.BookId:D4}-{shelfIndex:D2}";
            shelfIndex++;
        }
        while (await _context.BookCopies.AnyAsync(c => c.ShelfLocation.ToLower() == shelfLocation.ToLower()));

        var copy = new BookCopy
        {
            BookId = book.BookId,
            ShelfLocation = shelfLocation,
            CopyCondition = "Good",
            Status = "Available"
        };
        _context.BookCopies.Add(copy);

        await _context.SaveChangesAsync();
        TempData["SuccessMessage"] = $"Book '{book.Title}' added successfully with initial copy!";
        return RedirectToAction(nameof(Books));
    }

    // POST: /Admin/UpdateBook
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateBook(int bookId, string? title, string? isbn, string? language, short edition, string? description, string? authorName, string? publisherName, string? categoryName)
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

        string? validationError = await ValidateBookInputAsync(bookId, title, isbn, language, edition, authorName, publisherName, categoryName);
        if (validationError != null)
        {
            TempData["ErrorMessage"] = validationError;
            return RedirectToAction(nameof(Books));
        }

        book.Title = title!.Trim();
        book.Isbn = NormalizeIsbn(isbn);
        book.Language = string.IsNullOrWhiteSpace(language) ? "English" : language.Trim();
        book.Edition = edition;
        book.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

        // Update Author without remove+re-add of the same composite key
        if (!string.IsNullOrWhiteSpace(authorName))
        {
            var trimmedAuthor = authorName.Trim();
            var lowerAuthor = trimmedAuthor.ToLower();
            var author = await _context.Authors.FirstOrDefaultAsync(a => a.AuthorName.ToLower() == lowerAuthor)
                         ?? new Author { AuthorName = trimmedAuthor };
            if (author.AuthorId == 0)
            {
                _context.Authors.Add(author);
                await _context.SaveChangesAsync();
            }

            var toRemove = book.AssociateBookAuthors.Where(aba => aba.AuthorId != author.AuthorId).ToList();
            if (toRemove.Any())
            {
                _context.AssociateBookAuthors.RemoveRange(toRemove);
            }
            if (!book.AssociateBookAuthors.Any(aba => aba.AuthorId == author.AuthorId))
            {
                book.AssociateBookAuthors.Add(new AssociateBookAuthor { BookId = book.BookId, AuthorId = author.AuthorId });
            }
        }

        // Update Publisher without remove+re-add of the same composite key
        if (!string.IsNullOrWhiteSpace(publisherName))
        {
            var trimmedPub = publisherName.Trim();
            var lowerPub = trimmedPub.ToLower();
            var pub = await _context.Publishers.FirstOrDefaultAsync(p => p.PublisherName.ToLower() == lowerPub)
                      ?? new Publisher { PublisherName = trimmedPub };
            if (pub.PublisherId == 0)
            {
                _context.Publishers.Add(pub);
                await _context.SaveChangesAsync();
            }

            var toRemove = book.AssociateBookPublishers.Where(abp => abp.PublisherId != pub.PublisherId).ToList();
            if (toRemove.Any())
            {
                _context.AssociateBookPublishers.RemoveRange(toRemove);
            }
            if (!book.AssociateBookPublishers.Any(abp => abp.PublisherId == pub.PublisherId))
            {
                book.AssociateBookPublishers.Add(new AssociateBookPublisher { BookId = book.BookId, PublisherId = pub.PublisherId });
            }
        }

        // Update Category without remove+re-add of the same composite key
        if (!string.IsNullOrWhiteSpace(categoryName))
        {
            var trimmedCat = categoryName.Trim();
            var lowerCat = trimmedCat.ToLower();
            var cat = await _context.Categories.FirstOrDefaultAsync(c => c.CategoryName.ToLower() == lowerCat)
                      ?? new Category { CategoryName = trimmedCat };
            if (cat.CategoryId == 0)
            {
                _context.Categories.Add(cat);
                await _context.SaveChangesAsync();
            }

            var toRemove = book.AssociateBookCategories.Where(abc => abc.CategoryId != cat.CategoryId).ToList();
            if (toRemove.Any())
            {
                _context.AssociateBookCategories.RemoveRange(toRemove);
            }
            if (!book.AssociateBookCategories.Any(abc => abc.CategoryId == cat.CategoryId))
            {
                book.AssociateBookCategories.Add(new AssociateBookCategory { BookId = book.BookId, CategoryId = cat.CategoryId });
            }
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
            .Include(b => b.Copies).ThenInclude(c => c.FulfilledReservations)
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

        if (book.Copies.Any(c => c.Status == "Borrowed" || c.Status == "Reserved" || c.Loans.Any(l => l.ReturnedAt == null))
            || book.Reservations.Any(r => r.Status == "PENDING" || r.Status == "READY"))
        {
            TempData["ErrorMessage"] = $"Cannot delete book '{book.Title}' because copies are currently borrowed or reserved.";
            return RedirectToAction(nameof(Books));
        }

        foreach (var copy in book.Copies)
        {
            foreach (var res in copy.FulfilledReservations)
            {
                res.FulfilledCopyId = null;
            }
            _context.Loans.RemoveRange(copy.Loans);
        }
        _context.Reservations.RemoveRange(book.Reservations);
        _context.BookCopies.RemoveRange(book.Copies);
        _context.AssociateBookAuthors.RemoveRange(book.AssociateBookAuthors);
        _context.AssociateBookPublishers.RemoveRange(book.AssociateBookPublishers);
        _context.AssociateBookCategories.RemoveRange(book.AssociateBookCategories);

        _context.Books.Remove(book);
        await _context.SaveChangesAsync();

        TempData["SuccessMessage"] = $"Book '{book.Title}' deleted from collection.";
        return RedirectToAction(nameof(Books));
    }
}
