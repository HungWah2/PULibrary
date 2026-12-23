using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PULibrary.Controllers;
using PULibrary.Services;
using PULibrary.Tests.TestHelpers;
using Xunit;

namespace PULibrary.Tests;

public class LocalizationTests
{
    private static readonly Regex PlaceholderRegex = new(@"\{\d+\}", RegexOptions.Compiled);

    private static HashSet<string> ExtractPlaceholders(string text) =>
        PlaceholderRegex.Matches(text).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void LocaleJsonFiles_ExistHaveExactKeyParityNoEmptyValuesAndMatchingPlaceholders()
    {
        var store = new LocaleStore(AppContext.BaseDirectory);
        var en = store.GetDictionary(LocaleStore.DefaultCulture);
        var zh = store.GetDictionary(LocaleStore.TraditionalChinese);

        Assert.NotEmpty(en);
        Assert.NotEmpty(zh);

        var missingInZh = en.Keys.Except(zh.Keys, StringComparer.Ordinal).ToList();
        var extraInZh = zh.Keys.Except(en.Keys, StringComparer.Ordinal).ToList();

        Assert.True(missingInZh.Count == 0, $"Keys missing in zh-TW.json: {string.Join(", ", missingInZh)}");
        Assert.True(extraInZh.Count == 0, $"Extra keys in zh-TW.json not in en.json: {string.Join(", ", extraInZh)}");

        foreach (var (key, enVal) in en)
        {
            Assert.False(string.IsNullOrWhiteSpace(enVal), $"Empty en.json value for '{key}'");
            string zhVal = zh[key];
            Assert.False(string.IsNullOrWhiteSpace(zhVal), $"Empty zh-TW.json value for '{key}'");

            var enPlaceholders = ExtractPlaceholders(enVal);
            var zhPlaceholders = ExtractPlaceholders(zhVal);
            Assert.True(
                enPlaceholders.SetEquals(zhPlaceholders),
                $"Placeholder mismatch for key '{key}': en=[{string.Join(",", enPlaceholders)}], zh-TW=[{string.Join(",", zhPlaceholders)}]");
        }
    }

    [Theory]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("en", "en")]
    [InlineData("en-US", "en")]
    [InlineData("fr", "en")]
    [InlineData("../secret", "en")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-tw", "zh-TW")]
    [InlineData("zh-Hant", "zh-TW")]
    [InlineData("zh-Hant-TW", "zh-TW")]
    [InlineData("zh", "zh-TW")]
    public void NormalizeCulture_MapsSafely(string? input, string expected)
    {
        Assert.Equal(expected, LocaleStore.NormalizeCulture(input));
    }

    [Fact]
    public void LocaleStore_MissingKey_ReturnsKeyWithoutThrowing()
    {
        var store = new LocaleStore(AppContext.BaseDirectory);
        Assert.Equal("Does.Not.Exist", store.GetString("zh-TW", "Does.Not.Exist"));
        Assert.Equal("Does.Not.Exist", store.GetString("en", "Does.Not.Exist"));
    }

    [Fact]
    public void LocaleService_TranslatesDomainEnumsInTraditionalChinese()
    {
        var store = new LocaleStore(AppContext.BaseDirectory);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = $"{LocaleStore.CookieName}=zh-TW";
        var accessor = new HttpContextAccessor { HttpContext = httpContext };
        var service = new LocaleService(store, accessor);

        Assert.True(service.IsTraditionalChinese);
        Assert.Equal("一般會員", service.TranslateRole("Member"));
        Assert.Equal("研究員", service.TranslateRole("Researcher"));
        Assert.Equal("館員", service.TranslateRole("Librarian"));
        Assert.Equal("管理員", service.TranslateRole("Admin"));
        Assert.Equal("可借閱", service.TranslateStatus("Available"));
        Assert.Equal("借出中", service.TranslateStatus("Borrowed"));
        Assert.Equal("已停權", service.TranslateStatus("Suspend"));
        Assert.Equal("等待配書", service.TranslateStatus("PENDING"));
        Assert.Equal("破損", service.TranslateCondition("Damaged"));
        Assert.Equal("英文", service.TranslateBookLanguage("English"));
        Assert.Equal("中文", service.TranslateBookLanguage("Chinese"));
        Assert.Equal("CustomRole", service.TranslateRole("CustomRole"));
        Assert.Equal(string.Empty, service.TranslateRole(null));
    }

    [Fact]
    public void LocaleController_Set_WritesCookieAndPreventsOpenRedirect()
    {
        var controller = ControllerTestHelper.AttachContext(new LocaleController());

        // Safe local returnUrl
        var localRes = controller.Set("zh-TW", "/Catalog/Detail/101?tab=1");
        var localRedirect = Assert.IsType<RedirectResult>(localRes);
        Assert.Equal("/Catalog/Detail/101?tab=1", localRedirect.Url);
        string setCookie = controller.Response.Headers.SetCookie.ToString();
        Assert.Contains("jy_locale=zh-TW", setCookie);

        // External open redirect blocked
        var controller2 = ControllerTestHelper.AttachContext(new LocaleController());
        var evilRes = controller2.Set("en", "https://evil.example/steal");
        var evilRedirect = Assert.IsType<RedirectToActionResult>(evilRes);
        Assert.Equal("Index", evilRedirect.ActionName);
        Assert.Equal("Catalog", evilRedirect.ControllerName);
        Assert.Contains("jy_locale=en", controller2.Response.Headers.SetCookie.ToString());
    }

    [Fact]
    public async Task HttpSwitchLanguage_RendersTraditionalChineseAcrossAllPagesAndPersistsAcrossSignOut()
    {
        using var factory = new LibraryWebAppFactory();
        var client = factory.CreateNoRedirectClient();

        // 1. Default English page contains switcher
        string enCatalog = await client.GetStringAsync("/Catalog");
        Assert.Contains("<html lang=\"en\">", enCatalog);
        Assert.Contains("Explore the library collection.", enCatalog);
        Assert.Contains("jy-lang-switcher", enCatalog);

        // 2. Switch to Traditional Chinese via POST /Locale/Set
        string token = LibraryWebAppFactory.ExtractAntiForgeryToken(enCatalog);
        var switchResp = await client.PostAsync("/Locale/Set", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["culture"] = "zh-TW",
            ["returnUrl"] = "/Catalog"
        }));
        Assert.Equal(HttpStatusCode.Redirect, switchResp.StatusCode);
        Assert.Equal("/Catalog", switchResp.Headers.Location?.ToString());

        // 3. Verify public & auth pages render in Traditional Chinese
        string zhCatalog = WebUtility.HtmlDecode(await client.GetStringAsync("/Catalog"));
        Assert.Contains("<html lang=\"zh-TW\">", zhCatalog);
        Assert.Contains("探索圖書館館藏。", zhCatalog);
        Assert.Contains("繁中", zhCatalog);
        Assert.Contains("name=\"culture\"\n                value=\"zh-TW\"\n                class=\"jy-lang-opt active\"", zhCatalog.Replace("\r\n", "\n"));

        string zhDetail = WebUtility.HtmlDecode(await client.GetStringAsync("/Catalog/Detail/101"));
        Assert.Contains("<html lang=\"zh-TW\">", zhDetail);
        Assert.Contains("預約此書", zhDetail);
        Assert.Contains("維修中", zhDetail);

        string zhSignIn = WebUtility.HtmlDecode(await client.GetStringAsync("/Account/SignIn"));
        Assert.Contains("<html lang=\"zh-TW\">", zhSignIn);
        Assert.Contains("歡迎回來。", zhSignIn);
        Assert.Contains("jy-auth-lang-bar", zhSignIn);

        // Verify localized controller validation error on failed sign-in
        string signInToken = LibraryWebAppFactory.ExtractAntiForgeryToken(zhSignIn);
        var failedLogin = await client.PostAsync("/Account/SignIn", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = signInToken,
            ["username"] = "dbrooks",
            ["password"] = "WrongPassword"
        }));
        string failedHtml = WebUtility.HtmlDecode(await failedLogin.Content.ReadAsStringAsync());
        Assert.Contains("無法登入。請檢查您的帳號與密碼後再試一次。", failedHtml);

        string zhRegister = WebUtility.HtmlDecode(await client.GetStringAsync("/Account/Register"));
        Assert.Contains("<html lang=\"zh-TW\">", zhRegister);
        Assert.Contains("加入靜宜圖書館", zhRegister);

        // 4. Sign in as Admin and verify all Admin pages + User Profile render 200 OK in zh-TW
        await client.GetAsync("/Account/QuickSwitch/1001");
        string[] authedPages =
        {
            "/User/Profile", "/Admin/Dashboard", "/Admin/Books", "/Admin/Copies",
            "/Admin/Loans", "/Admin/Circulation", "/Admin/Reservations",
            "/Admin/Users", "/Admin/Policies", "/Admin/Metadata"
        };
        foreach (var path in authedPages)
        {
            var resp = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            string html = await resp.Content.ReadAsStringAsync();
            Assert.Contains("<html lang=\"zh-TW\">", html);
        }

        string zhDash = WebUtility.HtmlDecode(await client.GetStringAsync("/Admin/Dashboard"));
        Assert.Contains("早安，Jamie。", zhDash);
        Assert.Contains("總覽儀表板", zhDash);

        // 5. Language cookie persists after SignOut
        string outToken = LibraryWebAppFactory.ExtractAntiForgeryToken(zhDash);
        await client.PostAsync("/Account/SignOut", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = outToken
        }));
        string postLogoutCatalog = await client.GetStringAsync("/Catalog");
        Assert.Contains("<html lang=\"zh-TW\">", postLogoutCatalog);

        // 6. Switch back to English
        string backToken = LibraryWebAppFactory.ExtractAntiForgeryToken(postLogoutCatalog);
        var backResp = await client.PostAsync("/Locale/Set", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = backToken,
            ["culture"] = "en",
            ["returnUrl"] = "/Catalog"
        }));
        Assert.Equal(HttpStatusCode.Redirect, backResp.StatusCode);
        string backCatalog = await client.GetStringAsync("/Catalog");
        Assert.Contains("<html lang=\"en\">", backCatalog);
        Assert.Contains("Explore the library collection.", backCatalog);
    }
}
