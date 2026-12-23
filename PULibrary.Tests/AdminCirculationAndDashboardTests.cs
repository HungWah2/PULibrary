using Microsoft.AspNetCore.Mvc;
using PULibrary.Controllers;
using PULibrary.Models;
using PULibrary.Tests.TestHelpers;
using Xunit;

namespace PULibrary.Tests;

public class AdminCirculationAndDashboardTests
{
    private static AdminController CreateController(TestDbScope scope, int staffId = 1003, string staffName = "Taylor Lib", string role = "Librarian", int roleId = 3)
    {
        var controller = ControllerTestHelper.AttachContext(new AdminController(scope.Context));
        ControllerTestHelper.SignInAs(controller, staffId, staffName, role, roleId);
        return controller;
    }

    [Fact]
    public async Task Dashboard_EmptyDb_ReturnsSafeZeroViewModel()
    {
        using var scope = new TestDbScope(seed: false);
        var controller = CreateController(scope);

        var view = Assert.IsType<ViewResult>(await controller.Dashboard());
        var vm = Assert.IsType<AdminDashboardViewModel>(view.Model);

        Assert.Equal(0, vm.ActiveLoansCount);
        Assert.Equal(0, vm.OverdueLoansCount);
        Assert.Equal(0, vm.AvailableCopiesCount);
        Assert.Null(vm.PendingReservation);
        Assert.Null(vm.FulfilledReservation);
        Assert.Null(vm.CopyInRepair);
    }

    [Fact]
    public async Task Dashboard_PopulatedDb_UsesFifoPendingAndExcludesDamagedFromAvailable()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var view = Assert.IsType<ViewResult>(await controller.Dashboard());
        var vm = Assert.IsType<AdminDashboardViewModel>(view.Model);

        Assert.Equal(2, vm.ActiveLoansCount);
        Assert.Equal(1, vm.OverdueLoansCount);
        // Available copies: 10481 (Good), 10601 (Good), 10701 (Good), 10702 (Fair). Excludes 10483 (Damaged)!
        Assert.Equal(4, vm.AvailableCopiesCount);
        Assert.Equal(8, vm.TotalCopiesCount);
        Assert.NotNull(vm.PendingReservation);
        Assert.Equal(8001, vm.PendingReservation!.ReservationId); // FIFO earliest
        Assert.Equal(10481, vm.PendingReservation.SuggestedAvailableCopyId); // Good copy, NOT damaged 10483
        Assert.NotNull(vm.FulfilledReservation);
        Assert.Equal(7002, vm.FulfilledReservation!.ReservationId);
        Assert.NotNull(vm.CopyInRepair);
        Assert.Equal(10483, vm.CopyInRepair!.CopyId);
    }

    [Fact]
    public async Task LoansGet_SetsAllLoansCountAndClampsPagination()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var view = Assert.IsType<ViewResult>(await controller.Loans("overdue", page: 5, pageSize: 0));
        var loans = Assert.IsType<List<Loan>>(view.Model);

        Assert.Single(loans);
        Assert.Equal(3, (int)controller.ViewBag.AllLoansCount);
        Assert.Equal(1, (int)controller.ViewBag.CurrentPage);
        Assert.Equal(8, (int)controller.ViewBag.PageSize);
    }

    [Fact]
    public async Task IssueBook_EnforcesAllGuardsAndUsesSessionStaffId()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope, staffId: 1003);

        await controller.IssueBook(99999, 10601);
        Assert.Contains("not found or account is suspended", controller.TempData["ErrorMessage"]?.ToString());

        await controller.IssueBook(1999, 10601);
        Assert.Contains("not found or account is suspended", controller.TempData["ErrorMessage"]?.ToString());

        // Borrowed copy
        await controller.IssueBook(1826, 10482);
        Assert.Contains("not available", controller.TempData["ErrorMessage"]?.ToString());

        // Damaged copy (10483)
        await controller.IssueBook(1826, 10483);
        Assert.Contains("damaged", controller.TempData["ErrorMessage"]?.ToString());

        // MaxLoans enforcement for Nora (1935, Member maxLoans = 2, currently has 1 active loan 5001)
        await controller.IssueBook(1935, 10601);
        var created = scope.Context.Loans.Single(l => l.CopyId == 10601 && l.ReturnedAt == null);
        Assert.Equal(1003, created.ProcessedBy); // Session librarian, NOT hardcoded 1001!
        Assert.Equal("Borrowed", scope.Context.BookCopies.Find(10601)!.Status);

        // 3rd loan for Nora must be blocked
        await controller.IssueBook(1935, 10701);
        Assert.Contains("maximum borrowing limit", controller.TempData["ErrorMessage"]?.ToString());
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task ReturnLoan_BlocksDoubleReturnAndOpenRedirect()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        await controller.ReturnLoan(99999, null);
        Assert.Equal("Loan not found.", controller.TempData["ErrorMessage"]);

        // Already returned loan 5003 -> copy 10601 must not be modified
        var copy10601 = scope.Context.BookCopies.Find(10601)!;
        copy10601.Status = "Borrowed";
        await scope.Context.SaveChangesAsync();

        var doubleReturn = await controller.ReturnLoan(5003, "https://evil.example");
        Assert.IsType<RedirectToActionResult>(doubleReturn);
        Assert.Contains("already been returned", controller.TempData["ErrorMessage"]?.ToString());
        Assert.Equal("Borrowed", scope.Context.BookCopies.Find(10601)!.Status);

        // Valid return of active loan 5001 with malicious returnUrl blocked
        var result = await controller.ReturnLoan(5001, "//evil.example/x");
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Dashboard", redirect.ActionName);
        Assert.NotNull(scope.Context.Loans.Find(5001)!.ReturnedAt);
        Assert.Equal("Available", scope.Context.BookCopies.Find(10482)!.Status);
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task RenewLoan_EnforcesReturnedSuspendedMaxRenewalsAndSafeRedirect()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        await controller.RenewLoan(99999, null);
        Assert.Equal("Loan not found.", controller.TempData["ErrorMessage"]);

        await controller.RenewLoan(5003, "https://evil.example");
        Assert.Contains("already been returned", controller.TempData["ErrorMessage"]?.ToString());

        // Suspend Nora temporarily and try renewing 5001
        scope.Context.Users.Find(1935)!.Status = "Suspend";
        await scope.Context.SaveChangesAsync();
        await controller.RenewLoan(5001, null);
        Assert.Contains("suspended", controller.TempData["ErrorMessage"]?.ToString());

        // Reactivate Nora and renew
        scope.Context.Users.Find(1935)!.Status = "Active";
        await scope.Context.SaveChangesAsync();
        var okRedirect = Assert.IsType<RedirectToActionResult>(await controller.RenewLoan(5001, "https://evil.example"));
        Assert.Equal("Circulation", okRedirect.ActionName);
        Assert.Equal(1, scope.Context.Loans.Find(5001)!.RenewalCount);

        // 2nd renewal exceeds Member limit (1)
        await controller.RenewLoan(5001, null);
        Assert.Contains("Maximum renewals", controller.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    public async Task FulfillReservation_ValidatesStatusUserCopyBookAndDamagedCondition()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        await controller.FulfillReservation(99999, null, null);
        Assert.Equal("Reservation not found.", controller.TempData["ErrorMessage"]);

        // Non-pending reservation 7002
        await controller.FulfillReservation(7002, 10701, null);
        Assert.Contains("Only pending", controller.TempData["ErrorMessage"]?.ToString());

        // Wrong book copy (10601 belongs to book 103, reservation 8001 is for book 101)
        await controller.FulfillReservation(8001, 10601, null);
        Assert.Contains("not valid, available, or undamaged", controller.TempData["ErrorMessage"]?.ToString());

        // Damaged copy (10483 belongs to book 101)
        await controller.FulfillReservation(8001, 10483, null);
        Assert.Contains("not valid, available, or undamaged", controller.TempData["ErrorMessage"]?.ToString());

        // Borrowed copy (10482 belongs to book 101)
        await controller.FulfillReservation(8001, 10482, null);
        Assert.Contains("not valid, available, or undamaged", controller.TempData["ErrorMessage"]?.ToString());

        // Suspended reader
        scope.Context.Users.Find(1826)!.Status = "Suspend";
        await scope.Context.SaveChangesAsync();
        await controller.FulfillReservation(8001, 10481, null);
        Assert.Contains("suspended", controller.TempData["ErrorMessage"]?.ToString());

        // Valid fulfillment with open redirect blocked
        scope.Context.Users.Find(1826)!.Status = "Active";
        await scope.Context.SaveChangesAsync();
        var result = await controller.FulfillReservation(8001, null, "https://evil.example");
        Assert.Equal("Dashboard", Assert.IsType<RedirectToActionResult>(result).ActionName);
        Assert.Equal("READY", scope.Context.Reservations.Find(8001)!.Status);
        Assert.Equal(10481, scope.Context.Reservations.Find(8001)!.FulfilledCopyId);
        Assert.Equal("Reserved", scope.Context.BookCopies.Find(10481)!.Status);
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task CheckOutReservation_EnforcesSuspendedMaxLoansDamagedAndHappyPath()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope, staffId: 1003);

        await controller.CheckOutReservation(99999);
        Assert.Contains("not found", controller.TempData["ErrorMessage"]?.ToString());

        // Pending reservation 8001 has no copy
        await controller.CheckOutReservation(8001);
        Assert.Contains("not found", controller.TempData["ErrorMessage"]?.ToString());

        // Legacy FULFILLED+Reserved hold 7002 (Nora 1935, copy 10502): suspend Nora first
        scope.Context.Users.Find(1935)!.Status = "Suspend";
        await scope.Context.SaveChangesAsync();
        await controller.CheckOutReservation(7002);
        Assert.Contains("suspended", controller.TempData["ErrorMessage"]?.ToString());

        // Restore Nora, damage copy 10502
        scope.Context.Users.Find(1935)!.Status = "Active";
        scope.Context.BookCopies.Find(10502)!.CopyCondition = "Damaged";
        await scope.Context.SaveChangesAsync();
        await controller.CheckOutReservation(7002);
        Assert.Contains("damaged", controller.TempData["ErrorMessage"]?.ToString());

        // Fix condition, put Nora at maxLoans (2)
        scope.Context.BookCopies.Find(10502)!.CopyCondition = "Good";
        scope.Context.Loans.Add(new Loan
        {
            LoanId = 5088, UserId = 1935, CopyId = 10702, RenewalCount = 0,
            BorrowedAt = DateTime.Now, DueAt = DateTime.Now.AddDays(14), ProcessedBy = 1003
        });
        await scope.Context.SaveChangesAsync();
        await controller.CheckOutReservation(7002);
        Assert.Contains("maximum borrowing limit", controller.TempData["ErrorMessage"]?.ToString());

        // Return extra loan, now checkout succeeds
        scope.Context.Loans.Find(5088)!.ReturnedAt = DateTime.Now;
        await scope.Context.SaveChangesAsync();
        await controller.CheckOutReservation(7002);
        Assert.NotNull(controller.TempData["SuccessMessage"]);
        Assert.Equal("Borrowed", scope.Context.BookCopies.Find(10502)!.Status);
        var loan = scope.Context.Loans.Single(l => l.CopyId == 10502 && l.ReturnedAt == null);
        Assert.Equal(1003, loan.ProcessedBy);
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }
}
