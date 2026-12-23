using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PULibrary.Data;
using PULibrary.Models;
using PULibrary.Services;

namespace PULibrary.Controllers;

public partial class AccountController : Controller
{
    private readonly LibraryDbContext _context;
    private readonly IWebHostEnvironment _env;
    private readonly ILocaleService _locale;

    public AccountController(LibraryDbContext context, IWebHostEnvironment env, ILocaleService? locale = null)
    {
        _context = context;
        _env = env;
        _locale = locale ?? LocaleService.DefaultEnglish;
    }


    private async Task PopulateQuickUsersIfDevelopment()
    {
        if (_env.IsDevelopment())
        {
            ViewBag.QuickUsers = await _context.Users.Include(u => u.Role).ToListAsync();
        }
        else
        {
            ViewBag.QuickUsers = new List<User>();
        }
    }
}
