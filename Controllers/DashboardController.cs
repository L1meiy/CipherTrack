using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    [Authorize]
    public class DashboardController : Controller
    {
        private readonly AppDbContext _db;
        public DashboardController(AppDbContext db) { _db = db; }

        private static string NormalizeDisplayText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "";

            if (!(value.Contains('Р') || value.Contains('С') || value.Contains('в') || value.Contains('р')))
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

            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null)
                return RedirectToAction("Login", "Auth");
            var orgCode = user.OrgCode;

            // Берём только суммы, а не транзакции целиком (SQLite не умеет суммировать decimal на стороне базы).
            var amounts = await _db.Transactions.AsNoTracking().Where(t => t.UserId == userId).Select(t => t.Amount).ToListAsync();
            var income  = amounts.Where(a => a > 0).Sum();
            var expense = amounts.Where(a => a < 0).Sum();

            Organization? org = null;
            if (!string.IsNullOrWhiteSpace(orgCode))
                org = await _db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.InviteCode == orgCode);

            ViewBag.Income      = income;
            ViewBag.Expense     = expense;
            ViewBag.Profit      = income + expense;
            ViewBag.TxCount     = amounts.Count;
            ViewBag.LogsCount   = user.IsAdmin && org != null
                ? await _db.Logs.CountAsync(l => l.OrganizationId == org.Id || (l.OrganizationId == null && l.UserId == userId))
                : await _db.Logs.CountAsync(l => l.UserId == userId);
            ViewBag.UsersCount  = org == null ? 1 : await _db.OrgMembers.CountAsync(m => m.OrganizationId == org.Id);
            ViewBag.UserName    = user.Name;
            ViewBag.UserRole    = string.IsNullOrWhiteSpace(user.Role) ? (user.IsAdmin ? "Администратор" : "Участник") : user.Role;
            ViewBag.IsAdmin     = user.IsAdmin;
            ViewBag.HasOrg      = org != null;
            ViewBag.OrgName     = org?.Name ?? "";
            ViewBag.OrgColor    = org?.Color ?? "#0078d4";
            ViewBag.InviteCode  = orgCode;

            if (org != null)
            {
                // Рабочие блоки из макета: мои задачи, встречи на сегодня, активные проекты.
                var today = CipherTrack.Services.UserTime.Now.Date;
                var myTasks = await _db.OrgTasks.AsNoTracking()
                    .Where(t => t.OrganizationId == org.Id && t.AssigneeId == userId && t.Status != "done")
                    .ToListAsync();
                ViewBag.MyTasksOpen = myTasks.Count;
                ViewBag.MyTasksToday = myTasks.Count(t => t.DueAt != null && t.DueAt.Value.Date <= today);
                ViewBag.MyTasks = myTasks
                    .OrderBy(t => t.DueAt == null).ThenBy(t => t.DueAt).ThenBy(t => t.SortOrder)
                    .Take(5).ToList();
                var meetings = await CalendarController.UpcomingAsync(_db, org.Id, 6);
                ViewBag.MeetingsToday = meetings.Where(m => m.StartsAt.Date == today).ToList();
                ViewBag.NextMeeting = meetings.FirstOrDefault();
                var cards = await ProjectsController.CardsAsync(_db, org);
                ViewBag.Projects = cards.Where(c => c.Total == 0 || c.Done < c.Total)
                    .OrderByDescending(c => c.LastActivity ?? c.Project.CreatedAt).Take(3).ToList();
            }

            return View();
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return claim != null ? int.Parse(claim.Value) : 0;
        }
    }
}
