using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using PULibrary.Controllers;
using PULibrary.Data;
using PULibrary.Models;
using PULibrary.Services;
using Xunit;

namespace PULibrary.Tests.TestHelpers;

public sealed class TestDbScope : IDisposable
{
    private readonly SqliteConnection _connection;
    public LibraryDbContext Context { get; }

    public TestDbScope(bool seed = true)
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        EnableForeignKeys(_connection);

        var options = new DbContextOptionsBuilder<LibraryDbContext>()
            .UseSqlite(_connection)
            .Options;

        Context = new LibraryDbContext(options);
        Context.Database.EnsureCreated();

        if (seed)
        {
            SeedStandardData(Context);
        }
    }

    public static void EnableForeignKeys(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON;";
        cmd.ExecuteNonQuery();
    }

    public static void SeedStandardData(LibraryDbContext db)
    {
        // Roles
        db.Roles.AddRange(
            new Role { RoleId = 1, RoleName = "Member" },
            new Role { RoleId = 2, RoleName = "Researcher" },
            new Role { RoleId = 3, RoleName = "Librarian" },
            new Role { RoleId = 4, RoleName = "Admin" }
        );
        db.SaveChanges();

        // Policies
        db.Policies.AddRange(
            new Policy { PolicyId = 1, RoleId = 1, LoanDays = 14, MaxLoans = 2, MaxRenewals = 1 },
            new Policy { PolicyId = 2, RoleId = 2, LoanDays = 30, MaxLoans = 5, MaxRenewals = 2 },
            new Policy { PolicyId = 3, RoleId = 3, LoanDays = 60, MaxLoans = 10, MaxRenewals = 3 },
            new Policy { PolicyId = 4, RoleId = 4, LoanDays = 90, MaxLoans = 20, MaxRenewals = 5 }
        );
        db.SaveChanges();

        var baseTime = new DateTime(2026, 1, 1, 8, 0, 0);
        string passHash = PasswordHelper.HashPassword("TestPass123");

        // Users:
        // 1001: Active Admin (legacy username with space 'jamie lee', legacy seed hash)
        // 1002: Second Active Admin (BCrypt hash)
        // 1003: Active Librarian (BCrypt hash)
        // 1826: Active Researcher (BCrypt hash)
        // 1935: Active Member (BCrypt hash)
        // 1936: Active Member 2 (BCrypt hash)
        // 1999: Suspended Member (BCrypt hash)
        db.Users.AddRange(
            new User
            {
                UserId = 1001, Username = "jamie lee", PasswordHash = "AQAAAAIAAYagAAAAEStaffPass123Hash",
                Name = "Jamie Lee", Phone = "0912345678", Email = "jamie.lee@library.org",
                CreatedAt = baseTime, UpdatedAt = baseTime.AddHours(1), Status = "Active", RoleId = 4
            },
            new User
            {
                UserId = 1002, Username = "admin2", PasswordHash = passHash,
                Name = "Morgan Admin", Phone = "0912000002", Email = "morgan.admin@library.org",
                CreatedAt = baseTime, UpdatedAt = null, Status = "Active", RoleId = 4
            },
            new User
            {
                UserId = 1003, Username = "librarian1", PasswordHash = passHash,
                Name = "Taylor Lib", Phone = "0912000003", Email = "taylor.lib@library.org",
                CreatedAt = baseTime, UpdatedAt = null, Status = "Active", RoleId = 3
            },
            new User
            {
                UserId = 1826, Username = "dbrooks", PasswordHash = passHash,
                Name = "Daniel Brooks", Phone = "0945678901", Email = "daniel.brooks@univ.edu",
                CreatedAt = baseTime, UpdatedAt = null, Status = "Active", RoleId = 2
            },
            new User
            {
                UserId = 1935, Username = "nwilliams", PasswordHash = passHash,
                Name = "Nora Williams", Phone = "0956789012", Email = "nora.williams@univ.edu",
                CreatedAt = baseTime, UpdatedAt = null, Status = "Active", RoleId = 1
            },
            new User
            {
                UserId = 1936, Username = "pshah", PasswordHash = passHash,
                Name = "Priya Shah", Phone = "0923456789", Email = "priya.shah@univ.edu",
                CreatedAt = baseTime, UpdatedAt = null, Status = "Active", RoleId = 1
            },
            new User
            {
                UserId = 1999, Username = "suspended", PasswordHash = passHash,
                Name = "Sam Suspended", Phone = "0999888777", Email = "sam.suspended@univ.edu",
                CreatedAt = baseTime, UpdatedAt = null, Status = "Suspend", RoleId = 1
            }
        );
        db.SaveChanges();

        // Metadata
        db.Authors.AddRange(
            new Author { AuthorId = 1, AuthorName = "Owen Johnson" },
            new Author { AuthorId = 2, AuthorName = "Robin Wall Kimmerer" },
            new Author { AuthorId = 3, AuthorName = "Unlinked Author" }
        );
        db.Publishers.AddRange(
            new Publisher { PublisherId = 1, PublisherName = "Collins" },
            new Publisher { PublisherId = 2, PublisherName = "Milkweed Editions" },
            new Publisher { PublisherId = 3, PublisherName = "Unlinked Publisher" }
        );
        db.Categories.AddRange(
            new Category { CategoryId = 1, CategoryName = "Nature" },
            new Category { CategoryId = 2, CategoryName = "Science" },
            new Category { CategoryId = 3, CategoryName = "Unlinked Category" }
        );
        db.SaveChanges();

        // Books
        db.Books.AddRange(
            new Book
            {
                BookId = 101, Isbn = "9780007207516", Title = "A Field Guide to Trees",
                Language = "English", Edition = 1, PublishedDate = new DateTime(2004, 5, 1),
                Description = "A photographic guide to trees."
            },
            new Book
            {
                BookId = 102, Isbn = "9781571313560", Title = "Braiding Sweetgrass",
                Language = "English", Edition = 1, PublishedDate = new DateTime(2013, 10, 15),
                Description = "Indigenous wisdom and plants."
            },
            new Book
            {
                BookId = 103, Isbn = "9780132350884", Title = "Clean Code",
                Language = "English", Edition = 1, PublishedDate = new DateTime(2008, 8, 1),
                Description = "Agile software craftsmanship."
            },
            new Book
            {
                BookId = 104, Isbn = "9789573267123", Title = "Chinese Ecology",
                Language = "Chinese", Edition = 2, PublishedDate = new DateTime(2020, 1, 1),
                Description = "Chinese edition ecology."
            }
        );
        db.SaveChanges();

        // Join associations
        db.AssociateBookAuthors.AddRange(
            new AssociateBookAuthor { AuthorId = 1, BookId = 101 },
            new AssociateBookAuthor { AuthorId = 2, BookId = 102 }
        );
        db.AssociateBookPublishers.AddRange(
            new AssociateBookPublisher { PublisherId = 1, BookId = 101 },
            new AssociateBookPublisher { PublisherId = 2, BookId = 102 }
        );
        db.AssociateBookCategories.AddRange(
            new AssociateBookCategory { CategoryId = 1, BookId = 101 },
            new AssociateBookCategory { CategoryId = 2, BookId = 102 }
        );
        db.SaveChanges();

        // Physical Copies
        db.BookCopies.AddRange(
            new BookCopy { CopyId = 10481, BookId = 101, ShelfLocation = "STACK-A-01", CopyCondition = "Good", Status = "Available" },
            new BookCopy { CopyId = 10482, BookId = 101, ShelfLocation = "STACK-A-02", CopyCondition = "Good", Status = "Borrowed" },
            new BookCopy { CopyId = 10483, BookId = 101, ShelfLocation = "STACK-A-03", CopyCondition = "Damaged", Status = "Available" },
            new BookCopy { CopyId = 10501, BookId = 102, ShelfLocation = "STACK-B-01", CopyCondition = "Good", Status = "Borrowed" },
            new BookCopy { CopyId = 10502, BookId = 102, ShelfLocation = "STACK-B-02", CopyCondition = "Good", Status = "Reserved" },
            new BookCopy { CopyId = 10601, BookId = 103, ShelfLocation = "STACK-C-01", CopyCondition = "Good", Status = "Available" },
            new BookCopy { CopyId = 10701, BookId = 104, ShelfLocation = "STACK-D-01", CopyCondition = "Good", Status = "Available" },
            new BookCopy { CopyId = 10702, BookId = 104, ShelfLocation = "STACK-D-02", CopyCondition = "Fair", Status = "Available" }
        );
        db.SaveChanges();

        // Loans
        var now = DateTime.Now;
        db.Loans.AddRange(
            // Active future loan for Nora (1935)
            new Loan
            {
                LoanId = 5001, UserId = 1935, CopyId = 10482, RenewalCount = 0,
                BorrowedAt = now.AddDays(-3), DueAt = now.AddDays(11), ReturnedAt = null, ProcessedBy = 1001
            },
            // Overdue loan for Priya (1936)
            new Loan
            {
                LoanId = 5002, UserId = 1936, CopyId = 10501, RenewalCount = 0,
                BorrowedAt = now.AddDays(-20), DueAt = now.AddDays(-6), ReturnedAt = null, ProcessedBy = 1001
            },
            // Returned historical loan for Daniel (1826) on Copy 10601
            new Loan
            {
                LoanId = 5003, UserId = 1826, CopyId = 10601, RenewalCount = 1,
                BorrowedAt = now.AddDays(-40), DueAt = now.AddDays(-10), ReturnedAt = now.AddDays(-12), ProcessedBy = 1001
            }
        );
        db.SaveChanges();

        // Reservations
        db.Reservations.AddRange(
            // Legacy FULFILLED reservation whose copy 10502 is still Reserved awaiting pickup
            new Reservation
            {
                ReservationId = 7002, UserId = 1935, BookId = 102, FulfilledCopyId = 10502,
                ReservedAt = now.AddDays(-5), Status = "FULFILLED"
            },
            // Earlier PENDING reservation (should be FIFO first on Dashboard)
            new Reservation
            {
                ReservationId = 8001, UserId = 1826, BookId = 101, FulfilledCopyId = null,
                ReservedAt = now.AddDays(-3), Status = "PENDING"
            },
            // Later PENDING reservation
            new Reservation
            {
                ReservationId = 8002, UserId = 1936, BookId = 103, FulfilledCopyId = null,
                ReservedAt = now.AddDays(-1), Status = "PENDING"
            }
        );
        db.SaveChanges();
    }

    public void Dispose()
    {
        Context.Dispose();
        _connection.Dispose();
    }
}

public sealed class TestSession : ISession
{
    private readonly Dictionary<string, byte[]> _store = new(StringComparer.Ordinal);
    public bool IsAvailable => true;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public IEnumerable<string> Keys => _store.Keys;

    public void Clear() => _store.Clear();
    public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public void Remove(string key) => _store.Remove(key);
    public void Set(string key, byte[] value) => _store[key] = value;
    public bool TryGetValue(string key, out byte[] value) => _store.TryGetValue(key, out value!);
}

public sealed class TestTempDataProvider : ITempDataProvider
{
    private Dictionary<string, object> _data = new();
    public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>(_data);
    public void SaveTempData(HttpContext context, IDictionary<string, object> values) => _data = new Dictionary<string, object>(values);
}

public sealed class TestUrlHelper : IUrlHelper
{
    public ActionContext ActionContext { get; }

    public TestUrlHelper(ActionContext context) => ActionContext = context;

    public string? Action(UrlActionContext actionContext)
    {
        var controller = actionContext.Controller ?? ActionContext.RouteData.Values["controller"]?.ToString() ?? "";
        var action = actionContext.Action ?? ActionContext.RouteData.Values["action"]?.ToString() ?? "";
        return $"/{controller}/{action}";
    }

    public string? Content(string? contentPath) => contentPath;

    public bool IsLocalUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        if (url[0] == '/')
        {
            if (url.Length == 1) return true;
            return url[1] != '/' && url[1] != '\\';
        }
        if (url[0] == '~' && url.Length > 1 && url[1] == '/')
        {
            if (url.Length == 2) return true;
            return url[2] != '/' && url[2] != '\\';
        }
        return false;
    }

    public string? Link(string? routeName, object? values) => null;
    public string? RouteUrl(UrlRouteContext routeContext) => null;
}

public sealed class TestWebHostEnvironment : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "PULibrary";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public string EnvironmentName { get; set; } = "Development";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = AppContext.BaseDirectory;
}

public static class ControllerTestHelper
{
    public static T AttachContext<T>(T controller, string path = "/") where T : Controller
    {
        var httpContext = new DefaultHttpContext
        {
            Session = new TestSession(),
            User = new ClaimsPrincipal(new ClaimsIdentity())
        };
        httpContext.Request.Path = path;

        var routeData = new RouteData();
        routeData.Values["controller"] = typeof(T).Name.Replace("Controller", "");
        routeData.Values["action"] = "Index";

        var actionContext = new ActionContext(httpContext, routeData, new ControllerActionDescriptor(), new ModelStateDictionary());
        controller.ControllerContext = new ControllerContext(actionContext);
        controller.TempData = new TempDataDictionary(httpContext, new TestTempDataProvider());
        controller.Url = new TestUrlHelper(actionContext);
        return controller;
    }

    public static void SignInAs(Controller controller, int userId, string name, string roleName, int roleId)
    {
        controller.HttpContext.Session.SetInt32("UserId", userId);
        controller.HttpContext.Session.SetString("UserName", name);
        controller.HttpContext.Session.SetString("UserRole", roleName);
        controller.HttpContext.Session.SetInt32("RoleId", roleId);
    }

    public static ActionExecutingContext ExecuteFilter(Controller controller, string path = "/Admin/Dashboard", string queryString = "")
    {
        controller.HttpContext.Request.Path = path;
        controller.HttpContext.Request.QueryString = new QueryString(queryString);
        var execContext = new ActionExecutingContext(
            controller.ControllerContext,
            new List<IFilterMetadata>(),
            new Dictionary<string, object?>(),
            controller);
        controller.OnActionExecuting(execContext);
        return execContext;
    }
}

public static class DatabaseInvariantChecker
{
    private static readonly HashSet<string> ValidUserStatuses = new(StringComparer.Ordinal) { "Active", "Suspend" };
    private static readonly HashSet<string> ValidConditions = new(StringComparer.Ordinal) { "Good", "Fair", "Poor", "Damaged" };
    private static readonly HashSet<string> ValidCopyStatuses = new(StringComparer.Ordinal) { "Available", "Borrowed", "Reserved" };
    private static readonly HashSet<string> ValidResStatuses = new(StringComparer.Ordinal) { "PENDING", "READY", "FULFILLED", "CANCELLED", "REJECTED" };

    public static void AssertValid(LibraryDbContext db)
    {
        var users = db.Users.AsNoTracking().ToList();
        Assert.Equal(users.Count, users.Select(u => u.Username.ToLower()).Distinct().Count());
        Assert.Equal(users.Count, users.Select(u => u.Email.ToLower()).Distinct().Count());
        foreach (var u in users)
        {
            Assert.InRange(u.Username.Length, 1, 20);
            Assert.InRange(u.Name.Length, 1, 30);
            Assert.InRange(u.Email.Length, 1, 100);
            Assert.Equal(10, u.Phone.Length);
            Assert.True(u.Phone.All(char.IsDigit), $"Phone must be 10 digits: '{u.Phone}'");
            Assert.Contains(u.Status, ValidUserStatuses);
            if (u.UpdatedAt.HasValue)
            {
                Assert.True(u.UpdatedAt.Value > u.CreatedAt, "UpdatedAt must be > CreatedAt");
            }
        }

        foreach (var a in db.Authors.AsNoTracking().ToList())
            Assert.InRange(a.AuthorName.Length, 1, 30);

        foreach (var p in db.Publishers.AsNoTracking().ToList())
            Assert.InRange(p.PublisherName.Length, 1, 30);

        foreach (var c in db.Categories.AsNoTracking().ToList())
            Assert.InRange(c.CategoryName.Length, 1, 30);

        foreach (var b in db.Books.AsNoTracking().ToList())
        {
            Assert.InRange(b.Title.Length, 1, 50);
            Assert.InRange(b.Language.Length, 1, 20);
            Assert.True(b.Edition >= 1);
            if (b.Isbn != null)
            {
                Assert.Equal(13, b.Isbn.Trim().Length);
                Assert.True(b.Isbn.Trim().All(char.IsDigit));
            }
        }

        var copies = db.BookCopies.AsNoTracking().ToList();
        Assert.Equal(copies.Count, copies.Select(c => c.ShelfLocation.ToLower()).Distinct().Count());
        foreach (var c in copies)
        {
            Assert.InRange(c.ShelfLocation.Length, 1, 255);
            Assert.Contains(c.CopyCondition, ValidConditions);
            Assert.Contains(c.Status, ValidCopyStatuses);
        }

        var loans = db.Loans.AsNoTracking().ToList();
        foreach (var l in loans)
        {
            if (l.ReturnedAt.HasValue)
                Assert.True(l.ReturnedAt.Value >= l.BorrowedAt);
            Assert.True(l.DueAt >= l.BorrowedAt);
        }

        foreach (var r in db.Reservations.AsNoTracking().ToList())
        {
            Assert.Contains(r.Status, ValidResStatuses);
        }

        foreach (var pol in db.Policies.AsNoTracking().ToList())
        {
            Assert.InRange(pol.LoanDays, 1, 365);
            Assert.InRange(pol.MaxLoans, 1, 100);
            Assert.InRange(pol.MaxRenewals, 0, 50);
        }
    }
}

public class LibraryWebAppFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection;

    public LibraryWebAppFactory()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        TestDbScope.EnableForeignKeys(_connection);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        builder.ConfigureServices(services =>
        {
            var descriptors = services
                .Where(d => d.ServiceType == typeof(DbContextOptions<LibraryDbContext>)
                            || d.ServiceType == typeof(IDbContextOptionsConfiguration<LibraryDbContext>)
                            || d.ServiceType == typeof(LibraryDbContext))
                .ToList();

            foreach (var d in descriptors)
            {
                services.Remove(d);
            }

            services.AddDbContext<LibraryDbContext>(options =>
                options.UseSqlite(_connection));

            using var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
            db.Database.EnsureCreated();
            TestDbScope.SeedStandardData(db);
        });
    }

    public static string ExtractAntiForgeryToken(string html)
    {
        var match = Regex.Match(
            html,
            @"name=""__RequestVerificationToken""\s+type=""hidden""\s+value=""([^""]+)""",
            RegexOptions.IgnoreCase);

        if (!match.Success)
        {
            match = Regex.Match(
                html,
                @"type=""hidden""\s+name=""__RequestVerificationToken""\s+value=""([^""]+)""",
                RegexOptions.IgnoreCase);
        }

        Assert.True(match.Success, "Could not locate __RequestVerificationToken in HTML response.");
        return match.Groups[1].Value;
    }

    public HttpClient CreateNoRedirectClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection.Dispose();
        }
    }
}
