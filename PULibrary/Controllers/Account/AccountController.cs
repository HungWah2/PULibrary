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

    public AccountController(LibraryDbContext context, IWebHostEnvironment env)
    {
        _context = context;
        _env = env;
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
