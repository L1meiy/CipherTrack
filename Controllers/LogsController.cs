using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text;
using CipherTrack.Hubs;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    [Authorize]
    public class LogsController : Controller
    {
        private readonly AppDbContext _db;

        public LogsController(AppDbContext db)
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
            var isAdmin = User.FindFirst("IsAdmin")?.Value == "True";
            var orgCode = User.FindFirst("OrgCode")?.Value ?? "";

            var logsQuery = _db.Logs
                .Include(l => l.User)
                .AsQueryable();

            // Админ видит журнал открытой организации и свои личные действия, остальные — только свои.
            logsQuery = isAdmin && OrgId != 0
                ? logsQuery.Where(l => l.OrganizationId == OrgId || (l.OrganizationId == null && l.UserId == userId))
                : logsQuery.Where(l => l.UserId == userId);

            var logs = await logsQuery
                .OrderByDescending(l => l.CreatedAt)
                .Take(250)
                .ToListAsync();

            ViewBag.Logs = logs;
            ViewBag.TotalLogs = logs.Count;
            ViewBag.TodayLogs = logs.Count(l => l.CreatedAt.Date == DateTime.Today);
            ViewBag.AuthLogs = logs.Count(l => (l.Action ?? "").Contains("LOGIN") || (l.Action ?? "").Contains("LOGOUT"));
            ViewBag.ContentLogs = logs.Count(l => (l.Action ?? "").Contains("CHANNEL") || (l.Action ?? "").Contains("MSG") || (l.Action ?? "").Contains("FORM"));
            ViewBag.IsAdmin = isAdmin;
            ViewBag.UserName = NormalizeDisplayText(User.FindFirst("FullName")?.Value ?? "");
            ViewBag.UserRole = NormalizeDisplayText(User.FindFirst("Role")?.Value ?? "");
            ViewBag.OrgCode = orgCode;


            return View();
        }

        [HttpPost]
        public async Task<IActionResult> Clear()
        {
            var userId = GetUserId();
            var isAdmin = User.FindFirst("IsAdmin")?.Value == "True";
            if (!isAdmin)
                return Forbid();

            var removed = await _db.Logs
                .Where(l => OrgId == 0 ? l.UserId == userId : l.OrganizationId == OrgId)
                .ExecuteDeleteAsync();
            _db.Logs.Add(new Log { Action = "CLEAR_LOGS", Details = $"count={removed}", UserId = userId });
            await _db.SaveChangesAsync();

            return RedirectToAction("Index");
        }

        /// <summary>Открытая организация; 0 — её нет.</summary>
        private int OrgId => HttpContext.Items[OrgSwitch.ItemKey] as int? ?? 0;

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return claim != null ? int.Parse(claim.Value) : 0;
        }
    }
}
