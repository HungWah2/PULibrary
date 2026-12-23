using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PULibrary.Controllers;
using PULibrary.Models;
using PULibrary.Services;
using PULibrary.Tests.TestHelpers;
using Xunit;

namespace PULibrary.Tests;

public class UserControllerTests
{
    private static UserController CreateController(TestDbScope scope) =>
        ControllerTestHelper.AttachContext(new UserController(scope.Context));

    [Fact]
    public async Task Profile_Unauthenticated_RedirectsToSignIn()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.Profile(1001);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("SignIn", redirect.ActionName);
        Assert.Equal("Account", redirect.ControllerName);
    }

    [Fact]
    public async Task Profile_MemberViewingAnotherUsersProfile_BlockedByIdor()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1935, "Nora Williams", "Member", 1);

        var result = await controller.Profile(1001);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Profile", redirect.ActionName);
        Assert.Equal(1935, redirect.RouteValues?["id"]);
        Assert.Contains("Access restricted", controller.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    public async Task Profile_StaffCanViewOtherProfile_AndMissingReturns404()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1003, "Taylor Lib", "Librarian", 3);

        var view = Assert.IsType<ViewResult>(await controller.Profile(1935));
        Assert.Equal(1935, Assert.IsType<User>(view.Model).UserId);
        Assert.IsType<NotFoundResult>(await controller.Profile(99999));
    }

    [Fact]
    public async Task Renew_UnauthenticatedAndIdor_AndStateGuards()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        // Unauthenticated
        var unauth = Assert.IsType<RedirectToActionResult>(await controller.Renew(5001));
        Assert.Equal("SignIn", unauth.ActionName);

        // IDOR: Priya (1936) tries to renew Nora's loan (5001)
        ControllerTestHelper.SignInAs(controller, 1936, "Priya Shah", "Member", 1);
        await controller.Renew(5001);
        Assert.Contains("Access restricted", controller.TempData["ErrorMessage"]?.ToString());

        // Missing loan
        await controller.Renew(99999);
        Assert.Equal("Loan not found.", controller.TempData["ErrorMessage"]);

        // Already returned loan (5003 belongs to 1826)
        ControllerTestHelper.SignInAs(controller, 1826, "Daniel Brooks", "Researcher", 2);
        await controller.Renew(5003);
        Assert.Contains("already been returned", controller.TempData["ErrorMessage"]?.ToString());

        // Valid renewal of loan 5001 (belongs to Nora 1935, Member maxRenewals=1, loanDays=14)
        var oldDue = scope.Context.Loans.Find(5001)!.DueAt;
        ControllerTestHelper.SignInAs(controller, 1935, "Nora Williams", "Member", 1);
        await controller.Renew(5001);
        var loanAfter = scope.Context.Loans.Find(5001)!;
        Assert.Equal(1, loanAfter.RenewalCount);
        Assert.Equal(oldDue.AddDays(14), loanAfter.DueAt);

        // Second renewal blocked by policy maxRenewals=1
        await controller.Renew(5001);
        Assert.Contains("Renewal limit of 1 reached", controller.TempData["ErrorMessage"]?.ToString());
        Assert.Equal(1, scope.Context.Loans.Find(5001)!.RenewalCount);
    }

    [Fact]
    public async Task Renew_SuspendedUser_Rejected()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        scope.Context.Loans.Add(new Loan
        {
            LoanId = 5099, UserId = 1999, CopyId = 10701, RenewalCount = 0,
            BorrowedAt = DateTime.Now.AddDays(-2), DueAt = DateTime.Now.AddDays(12)
        });
        await scope.Context.SaveChangesAsync();

        ControllerTestHelper.SignInAs(controller, 1999, "Sam Suspended", "Member", 1);
        await controller.Renew(5099);
        Assert.Contains("suspended", controller.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    public async Task CancelReservation_EnforcesOwnershipAndStateMachine()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        // Unauthenticated
        Assert.Equal("SignIn", Assert.IsType<RedirectToActionResult>(await controller.CancelReservation(8001)).ActionName);

        // IDOR: Nora (1935) tries to cancel Daniel's (1826) reservation 8001
        ControllerTestHelper.SignInAs(controller, 1935, "Nora Williams", "Member", 1);
        await controller.CancelReservation(8001);
        Assert.Contains("Access restricted", controller.TempData["ErrorMessage"]?.ToString());

        // Missing reservation
        await controller.CancelReservation(99999);
        Assert.Equal("Reservation not found.", controller.TempData["ErrorMessage"]);

        // FULFILLED reservation cannot be cancelled by reader (copy must stay untouched)
        var copy10702 = scope.Context.BookCopies.Find(10702)!;
        copy10702.Status = "Borrowed";
        scope.Context.Reservations.Add(new Reservation
        {
            ReservationId = 8050, UserId = 1935, BookId = 104, FulfilledCopyId = 10702,
            ReservedAt = DateTime.Now.AddDays(-2), Status = "FULFILLED"
        });
        await scope.Context.SaveChangesAsync();

        await controller.CancelReservation(8050);
        Assert.Contains("Only pending or ready-for-pickup", controller.TempData["ErrorMessage"]?.ToString());
        Assert.Equal("Borrowed", scope.Context.BookCopies.Find(10702)!.Status);
        Assert.Equal("FULFILLED", scope.Context.Reservations.Find(8050)!.Status);

        // READY reservation frees Reserved copy and clears FulfilledCopyId
        var copy10701 = scope.Context.BookCopies.Find(10701)!;
        copy10701.Status = "Reserved";
        scope.Context.Reservations.Add(new Reservation
        {
            ReservationId = 8051, UserId = 1935, BookId = 104, FulfilledCopyId = 10701,
            ReservedAt = DateTime.Now.AddDays(-1), Status = "READY"
        });
        await scope.Context.SaveChangesAsync();

        await controller.CancelReservation(8051);
        Assert.Equal("CANCELLED", scope.Context.Reservations.Find(8051)!.Status);
        Assert.Null(scope.Context.Reservations.Find(8051)!.FulfilledCopyId);
        Assert.Equal("Available", scope.Context.BookCopies.Find(10701)!.Status);

        // Re-cancelling CANCELLED is rejected
        await controller.CancelReservation(8051);
        Assert.Contains("Only pending or ready-for-pickup", controller.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    public async Task UpdateProfile_IdorBlocked_AndValidationGuardsEnforced()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        // Unauthenticated
        Assert.Equal("SignIn", Assert.IsType<RedirectToActionResult>(
            await controller.UpdateProfile(1001, "Hack", "hack", "h@x.com", "0912345678", null)).ActionName);

        // Member tries to hijack Admin 1001
        ControllerTestHelper.SignInAs(controller, 1935, "Nora Williams", "Member", 1);
        await controller.UpdateProfile(1001, "Hack", "hack", "h@x.com", "0912345678", null);
        Assert.Contains("Access restricted", controller.TempData["ErrorMessage"]?.ToString());
        Assert.Equal("Jamie Lee", scope.Context.Users.Find(1001)!.Name);

        // Overlong name
        await controller.UpdateProfile(1935, new string('A', 31), "nwilliams", "nora.williams@univ.edu", "0956789012", null);
        Assert.Contains("30 characters", controller.TempData["ErrorMessage"]?.ToString());

        // Invalid email
        await controller.UpdateProfile(1935, "Nora", "nwilliams", "bad-email", "0956789012", null);
        Assert.Contains("valid email", controller.TempData["ErrorMessage"]?.ToString());

        // Duplicate email
        await controller.UpdateProfile(1935, "Nora", "nwilliams", "priya.shah@univ.edu", "0956789012", null);
        Assert.Contains("already associated", controller.TempData["ErrorMessage"]?.ToString());

        // Short phone (must NOT zero-pad!)
        await controller.UpdateProfile(1935, "Nora", "nwilliams", "nora.williams@univ.edu", "12345", null);
        Assert.Contains("10 digits", controller.TempData["ErrorMessage"]?.ToString());
        Assert.Equal("0956789012", scope.Context.Users.Find(1935)!.Phone);

        // Invalid username characters
        await controller.UpdateProfile(1935, "Nora", "bad name!", "nora.williams@univ.edu", "0956789012", null);
        Assert.Contains("Username can only contain", controller.TempData["ErrorMessage"]?.ToString());

        // Duplicate username
        await controller.UpdateProfile(1935, "Nora", "dbrooks", "nora.williams@univ.edu", "0956789012", null);
        Assert.Contains("already taken", controller.TempData["ErrorMessage"]?.ToString());

        // Short password rejected instead of silently ignored
        await controller.UpdateProfile(1935, "Nora", "nwilliams", "nora.williams@univ.edu", "0956789012", "123");
        Assert.Contains("at least 6 characters", controller.TempData["ErrorMessage"]?.ToString());

        // >72 byte password rejected
        await controller.UpdateProfile(1935, "Nora", "nwilliams", "nora.williams@univ.edu", "0956789012", new string('p', 73));
        Assert.Contains("72 bytes", controller.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    public async Task UpdateProfile_LegacyAdminUsernamePreserved_AndValidUpdateRefreshesSession()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1001, "Jamie Lee", "Admin", 4);

        // Legacy username "jamie lee" contains a space; editing name/password without changing username must succeed
        await controller.UpdateProfile(1001, "Jamie Updated", "jamie lee", "jamie.lee@library.org", "0912345678", "NewStrongPass1");

        Assert.NotNull(controller.TempData["SuccessMessage"]);
        var updated = scope.Context.Users.Find(1001)!;
        Assert.Equal("Jamie Updated", updated.Name);
        Assert.Equal("jamie lee", updated.Username);
        Assert.Equal("Jamie Updated", controller.HttpContext.Session.GetString("UserName"));
        Assert.True(PasswordHelper.VerifyPassword("NewStrongPass1", updated.PasswordHash, out bool needsRehash));
        Assert.False(needsRehash);
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }
}
