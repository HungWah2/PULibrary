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

    public override void OnActionExecuting(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context)
    {
        base.OnActionExecuting(context);
        int? roleId = context.HttpContext.Session.GetInt32("RoleId");
        if (roleId.HasValue && roleId.Value < 3)
        {
            context.Result = new RedirectToActionResult("Index", "Catalog", null);
            TempData["ErrorMessage"] = "Access restricted: The Librarian Workspace is reserved for staff members.";
        }
    }
}
