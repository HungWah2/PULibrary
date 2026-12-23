using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PULibrary.Controllers;
using PULibrary.Tests.TestHelpers;
using Xunit;

namespace PULibrary.Tests;

public class AdminSecurityAndUsersTests
{
    private static AdminController CreateController(TestDbScope scope) =>
        ControllerTestHelper.AttachContext(new AdminController(scope.Context));

    [Fact]
    public void OnActionExecuting_Unauthenticated_RedirectsToAccountSignInWithReturnUrl()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var ctx = ControllerTestHelper.ExecuteFilter(controller, "/Admin/Books", "?page=2");

        var redirect = Assert.IsType<RedirectToActionResult>(ctx.Result);
        Assert.Equal("SignIn", redirect.ActionName);
        Assert.Equal("Account", redirect.ControllerName);
        Assert.Equal("/Admin/Books?page=2", redirect.RouteValues?["returnUrl"]);
        Assert.NotNull(controller.TempData["ErrorMessage"]);
    }

    [Theory]
    [InlineData(1935, "Nora Williams", "Member", 1)]
    [InlineData(1826, "Daniel Brooks", "Researcher", 2)]
    public void OnActionExecuting_NonStaffRoles_RedirectedToCatalog(int userId, string name, string role, int roleId)
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, userId, name, role, roleId);

        var ctx = ControllerTestHelper.ExecuteFilter(controller, "/Admin/Dashboard");

        var redirect = Assert.IsType<RedirectToActionResult>(ctx.Result);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("Catalog", redirect.ControllerName);
    }

    [Theory]
    [InlineData(1003, "Taylor Lib", "Librarian", 3)]
    [InlineData(1001, "Jamie Lee", "Admin", 4)]
    public void OnActionExecuting_StaffRoles_Allowed(int userId, string name, string role, int roleId)
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, userId, name, role, roleId);

        var ctx = ControllerTestHelper.ExecuteFilter(controller, "/Admin/Dashboard");

        Assert.Null(ctx.Result);
    }

    [Fact]
    public async Task UpdateUser_MissingAndValidationErrors_RejectedCleanly()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1001, "Jamie Lee", "Admin", 4);

        await controller.UpdateUser(99999, "Ghost", "g@x.com", "0912345678", "Active", 1);
        Assert.Contains("not found", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateUser(1935, "   ", "nora.williams@univ.edu", "0956789012", "Active", 1);
        Assert.Contains("required", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateUser(1935, new string('N', 31), "nora.williams@univ.edu", "0956789012", "Active", 1);
        Assert.Contains("30 characters", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateUser(1935, "Nora", "not-email", "0956789012", "Active", 1);
        Assert.Contains("valid email", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateUser(1935, "Nora", "priya.shah@univ.edu", "0956789012", "Active", 1);
        Assert.Contains("already associated", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateUser(1935, "Nora", "nora.williams@univ.edu", "1234", "Active", 1);
        Assert.Contains("10 digits", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateUser(1935, "Nora", "nora.williams@univ.edu", "0956789012", "Banned", 1);
        Assert.Contains("Invalid account status", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdateUser(1935, "Nora", "nora.williams@univ.edu", "0956789012", "Active", 99);
        Assert.Contains("role does not exist", controller.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    public async Task UpdateUser_SelfLockoutAndLastAdminProtection_Blocked()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1001, "Jamie Lee", "Admin", 4);

        // Self-suspension blocked
        await controller.UpdateUser(1001, "Jamie Lee", "jamie.lee@library.org", "0912345678", "Suspend", 4);
        Assert.Contains("cannot suspend your own account", controller.TempData["ErrorMessage"]?.ToString());

        // Self-demotion below staff blocked
        await controller.UpdateUser(1001, "Jamie Lee", "jamie.lee@library.org", "0912345678", "Active", 1);
        Assert.Contains("cannot suspend your own account", controller.TempData["ErrorMessage"]?.ToString());

        // Demote second admin 1002 so 1001 becomes the last active Admin
        await controller.UpdateUser(1002, "Morgan Admin", "morgan.admin@library.org", "0912000002", "Active", 3);
        Assert.NotNull(controller.TempData["SuccessMessage"]);

        // Now Librarian 1003 tries to demote last active Admin 1001 -> blocked
        ControllerTestHelper.SignInAs(controller, 1003, "Taylor Lib", "Librarian", 3);
        await controller.UpdateUser(1001, "Jamie Lee", "jamie.lee@library.org", "0912345678", "Active", 3);
        Assert.Contains("last active Admin", controller.TempData["ErrorMessage"]?.ToString());
        Assert.Equal(4, scope.Context.Users.Find(1001)!.RoleId);
    }

    [Fact]
    public async Task UpdateUser_MapsSuspendedToSuspend_AndSyncsSessionWhenEditingSelf()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1001, "Jamie Lee", "Admin", 4);

        await controller.UpdateUser(1935, "Nora W", "nora.williams@univ.edu", "0956-789-012", "Suspended", 2);
        var nora = scope.Context.Users.Find(1935)!;
        Assert.Equal("Suspend", nora.Status);
        Assert.Equal(2, nora.RoleId);
        Assert.Equal("0956789012", nora.Phone);

        await controller.UpdateUser(1001, "Jamie Boss", "jamie.lee@library.org", "0912345678", "Active", 4);
        Assert.Equal("Jamie Boss", controller.HttpContext.Session.GetString("UserName"));
        Assert.Equal("Admin", controller.HttpContext.Session.GetString("UserRole"));
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task UpdatePolicy_ValidatesRangesAndMissingPolicy()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1001, "Jamie Lee", "Admin", 4);

        await controller.UpdatePolicy(99, 14, 3, 1);
        Assert.Contains("not found", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdatePolicy(1, 0, 3, 1);
        Assert.Contains("Loan days", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdatePolicy(1, 366, 3, 1);
        Assert.Contains("Loan days", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdatePolicy(1, 14, 0, 1);
        Assert.Contains("Max loans", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdatePolicy(1, 14, 101, 1);
        Assert.Contains("Max loans", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdatePolicy(1, 14, 3, -1);
        Assert.Contains("Max renewals", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdatePolicy(1, 14, 3, 51);
        Assert.Contains("Max renewals", controller.TempData["ErrorMessage"]?.ToString());

        await controller.UpdatePolicy(1, 21, 4, 2);
        var p = scope.Context.Policies.Find((short)1)!;
        Assert.Equal(21, p.LoanDays);
        Assert.Equal(4, p.MaxLoans);
        Assert.Equal(2, p.MaxRenewals);
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }
}
