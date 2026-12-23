using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;
using PULibrary.Services;

namespace PULibrary.Controllers;

public partial class AdminController : Controller
{
    private readonly LibraryDbContext _context;
    private readonly ILocaleService _locale;

    public AdminController(LibraryDbContext context, ILocaleService? locale = null)
    {
        _context = context;
        _locale = locale ?? LocaleService.DefaultEnglish;
    }

    private static readonly HashSet<string> ValidCopyConditions = new(StringComparer.Ordinal)
    {
        "Good", "Fair", "Poor", "Damaged"
    };

    private static readonly HashSet<string> ValidCopyStatuses = new(StringComparer.Ordinal)
    {
        "Available", "Borrowed", "Reserved"
    };

    public override void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
    {
        base.OnActionExecuting(context);
        int? userId = context.HttpContext.Session.GetInt32("UserId");
        int? roleId = context.HttpContext.Session.GetInt32("RoleId");

        if (!userId.HasValue || !roleId.HasValue)
        {
            var request = context.HttpContext.Request;
            string returnUrl = $"{request.Path}{request.QueryString}";
            TempData["ErrorMessage"] = _locale["Msg.Admin.SignInRequired"];
            context.Result = new RedirectToActionResult("SignIn", "Account", new { returnUrl });
            return;
        }

        if (roleId.Value < 3)
        {
            TempData["ErrorMessage"] = _locale["Msg.Admin.StaffOnly"];
            context.Result = new RedirectToActionResult("Index", "Catalog", null);
        }
    }

    private static int NormalizePageSize(int pageSize) => pageSize <= 0 ? 8 : Math.Min(pageSize, 100);

    private IActionResult RedirectToLocalOrDefault(string? returnUrl, string defaultAction)
    {
        if (!string.IsNullOrEmpty(returnUrl) && Url != null && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }
        return RedirectToAction(defaultAction);
    }

    private async Task<int?> ResolveSessionStaffUserIdAsync()
    {
        int? sessionUserId = HttpContext.Session.GetInt32("UserId");
        if (!sessionUserId.HasValue)
        {
            return null;
        }

        bool exists = await _context.Users.AnyAsync(u => u.UserId == sessionUserId.Value);
        return exists ? sessionUserId.Value : null;
    }
}
