using Microsoft.AspNetCore.Mvc;
using PULibrary.Controllers;
using PULibrary.Models;
using PULibrary.Tests.TestHelpers;
using Xunit;

namespace PULibrary.Tests;

public class CatalogControllerTests
{
    private static CatalogController CreateController(TestDbScope scope) =>
        ControllerTestHelper.AttachContext(new CatalogController(scope.Context));

    [Fact]
    public async Task Index_EmptyDatabase_ReturnsTotalPagesOne()
    {
        using var scope = new TestDbScope(seed: false);
        var controller = CreateController(scope);

        var result = await controller.Index(null, null, page: 1, pageSize: 8);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<List<Book>>(view.Model);
        Assert.Empty(model);
        Assert.Equal(1, (int)controller.ViewBag.TotalPages);
        Assert.Equal(1, (int)controller.ViewBag.CurrentPage);
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(-5, 8)]
    [InlineData(int.MinValue, 8)]
    [InlineData(500, 100)]
    public async Task Index_InvalidPageSize_IsNormalizedSafely(int requested, int expected)
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.Index(null, null, page: 1, pageSize: requested);

        Assert.IsType<ViewResult>(result);
        Assert.Equal(expected, (int)controller.ViewBag.PageSize);
    }

    [Fact]
    public async Task Index_SearchAndCategoryFilter_AndPageClamping()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var resultByAuthor = await controller.Index("kimmerer", null, page: -2, pageSize: 1);
        var viewAuthor = Assert.IsType<ViewResult>(resultByAuthor);
        var authorBooks = Assert.IsType<List<Book>>(viewAuthor.Model);
        Assert.Single(authorBooks);
        Assert.Equal(102, authorBooks[0].BookId);
        Assert.Equal(1, (int)controller.ViewBag.CurrentPage);

        var resultByIsbn = await controller.Index("9780132350884", null, page: 99, pageSize: 1);
        var viewIsbn = Assert.IsType<ViewResult>(resultByIsbn);
        var isbnBooks = Assert.IsType<List<Book>>(viewIsbn.Model);
        Assert.Single(isbnBooks);
        Assert.Equal(103, isbnBooks[0].BookId);
        Assert.Equal(1, (int)controller.ViewBag.CurrentPage);

        var resultByCat = await controller.Index(null, "Nature", page: 1, pageSize: 8);
        var viewCat = Assert.IsType<ViewResult>(resultByCat);
        var catBooks = Assert.IsType<List<Book>>(viewCat.Model);
        Assert.Single(catBooks);
        Assert.Equal(101, catBooks[0].BookId);
    }

    [Fact]
    public async Task Detail_MissingBook_ReturnsNotFound()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        Assert.IsType<NotFoundResult>(await controller.Detail(9999));
    }

    [Fact]
    public async Task Detail_AnonymousUser_DoesNotFallbackToAdminId()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.Detail(101);

        Assert.IsType<ViewResult>(result);
        Assert.Null(controller.ViewBag.CurrentUserId);
    }

    [Fact]
    public async Task Reserve_Unauthenticated_RedirectsToSignIn()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.Reserve(101);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("SignIn", redirect.ActionName);
        Assert.Equal("Account", redirect.ControllerName);
    }

    [Fact]
    public async Task Reserve_MissingBook_ReturnsNotFound()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1935, "Nora Williams", "Member", 1);

        Assert.IsType<NotFoundResult>(await controller.Reserve(9999));
    }

    [Fact]
    public async Task Reserve_SuspendedUser_Rejected()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1999, "Sam Suspended", "Member", 1);

        var result = await controller.Reserve(101);

        Assert.IsType<RedirectToActionResult>(result);
        Assert.NotNull(controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task Reserve_DuplicatePendingOrReady_Rejected()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        // 1826 already has PENDING reservation 8001 for book 101
        ControllerTestHelper.SignInAs(controller, 1826, "Daniel Brooks", "Researcher", 2);

        await controller.Reserve(101);
        Assert.Contains("already have an active hold", controller.TempData["ErrorMessage"]?.ToString());

        // Add READY reservation for book 103
        scope.Context.Reservations.Add(new Reservation
        {
            UserId = 1826, BookId = 103, FulfilledCopyId = 10601, ReservedAt = DateTime.Now, Status = "READY"
        });
        await scope.Context.SaveChangesAsync();

        await controller.Reserve(103);
        Assert.Contains("already have an active hold", controller.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    public async Task Reserve_ValidRequest_CreatesPendingReservation()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1935, "Nora Williams", "Member", 1);

        var result = await controller.Reserve(104);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Detail", redirect.ActionName);
        Assert.NotNull(controller.TempData["SuccessMessage"]);
        Assert.Contains(scope.Context.Reservations, r => r.UserId == 1935 && r.BookId == 104 && r.Status == "PENDING");
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }
}
