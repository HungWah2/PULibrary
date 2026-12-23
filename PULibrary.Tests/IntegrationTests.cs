using System.Net;
using System.Text.RegularExpressions;
using PULibrary.Tests.TestHelpers;
using Xunit;

namespace PULibrary.Tests;

public class IntegrationTests
{
    public static IEnumerable<object[]> ProtectedPostEndpoints => new List<object[]>
    {
        new object[] { "/Account/SignIn" },
        new object[] { "/Account/Register" },
        new object[] { "/Account/SignOut" },
        new object[] { "/Locale/Set" },
        new object[] { "/Catalog/Reserve" },
        new object[] { "/User/Renew" },
        new object[] { "/User/CancelReservation" },
        new object[] { "/User/UpdateProfile" },
        new object[] { "/Admin/AddBook" },
        new object[] { "/Admin/UpdateBook" },
        new object[] { "/Admin/DeleteBook" },
        new object[] { "/Admin/AddCopy" },
        new object[] { "/Admin/DeleteCopy" },
        new object[] { "/Admin/UpdateCopyCondition" },
        new object[] { "/Admin/IssueBook" },
        new object[] { "/Admin/ReturnLoan" },
        new object[] { "/Admin/RenewLoan" },
        new object[] { "/Admin/FulfillReservation" },
        new object[] { "/Admin/CheckOutReservation" },
        new object[] { "/Admin/UpdateUser" },
        new object[] { "/Admin/UpdatePolicy" },
        new object[] { "/Admin/AddAuthor" },
        new object[] { "/Admin/UpdateAuthor" },
        new object[] { "/Admin/DeleteAuthor" },
        new object[] { "/Admin/AddPublisher" },
        new object[] { "/Admin/UpdatePublisher" },
        new object[] { "/Admin/DeletePublisher" },
        new object[] { "/Admin/AddCategory" },
        new object[] { "/Admin/UpdateCategory" },
        new object[] { "/Admin/DeleteCategory" },
    };

    [Theory]
    [MemberData(nameof(ProtectedPostEndpoints))]
    public async Task PostWithoutAntiForgeryToken_Returns400BadRequest(string path)
    {
        using var factory = new LibraryWebAppFactory();
        var client = factory.CreateNoRedirectClient();

        // Sign in as Admin via QuickSwitch (Dev mode) so Admin filter passes and CSRF filter runs
        var loginResp = await client.GetAsync("/Account/QuickSwitch/1001");
        Assert.Equal(HttpStatusCode.Redirect, loginResp.StatusCode);

        var resp = await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Theory]
    [InlineData("/Admin/Dashboard")]
    [InlineData("/Admin/Books")]
    [InlineData("/Admin/Copies")]
    [InlineData("/Admin/Loans")]
    [InlineData("/Admin/Circulation")]
    [InlineData("/Admin/Reservations")]
    [InlineData("/Admin/Users")]
    [InlineData("/Admin/Policies")]
    [InlineData("/Admin/Metadata")]
    [InlineData("/User/Profile")]
    public async Task UnauthenticatedAccess_RedirectsToSignIn(string path)
    {
        using var factory = new LibraryWebAppFactory();
        var client = factory.CreateNoRedirectClient();

        var resp = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Contains("/Account/SignIn", resp.Headers.Location?.ToString());
    }

    [Fact]
    public async Task GuestCatalog_DoesNotSpoofAdminIdentityInLayout()
    {
        using var factory = new LibraryWebAppFactory();
        var client = factory.CreateNoRedirectClient();

        var resp = await client.GetAsync("/Catalog");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        string html = await resp.Content.ReadAsStringAsync();

        Assert.Contains("Guest Reader", html);
        Assert.DoesNotContain("Jamie Lee", html);
        Assert.DoesNotContain("Librarian Workspace", html);
        Assert.DoesNotContain("Log out", html);
    }

    [Fact]
    public async Task MemberAccess_BlockedFromAdminAndOtherUsersProfile()
    {
        using var factory = new LibraryWebAppFactory();
        var client = factory.CreateNoRedirectClient();

        await client.GetAsync("/Account/QuickSwitch/1935");

        var adminResp = await client.GetAsync("/Admin/Dashboard");
        Assert.Equal(HttpStatusCode.Redirect, adminResp.StatusCode);
        string? adminRedirect = adminResp.Headers.Location?.ToString();
        Assert.True(adminRedirect == "/" || (adminRedirect != null && adminRedirect.Contains("/Catalog")), $"Unexpected redirect: {adminRedirect}");

        var idorResp = await client.GetAsync("/User/Profile/1001");
        Assert.Equal(HttpStatusCode.Redirect, idorResp.StatusCode);
        Assert.Contains("/User/Profile/1935", idorResp.Headers.Location?.ToString());
    }

    [Fact]
    public async Task AllAdminViewsRender200_AndHtmlRegressionsAreFixed()
    {
        using var factory = new LibraryWebAppFactory();
        var client = factory.CreateNoRedirectClient();
        await client.GetAsync("/Account/QuickSwitch/1001");

        string[] adminPaths =
        {
            "/Admin/Dashboard", "/Admin/Books", "/Admin/Copies", "/Admin/Loans",
            "/Admin/Circulation", "/Admin/Reservations", "/Admin/Users",
            "/Admin/Policies", "/Admin/Metadata"
        };

        foreach (var path in adminPaths)
        {
            var resp = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        // Policies HTML regression: no <form> directly inside <tr>, inputs use form="..."
        string policiesHtml = await client.GetStringAsync("/Admin/Policies");
        Assert.DoesNotMatch(new Regex(@"<tr[^>]*>\s*(?:<td[^>]*>.*?</td>\s*)*<form", RegexOptions.Singleline | RegexOptions.IgnoreCase), policiesHtml);
        Assert.Contains("form=\"policy-form-1\"", policiesHtml);

        // Books HTML regression: edit modal passes description (9th arg) and populates editBookDescription
        string booksHtml = await client.GetStringAsync("/Admin/Books");
        Assert.Contains("A photographic guide to trees.", booksHtml);
        Assert.Contains("document.getElementById('editBookDescription').value = description || '';", booksHtml);

        // Metadata regression: no duplicate alert blocks
        string metadataHtml = await client.GetStringAsync("/Admin/Metadata");
        Assert.DoesNotContain("jy-metadata-alert-success", metadataHtml);
        Assert.DoesNotContain("jy-metadata-alert-danger", metadataHtml);

        // Dashboard greeting uses dynamic name & damaged filter link
        string dashHtml = await client.GetStringAsync("/Admin/Dashboard");
        Assert.Contains("Good morning, Jamie.", dashHtml);
        Assert.Contains("condition=Damaged", dashHtml);

        // Detail page shows In Repair for damaged copy 10483
        string detailHtml = await client.GetStringAsync("/Catalog/Detail/101");
        Assert.Contains("In Repair", detailHtml);
    }

    [Fact]
    public async Task EndToEndLifecycle_RegisterReserveFulfillCheckoutRenewReturn_Succeeds()
    {
        using var factory = new LibraryWebAppFactory();
        var client = factory.CreateNoRedirectClient();

        // 1. Register new reader
        string regHtml = await client.GetStringAsync("/Account/Register");
        string regToken = LibraryWebAppFactory.ExtractAntiForgeryToken(regHtml);
        var regResp = await client.PostAsync("/Account/Register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = regToken,
            ["name"] = "Elena E2E",
            ["username"] = "elena_e2e",
            ["email"] = "elena.e2e@univ.edu",
            ["phone"] = "0988777666",
            ["password"] = "SecurePass9",
            ["confirmPassword"] = "SecurePass9"
        }));
        Assert.Equal(HttpStatusCode.Redirect, regResp.StatusCode);
        string? regLocation = regResp.Headers.Location?.ToString();
        Assert.True(regLocation == "/" || (regLocation != null && regLocation.Contains("/Catalog")), $"Unexpected redirect location: {regLocation}");

        // 2. Reserve book 104
        string detailHtml = await client.GetStringAsync("/Catalog/Detail/104");
        string detailToken = LibraryWebAppFactory.ExtractAntiForgeryToken(detailHtml);
        var reserveResp = await client.PostAsync("/Catalog/Reserve", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = detailToken,
            ["bookId"] = "104"
        }));
        Assert.Equal(HttpStatusCode.Redirect, reserveResp.StatusCode);

        // 3. Sign out
        string catalogHtml = await client.GetStringAsync("/Catalog");
        string outToken = LibraryWebAppFactory.ExtractAntiForgeryToken(catalogHtml);
        await client.PostAsync("/Account/SignOut", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = outToken
        }));

        // 4. Sign in as Admin (Jamie Lee, legacy hash)
        string signInHtml = await client.GetStringAsync("/Account/SignIn");
        string signInToken = LibraryWebAppFactory.ExtractAntiForgeryToken(signInHtml);
        var adminSignIn = await client.PostAsync("/Account/SignIn", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = signInToken,
            ["username"] = "jamie lee",
            ["password"] = "StaffPass123"
        }));
        Assert.Equal(HttpStatusCode.Redirect, adminSignIn.StatusCode);
        string? adminLocation = adminSignIn.Headers.Location?.ToString();
        Assert.True(adminLocation == "/Admin" || (adminLocation != null && adminLocation.Contains("/Admin/Dashboard")), $"Unexpected admin redirect: {adminLocation}");

        // 5. Find reservation ID on Reservations page & fulfill with copy 10701
        string resHtml = await client.GetStringAsync("/Admin/Reservations");
        Assert.Contains("Elena E2E", resHtml);
        string decodedResHtml = WebUtility.HtmlDecode(resHtml);
        var resIdMatch = Regex.Match(decodedResHtml, @"""reservationId"":(\d+),""copyId"":10701");
        Assert.True(resIdMatch.Success, "Could not locate newly created reservation ID on Reservations page.");
        string resId = resIdMatch.Groups[1].Value;
        string resToken = LibraryWebAppFactory.ExtractAntiForgeryToken(resHtml);

        var fulfillResp = await client.PostAsync("/Admin/FulfillReservation", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = resToken,
            ["reservationId"] = resId,
            ["copyId"] = "10701",
            ["returnUrl"] = "/Admin/Reservations"
        }));
        Assert.Equal(HttpStatusCode.Redirect, fulfillResp.StatusCode);

        // 6. Check out hold on Circulation page
        string circHtml = await client.GetStringAsync("/Admin/Circulation");
        Assert.Contains("Copy #10701", circHtml);
        string circToken = LibraryWebAppFactory.ExtractAntiForgeryToken(circHtml);
        var checkOutResp = await client.PostAsync("/Admin/CheckOutReservation", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = circToken,
            ["reservationId"] = resId
        }));
        Assert.Equal(HttpStatusCode.Redirect, checkOutResp.StatusCode);

        // 7. Find new loanId on Circulation page, renew, then return
        string circAfter = await client.GetStringAsync("/Admin/Circulation");
        string decodedCircAfter = WebUtility.HtmlDecode(circAfter);
        var loanMatch = Regex.Match(decodedCircAfter, @"Copy #10701 · Loan #(\d+)");
        Assert.True(loanMatch.Success, "Could not find checked-out loan for copy 10701.");
        string loanId = loanMatch.Groups[1].Value;
        string circToken2 = LibraryWebAppFactory.ExtractAntiForgeryToken(circAfter);

        var renewResp = await client.PostAsync("/Admin/RenewLoan", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = circToken2,
            ["loanId"] = loanId,
            ["returnUrl"] = "/Admin/Circulation"
        }));
        Assert.Equal(HttpStatusCode.Redirect, renewResp.StatusCode);

        var returnResp = await client.PostAsync("/Admin/ReturnLoan", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = circToken2,
            ["loanId"] = loanId,
            ["returnUrl"] = "/Admin/Circulation"
        }));
        Assert.Equal(HttpStatusCode.Redirect, returnResp.StatusCode);

        // Verify copy 10701 is back in Available list
        string circFinal = await client.GetStringAsync("/Admin/Circulation");
        Assert.Contains("#10701: Chinese Ecology", circFinal);

        // 8. Sign out
        string finalOutToken = LibraryWebAppFactory.ExtractAntiForgeryToken(circFinal);
        var finalOut = await client.PostAsync("/Account/SignOut", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = finalOutToken
        }));
        Assert.Equal(HttpStatusCode.Redirect, finalOut.StatusCode);
    }
}
