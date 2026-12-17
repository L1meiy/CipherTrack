using System.Security.Claims;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public class AnalyticsViewModel
    {
        public AnReport Report { get; init; } = new();
        public bool CanFinance { get; init; }
        /// <summary>Печатная версия открывается сразу с окном печати (для сохранения в PDF).</summary>
        public bool AutoPrint { get; init; }
        public bool AiOn { get; init; }
    }

    /// <summary>
    /// Аналитика организации: активность участников, задачи, касса за неделю или месяц; выгрузка в Excel и PDF.
    /// Доступ — администратору и ролям с правом «Просматривать аналитику». Касса видна, только если есть права на финансы.
    /// </summary>
    [Authorize]
    public class AnalyticsController : Controller
    {
        public const string Permission = "Просматривать аналитику";
        private readonly AppDbContext _db;
        private readonly AiService _ai;

        public AnalyticsController(AppDbContext db, AiService ai) { _db = db; _ai = ai; }

        private sealed record Ctx(User Me, Organization Org, bool CanFinance);

        public async Task<IActionResult> Index(string? period)
        {
            var (ctx, deny) = await AccessAsync();
            if (ctx == null) return deny!;
            var report = await OrgAnalytics.BuildAsync(_db, ctx.Org, period ?? "week", ctx.CanFinance);
            return View(new AnalyticsViewModel { Report = report, CanFinance = ctx.CanFinance, AiOn = _ai.IsConfigured && ctx.Org.AiEnabled });
        }

        /// <summary>Печатная версия отчёта: в окне печати выберите «Сохранить как PDF».</summary>
        public async Task<IActionResult> Report(string? period, bool print = true)
        {
            var (ctx, deny) = await AccessAsync();
            if (ctx == null) return deny!;
            var report = await OrgAnalytics.BuildAsync(_db, ctx.Org, period ?? "week", ctx.CanFinance);
            _db.Logs.Add(new Log { Action = "ANALYTICS_PDF", Details = $"org={ctx.Org.Id} period={report.Period}", UserId = ctx.Me.Id });
            await _db.SaveChangesAsync();
            return View(new AnalyticsViewModel { Report = report, CanFinance = ctx.CanFinance, AutoPrint = print });
        }

        public async Task<IActionResult> Excel(string? period)
        {
            var (ctx, deny) = await AccessAsync();
            if (ctx == null) return deny!;
            var r = await OrgAnalytics.BuildAsync(_db, ctx.Org, period ?? "week", ctx.CanFinance);
            _db.Logs.Add(new Log { Action = "ANALYTICS_EXCEL", Details = $"org={ctx.Org.Id} period={r.Period}", UserId = ctx.Me.Id });
            await _db.SaveChangesAsync();

            var x = new XlsxWriter();
            var summary = new List<object?[]>
            {
                new object?[] { "Отчёт CipherTrack", r.OrgName },
                new object?[] { "Период", r.PeriodLabel },
                new object?[] { "Сформирован", r.GeneratedAt.ToString("dd.MM.yyyy HH:mm") },
                Array.Empty<object?>(),
                new object?[] { "Показатель", "За период", "Прошлый период" },
                new object?[] { "Активных участников", r.ActiveMembers, r.PrevActiveMembers },
                new object?[] { "Всего участников", r.MembersTotal },
                new object?[] { "Сообщений в каналах", r.Messages, r.PrevMessages },
                new object?[] { "Задач завершено", r.TasksDone, r.PrevTasksDone },
                new object?[] { "Задач создано", r.TasksCreated },
                new object?[] { "Открытых задач сейчас", r.TasksOpen },
                new object?[] { "Просрочено сейчас", r.TasksOverdue },
                new object?[] { "Сделано в срок", r.OnTimePercent == null ? (object)"—" : r.OnTimePercent.Value / 100.0 },
                new object?[] { "Ответов на формы", r.Responses },
            };
            if (r.HasFinance)
            {
                summary.Add(Array.Empty<object?>());
                summary.Add(new object?[] { $"Доходы, {r.Currency}", new XlsxWriter.Money(r.Income), new XlsxWriter.Money(r.PrevIncome) });
                summary.Add(new object?[] { $"Расходы, {r.Currency}", new XlsxWriter.Money(r.Expense), new XlsxWriter.Money(r.PrevExpense) });
                summary.Add(new object?[] { $"Итог, {r.Currency}", new XlsxWriter.Money(r.Balance), new XlsxWriter.Money(r.PrevIncome - r.PrevExpense) });
                foreach (var o in r.OtherCurrencies)
                    summary.Add(new object?[] { $"Доходы / расходы, {o.Currency}", new XlsxWriter.Money(o.Income), new XlsxWriter.Money(o.Expense) });
            }
            x.AddPairs("Сводка", summary, new[] { 30.0, 24.0, 18.0 });

            x.AddTable("Участники",
                new[] { "Участник", "Роль", "Сообщений", "Задач завершено", "Открытых задач", "Просрочено", "Ответов на формы", "Активных дней", "Последняя активность" },
                r.Members.Select(m => new object?[] { m.Name, m.Role, m.Messages, m.TasksDone, m.TasksOpen, m.Overdue, m.Responses, m.ActiveDays, m.LastActive }),
                new[] { 26.0, 18, 12, 16, 15, 12, 16, 14, 20 });

            var dayHeader = new List<string> { "Дата", "Активных участников", "Сообщений", "Задач создано", "Задач завершено", "Ответов на формы" };
            if (r.HasFinance) { dayHeader.Add($"Доходы, {r.Currency}"); dayHeader.Add($"Расходы, {r.Currency}"); }
            x.AddTable("По дням", dayHeader.ToArray(),
                r.Days.Select(d =>
                {
                    var row = new List<object?> { d.Date, d.ActiveMembers, d.Messages, d.TasksCreated, d.TasksDone, d.Responses };
                    if (r.HasFinance) { row.Add(new XlsxWriter.Money(d.Income)); row.Add(new XlsxWriter.Money(d.Expense)); }
                    return row.ToArray();
                }),
                new[] { 13.0, 20, 12, 14, 16, 16, 16, 16 });

            x.AddTable("Выполненные задачи",
                new[] { "Задача", "Исполнитель", "Проект", "Завершена", "Срок", "В срок" },
                r.DoneTasks.Select(t => new object?[] { t.Title, t.Assignee, t.Project, t.CompletedAt, t.DueAt?.Date, t.OnTime == null ? "—" : t.OnTime.Value ? "да" : "нет" }),
                new[] { 46.0, 22, 20, 18, 13, 9 });

            if (r.HasFinance)
                x.AddTable("Касса",
                    new[] { "Дата", "Сумма", "Валюта", "Категория", "Комментарий", "Автор" },
                    r.Transactions.Select(t => new object?[] { t.Date, new XlsxWriter.Money(t.Amount), t.Currency, t.Category, t.Comment, t.Author }),
                    new[] { 18.0, 14, 9, 18, 40, 22 });

            var file = $"ciphertrack-analytics-{r.Period}-{r.To:yyyy-MM-dd}.xlsx";
            return File(x.Build(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file);
        }

        private async Task<(Ctx? ctx, IActionResult? deny)> AccessAsync()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            if (claim == null || !int.TryParse(claim.Value, out var userId)) return (null, Redirect("/Auth/Login"));
            var me = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (me == null) return (null, Redirect("/Auth/Login"));
            var org = string.IsNullOrWhiteSpace(me.OrgCode) ? null
                : await _db.Organizations.AsNoTracking().Include(o => o.Roles).FirstOrDefaultAsync(o => o.InviteCode == me.OrgCode);
            if (org == null)
            {
                TempData["OrgsErr"] = "Аналитика считается по организации — сначала вступите в неё или создайте свою.";
                return (null, Redirect("/Orgs/Index"));
            }
            var perms = OrgMembership.PermissionsForUser(org.Roles, me.Role, me.RolesJson);
            var owner = org.OwnerId == me.Id;
            if (!me.IsAdmin && !owner && !OrgMembership.Has(perms, Permission))
            {
                TempData["DashFlash"] = "Аналитика доступна администратору и ролям с правом «Просматривать аналитику».";
                return (null, Redirect("/Dashboard/Index"));
            }
            var fin = me.IsAdmin || owner || OrgMembership.Has(perms, "Просматривать финансы") || OrgMembership.Has(perms, "Управлять финансами");
            return (new Ctx(me, org, fin), null);
        }

        public static async Task<bool> CanViewAsync(AppDbContext db, int userId)
        {
            var me = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.OrgCode, u.IsAdmin, u.Role, u.RolesJson }).FirstOrDefaultAsync();
            if (me == null || string.IsNullOrWhiteSpace(me.OrgCode)) return false;
            if (me.IsAdmin) return true;
            if (await db.Organizations.AnyAsync(o => o.InviteCode == me.OrgCode && o.OwnerId == userId)) return true;
            var roles = await db.OrgRoles.AsNoTracking().Where(r => r.Organization!.InviteCode == me.OrgCode).ToListAsync();
            return OrgMembership.Has(OrgMembership.PermissionsForUser(roles, me.Role, me.RolesJson), Permission);
        }
    }
}
