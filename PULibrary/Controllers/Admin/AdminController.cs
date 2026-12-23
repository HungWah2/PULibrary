using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;

namespace PULibrary.Controllers;

public partial class AdminController : Controller
{
    private readonly LibraryDbContext _context;

    public AdminController(LibraryDbContext context)
    {
        _context = context;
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
            TempData["ErrorMessage"] = "Please sign in with a staff account to access the Librarian Workspace.";
            context.Result = new RedirectToActionResult("SignIn", "Account", new { returnUrl });
            return;
        }

        if (roleId.Value < 3)
        {
            TempData["ErrorMessage"] = "Access restricted: The Librarian Workspace is reserved for staff members.";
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
