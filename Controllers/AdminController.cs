using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    [Authorize]
    public class AdminController : Controller
    {
        private readonly AppDbContext _db;

        public AdminController(AppDbContext db)
        {
            _db = db;
        }

        private static string NormalizeDisplayText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "";

            if (!(value.Contains('Р') || value.Contains('С') || value.Contains('І') || value.Contains('Ѓ')))
                return value;

            try
            {
                var bytes = Encoding.GetEncoding(1251).GetBytes(value);
                var fixedValue = Encoding.UTF8.GetString(bytes);
                return string.IsNullOrWhiteSpace(fixedValue) ? value : fixedValue;
            }
            catch
            {
                return value;
            }
        }

        public async Task<IActionResult> Index()
        {
            var userId = GetUserId();
            var orgCode = User.FindFirst("OrgCode")?.Value ?? "";
            var isAdmin = User.FindFirst("IsAdmin")?.Value == "True";

            if (!isAdmin)
                return Forbid();

            var usersQuery = _db.Users.AsQueryable();
            // Админ видит только участников своей организации (без организации — только себя).
            if (string.IsNullOrWhiteSpace(orgCode))
                usersQuery = usersQuery.Where(u => u.Id == userId);
            else
                usersQuery = usersQuery.Where(u => u.OrgCode == orgCode);

            var users = await usersQuery
                .OrderByDescending(u => u.CreatedAt)
                .ToListAsync();

            var org = !string.IsNullOrWhiteSpace(orgCode)
                ? await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == orgCode)
                : null;

            ViewBag.Users = users;
            ViewBag.TotalUsers = users.Count;
            ViewBag.TotalAdmins = users.Count(u => u.IsAdmin);
            ViewBag.WithOrganization = users.Count(u => !string.IsNullOrWhiteSpace(u.OrgCode));
            ViewBag.NewThisWeek = users.Count(u => u.CreatedAt >= DateTime.Now.AddDays(-7));
            ViewBag.OrgName = org?.Name ?? "";
            ViewBag.OrgCode = orgCode;
            ViewBag.UserName = NormalizeDisplayText(User.FindFirst("FullName")?.Value ?? "");
            ViewBag.UserRole = NormalizeDisplayText(User.FindFirst("Role")?.Value ?? "");
            ViewBag.IsAdmin = isAdmin;
            ViewBag.LogsCount = await _db.Logs.CountAsync(l => l.User != null && l.User.OrgCode == orgCode);


            return View();
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return claim != null ? int.Parse(claim.Value) : 0;
        }
    }
}
