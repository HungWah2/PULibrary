using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PULibrary.Controllers;
using PULibrary.Services;
using PULibrary.Tests.TestHelpers;
using Xunit;

namespace PULibrary.Tests;

public class AccountControllerTests
{
    private static AccountController CreateController(TestDbScope scope, string env = "Development")
    {
        var hostEnv = new TestWebHostEnvironment { EnvironmentName = env };
        return ControllerTestHelper.AttachContext(new AccountController(scope.Context, hostEnv));
    }

    [Theory]
    [InlineData(null, "TestPass123")]
    [InlineData("", "TestPass123")]
    [InlineData("dbrooks", null)]
    [InlineData("dbrooks", "   ")]
    public async Task SignIn_NullOrEmptyCredentials_AddsModelError(string? username, string? password)
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.SignIn(username, password, null);

        Assert.IsType<ViewResult>(result);
        Assert.False(controller.ModelState.IsValid);
        Assert.Null(controller.HttpContext.Session.GetInt32("UserId"));
    }

    [Fact]
    public async Task SignIn_WrongPassword_ReturnsCleanErrorWithoutMojibake()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.SignIn("dbrooks", "WrongPassword", null);

        Assert.IsType<ViewResult>(result);
        var errors = controller.ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).ToList();
        Assert.NotEmpty(errors);
        Assert.All(errors, msg => Assert.DoesNotContain("â€", msg));
        Assert.Contains(errors, msg => msg.Contains("We couldn't sign you in."));
    }

    [Fact]
    public async Task SignIn_SuspendedUser_Rejected()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.SignIn("suspended", "TestPass123", null);

        Assert.IsType<ViewResult>(result);
        Assert.False(controller.ModelState.IsValid);
        Assert.Null(controller.HttpContext.Session.GetInt32("UserId"));
    }

    [Fact]
    public async Task SignIn_LegacyAdminSeed_UpgradesHashUpdatesTimestampAndRedirectsToAdmin()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.SignIn("  JAMIE LEE ", "StaffPass123", null);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Dashboard", redirect.ActionName);
        Assert.Equal("Admin", redirect.ControllerName);
        Assert.Equal(1001, controller.HttpContext.Session.GetInt32("UserId"));

        var updated = await scope.Context.Users.FindAsync(1001);
        Assert.NotNull(updated);
        Assert.StartsWith("$2", updated!.PasswordHash);
        Assert.True(updated.UpdatedAt > updated.CreatedAt);
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task SignIn_ExternalReturnUrl_IgnoredAndRedirectsByRole()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.SignIn("nwilliams", "TestPass123", "https://evil.example/phish");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("Catalog", redirect.ControllerName);
    }

    [Fact]
    public async Task SignIn_LocalReturnUrl_RedirectsSafely()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.SignIn("nwilliams", "TestPass123", "/Catalog/Detail/101");

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/Catalog/Detail/101", redirect.Url);
    }

    [Fact]
    public async Task Register_InvalidFields_ReturnsViewPreservingInputs()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.Register(
            name: new string('N', 31),
            username: "bad user!",
            email: "not-an-email",
            phone: "12345",
            password: "  ab  ",
            confirmPassword: "ab");

        Assert.IsType<ViewResult>(result);
        Assert.False(controller.ModelState.IsValid);
        Assert.True(controller.ModelState.ContainsKey("name"));
        Assert.True(controller.ModelState.ContainsKey("username"));
        Assert.True(controller.ModelState.ContainsKey("email"));
        Assert.True(controller.ModelState.ContainsKey("phone"));
        Assert.True(controller.ModelState.ContainsKey("password"));
        Assert.Equal("bad user!", (string)controller.ViewBag.Username);
        Assert.Equal("not-an-email", (string)controller.ViewBag.Email);
        Assert.Equal("12345", (string)controller.ViewBag.Phone);
    }

    [Fact]
    public async Task Register_DuplicateEmailOrUsername_CaseInsensitive_Rejected()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.Register(
            "Dup Reader", "DBROOKS", "NORA.WILLIAMS@UNIV.EDU", "0911222333", "StrongPass1", "StrongPass1");

        Assert.IsType<ViewResult>(result);
        Assert.True(controller.ModelState.ContainsKey("username"));
        Assert.True(controller.ModelState.ContainsKey("email"));
    }

    [Fact]
    public async Task Register_PasswordExceeds72Bytes_Rejected()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        string longPass = new('p', 73);

        var result = await controller.Register(
            "Long Pass User", "longpass", "long@univ.edu", "0911222333", longPass, longPass);

        Assert.IsType<ViewResult>(result);
        Assert.True(controller.ModelState.ContainsKey("password"));
    }

    [Fact]
    public async Task Register_MissingMemberRole_AddsModelErrorInsteadOfThrowing()
    {
        using var scope = new TestDbScope(seed: false);
        var controller = CreateController(scope);

        var result = await controller.Register(
            "No Role User", "noroleuser", "norole@univ.edu", "0911222333", "StrongPass1", "StrongPass1");

        Assert.IsType<ViewResult>(result);
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(scope.Context.Users);
    }

    [Fact]
    public async Task Register_ValidInput_NormalizesPhoneHashesPasswordAssignsMemberRoleAndSignsIn()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);

        var result = await controller.Register(
            "  Alice New  ", "  Alice_01 ", "alice.new@univ.edu", "0912-345-678", "StrongPass1", "StrongPass1");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("Catalog", redirect.ControllerName);

        var created = scope.Context.Users.Single(u => u.Username == "alice_01");
        Assert.Equal("Alice New", created.Name);
        Assert.Equal("0912345678", created.Phone);
        Assert.Equal(1, created.RoleId);
        Assert.Equal("Active", created.Status);
        Assert.True(PasswordHelper.VerifyPassword("StrongPass1", created.PasswordHash, out bool needsRehash));
        Assert.False(needsRehash);
        Assert.Equal(created.UserId, controller.HttpContext.Session.GetInt32("UserId"));
        DatabaseInvariantChecker.AssertValid(scope.Context);
    }

    [Fact]
    public async Task QuickSwitch_ProductionEnvironment_ReturnsNotFound()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope, env: "Production");

        var result = await controller.QuickSwitch(1001, null);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task QuickSwitch_MissingUser_ReturnsNotFoundAndDoesNotKeepOldSession()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope, env: "Development");

        var result = await controller.QuickSwitch(999999, null);

        Assert.IsType<NotFoundResult>(result);
        Assert.Null(controller.HttpContext.Session.GetInt32("UserId"));
    }

    [Fact]
    public async Task QuickSwitch_SuspendedUser_Blocked()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope, env: "Development");

        var result = await controller.QuickSwitch(1999, null);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("SignIn", redirect.ActionName);
        Assert.NotNull(controller.TempData["ErrorMessage"]);
        Assert.Null(controller.HttpContext.Session.GetInt32("UserId"));
    }

    [Fact]
    public async Task QuickSwitch_DevelopmentActiveUser_BlocksExternalReturnUrl()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope, env: "Development");

        var result = await controller.QuickSwitch(1002, "//evil.example/steal");

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Dashboard", redirect.ActionName);
        Assert.Equal("Admin", redirect.ControllerName);
        Assert.Equal(1002, controller.HttpContext.Session.GetInt32("UserId"));
    }

    [Fact]
    public void SignOutAndLogout_ClearSessionAndRedirectToSignIn()
    {
        using var scope = new TestDbScope();
        var controller = CreateController(scope);
        ControllerTestHelper.SignInAs(controller, 1001, "Jamie Lee", "Admin", 4);

        var signOutResult = Assert.IsType<RedirectToActionResult>(controller.SignOut());
        Assert.Equal("SignIn", signOutResult.ActionName);
        Assert.Null(controller.HttpContext.Session.GetInt32("UserId"));

        ControllerTestHelper.SignInAs(controller, 1001, "Jamie Lee", "Admin", 4);
        var logoutResult = Assert.IsType<RedirectToActionResult>(controller.Logout());
        Assert.Equal("SignIn", logoutResult.ActionName);
        Assert.Null(controller.HttpContext.Session.GetInt32("UserId"));
    }
}
