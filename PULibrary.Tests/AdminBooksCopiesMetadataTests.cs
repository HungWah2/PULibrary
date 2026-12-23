using Microsoft.AspNetCore.Mvc;
using PULibrary.Controllers;
using PULibrary.Models;
using PULibrary.Tests.TestHelpers;
using Xunit;

namespace PULibrary.Tests;

public class AdminBooksCopiesMetadataTests
{
    private static AdminController CreateController(TestDbScope scope)
    {
        var controller = ControllerTestHelper.AttachContext(new AdminController(scope.Context));
        ControllerTestHelper.SignInAs(controller, 1001, "Jamie Lee", "Admin", 4);
        return controller;
    }

    [Fact]
    public async Task BooksGet_NormalizesPageSizeFiltersDamagedCopiesAndIncludesDescription()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.Books("9780007207516", "Nature", "English", "Available", page: -1, pageSize: 0);
        var view = Assert.IsType<ViewResult>(result);
        var vm = Assert.IsType<BookCatalogViewModel>(view.Model);

        Assert.Equal(8, vm.PageSize);
        Assert.Equal(1, vm.CurrentPage);
        var book = Assert.Single(vm.Books);
        Assert.Equal(101, book.BookId);
        Assert.Equal("A photographic guide to trees.", book.Description);
        // Book 101 has 1 Good Available, 1 Borrowed, 1 Damaged Available -> only 1 truly available
        Assert.Equal(3, book.TotalCopies);
        Assert.Equal(1, book.AvailableCopies);
    }

    [Fact]
    public async Task AddBook_ValidationErrors_LeaveNoOrphanBooks()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        int initialCount = scope.Context.Books.Count();

        await controller.AddBook(null, "9781234567890", "English", 1, null, "Auth", "Pub", "Cat");
        Assert.Contains("title is required", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddBook(new string('T', 51), "9781234567890", "English", 1, null, "Auth", "Pub", "Cat");
        Assert.Contains("50 characters", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddBook("Valid", "12345", "English", 1, null, "Auth", "Pub", "Cat");
        Assert.Contains("13 digits", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddBook("Valid", "9780007207516", "English", 1, null, "Auth", "Pub", "Cat");
        Assert.Contains("already exists", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddBook("Valid", null, new string('L', 21), 1, null, "Auth", "Pub", "Cat");
        Assert.Contains("20 characters", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddBook("Valid", null, "English", 0, null, "Auth", "Pub", "Cat");
        Assert.Contains("at least 1", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddBook("Valid", null, "English", 1, null, new string('A', 31), "Pub", "Cat");
        Assert.Contains("30 characters", controller.TempData["ErrorMessage"]?.ToString());

        Assert.Equal(initialCount, scope.Context.Books.Count());
    }

    [Fact]
    public async Task AddBook_ValidInput_NormalizesIsbnReusesMetadataAndAvoidsShelfCollision()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        // Pre-occupy SH-0105-01 to verify collision avoidance when book 105 is created
        scope.Context.BookCopies.Add(new BookCopy
        {
            BookId = 101, ShelfLocation = "SH-0105-01", CopyCondition = "Good", Status = "Available"
        });
        await scope.Context.SaveChangesAsync();

        await controller.AddBook(
            "Domain-Driven Design",
            "978-0-321-12521-7",
            "English",
            1,
            "Tackling complexity in software.",
            "owen johnson", // case-insensitive reuse of Author 1
            "collins",      // case-insensitive reuse of Publisher 1
            "science");     // case-insensitive reuse of Category 2

        Assert.NotNull(controller.TempData["SuccessMessage"]);
        var book = scope.Context.Books.Single(b => b.Title == "Domain-Driven Design");
        Assert.Equal("9780321125217", book.Isbn);
        Assert.Equal(3, scope.Context.Authors.Count());
        Assert.Equal(3, scope.Context.Publishers.Count());
        Assert.Equal(3, scope.Context.Categories.Count());
        Assert.Contains(scope.Context.BookCopies, c => c.BookId == book.BookId && c.ShelfLocation != "SH-0105-01");
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task UpdateBook_SameAuthorPublisherCategory_DoesNotThrowCompositeKeyTrackingError()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        // Regression test: previously RemoveRange + Add of same (AuthorId, BookId) crashed EF Core
        await controller.UpdateBook(
            101,
            "A Field Guide to Trees (Rev)",
            "9780007207516",
            "English",
            2,
            "Updated description.",
            "Owen Johnson",
            "Collins",
            "Nature");

        Assert.NotNull(controller.TempData["SuccessMessage"]);
        var updated = scope.Context.Books.Find(101)!;
        Assert.Equal("A Field Guide to Trees (Rev)", updated.Title);
        Assert.Equal("Updated description.", updated.Description);
        Assert.Equal(2, updated.Edition);
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task DeleteBook_EnforcesActiveConstraintsAndDetachesHistoricalRecords()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        await controller.DeleteBook(9999);
        Assert.Equal("Book not found.", controller.TempData["ErrorMessage"]);

        // Book 101 has Borrowed copy 10482 + PENDING reservation 8001
        await controller.DeleteBook(101);
        Assert.Contains("currently borrowed or reserved", controller.TempData["ErrorMessage"]?.ToString());

        // Book 103 has Available copy 10601 with returned loan 5003 AND PENDING reservation 8002
        await controller.DeleteBook(103);
        Assert.Contains("currently borrowed or reserved", controller.TempData["ErrorMessage"]?.ToString());

        // Mark reservation 8002 CANCELLED and attach FulfilledCopyId to test historical FK detachment
        var res8002 = scope.Context.Reservations.Find(8002)!;
        res8002.Status = "CANCELLED";
        res8002.FulfilledCopyId = 10601;
        await scope.Context.SaveChangesAsync();

        await controller.DeleteBook(103);
        Assert.NotNull(controller.TempData["SuccessMessage"]);
        Assert.Null(scope.Context.Books.Find(103));
        Assert.Null(scope.Context.BookCopies.Find(10601));
        Assert.Null(scope.Context.Loans.Find(5003));
        Assert.Null(scope.Context.Reservations.Find(8002));
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task Copies_AddUpdateAndDelete_EnforceAllInvariants()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        // AddCopy validation
        await controller.AddCopy(9999, "STACK-X-01", "Good");
        Assert.Contains("not found", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddCopy(101, "   ", "Good");
        Assert.Contains("empty", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddCopy(101, "stack-a-01", "Good");
        Assert.Contains("already assigned", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddCopy(101, "STACK-Z-01", "Destroyed");
        Assert.Contains("Invalid copy condition", controller.TempData["ErrorMessage"]?.ToString());

        await controller.AddCopy(101, "STACK-Z-01", "Fair");
        Assert.NotNull(controller.TempData["SuccessMessage"]);

        // UpdateCopyCondition guards
        await controller.UpdateCopyCondition(99999, "Good", "Available");
        Assert.Contains("not found", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateCopyCondition(10481, "Bad", "Available");
        Assert.Contains("Invalid copy condition", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateCopyCondition(10481, "Good", "Lost");
        Assert.Contains("Invalid copy status", controller.TempData["ErrorMessage"]?.ToString());

        // Copy 10482 has active loan -> cannot mark Available
        await controller.UpdateCopyCondition(10482, "Good", "Available");
        Assert.Contains("while an active loan exists", controller.TempData["ErrorMessage"]?.ToString());

        // Copy 10481 has NO active loan -> cannot mark Borrowed
        await controller.UpdateCopyCondition(10481, "Good", "Borrowed");
        Assert.Contains("without an active loan record", controller.TempData["ErrorMessage"]?.ToString());

        // Copy 10502 has active hold -> cannot mark Available
        await controller.UpdateCopyCondition(10502, "Good", "Available");
        Assert.Contains("while an active hold exists", controller.TempData["ErrorMessage"]?.ToString());

        // Copy 10481 has NO active hold -> cannot mark Reserved
        await controller.UpdateCopyCondition(10481, "Good", "Reserved");
        Assert.Contains("without an active reservation hold", controller.TempData["ErrorMessage"]?.ToString());

        // Valid condition update
        await controller.UpdateCopyCondition(10481, "Fair", "Available");
        Assert.Equal("Fair", scope.Context.BookCopies.Find(10481)!.CopyCondition);

        // DeleteCopy guards & historical FK detach
        await controller.DeleteCopy(10482);
        Assert.Contains("currently borrowed", controller.TempData["ErrorMessage"]?.ToString());

        await controller.DeleteCopy(10502);
        Assert.Contains("currently reserved", controller.TempData["ErrorMessage"]?.ToString());

        // Historical cancelled reservation pointing to copy 10601 should be detached cleanly
        scope.Context.Reservations.Add(new Reservation
        {
            ReservationId = 8090, UserId = 1935, BookId = 103, FulfilledCopyId = 10601,
            ReservedAt = DateTime.Now.AddDays(-10), Status = "CANCELLED"
        });
        await scope.Context.SaveChangesAsync();

        await controller.DeleteCopy(10601);
        Assert.Null(scope.Context.BookCopies.Find(10601));
        Assert.Null(scope.Context.Reservations.Find(8090)!.FulfilledCopyId);
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task Metadata_CrudAndDeleteGuards_WorkForAuthorsPublishersCategories()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        // Pagination normalization
        Assert.IsType<ViewResult>(await controller.Metadata(0, -1, 99, 0));
        Assert.Equal(8, (int)controller.ViewBag.PageSize);

        // Author CRUD
        await controller.AddAuthor(null);
        Assert.Contains("empty", controller.TempData["ErrorMessage"]?.ToString());
        await controller.AddAuthor(new string('A', 31));
        Assert.Contains("30 characters", controller.TempData["ErrorMessage"]?.ToString());
        await controller.AddAuthor("owen johnson");
        Assert.Contains("already exists", controller.TempData["ErrorMessage"]?.ToString());
        await controller.DeleteAuthor(1);
        Assert.Contains("linked to", controller.TempData["ErrorMessage"]?.ToString());
        await controller.UpdateAuthor(99, "Nobody");
        Assert.Contains("not found", controller.TempData["ErrorMessage"]?.ToString());
        await controller.DeleteAuthor(3);
        Assert.Null(scope.Context.Authors.Find((short)3));
        await controller.AddAuthor("Martin Fowler");
        Assert.NotNull(controller.TempData["SuccessMessage"]);

        // Publisher CRUD
        await controller.AddPublisher(null);
        Assert.Contains("empty", controller.TempData["ErrorMessage"]?.ToString());
        await controller.AddPublisher("collins");
        Assert.Contains("already exists", controller.TempData["ErrorMessage"]?.ToString());
        await controller.DeletePublisher(1);
        Assert.Contains("linked to", controller.TempData["ErrorMessage"]?.ToString());
        await controller.DeletePublisher(3);
        Assert.Null(scope.Context.Publishers.Find((short)3));

        // Category CRUD
        await controller.AddCategory(null);
        Assert.Contains("empty", controller.TempData["ErrorMessage"]?.ToString());
        await controller.AddCategory("nature");
        Assert.Contains("already exists", controller.TempData["ErrorMessage"]?.ToString());
        await controller.DeleteCategory(1);
        Assert.Contains("linked to", controller.TempData["ErrorMessage"]?.ToString());
        await controller.DeleteCategory(3);
        Assert.Null(scope.Context.Categories.Find((short)3));

        DatabaseInvariantChecker.AssertValid(scope.Context);
    }
}
