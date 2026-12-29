using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text;
using CipherTrack.Models;
using CipherTrack.Services;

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

            var org = !string.IsNullOrWhiteSpace(orgCode)
                ? await _db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.InviteCode == orgCode)
                : null;

            // Админ видит только участников своей организации (без организации — только себя).
            var usersQuery = org == null ? _db.Users.AsNoTracking().Where(u => u.Id == userId) : _db.Members(org.Id);
            var users = await usersQuery
                .OrderByDescending(u => u.CreatedAt)
                .ToListAsync();
            if (org != null) users.ForEach(u => u.OrgCode = org.InviteCode);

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
            ViewBag.LogsCount = org == null ? 0 : await _db.Logs.CountAsync(l => l.OrganizationId == org.Id);


            return View();
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return claim != null ? int.Parse(claim.Value) : 0;
        }
    }
}
