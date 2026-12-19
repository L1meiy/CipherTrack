using System.Globalization;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public sealed class BudgetLine
    {
        public string Category { get; init; } = "";
        public decimal Limit { get; init; }
        public decimal Spent { get; init; }
        public bool HasLimit => Limit > 0;
        public int Percent => Limit <= 0 ? 0 : (int)Math.Round(Spent * 100m / Limit);
        public string State => !HasLimit ? "none" : Percent >= 100 ? "over" : Percent >= 80 ? "warn" : "ok";
    }

    public sealed class BudgetIndexModel
    {
        public DateTime Month { get; set; }
        public string Currency { get; set; } = "USD";
        public List<string> Currencies { get; set; } = new();
        public List<BudgetLine> Lines { get; set; } = new();
        public decimal TotalLimit => Lines.Sum(l => l.Limit);
        public decimal TotalSpent => Lines.Sum(l => l.Spent);
        public decimal SpentInLimited => Lines.Where(l => l.HasLimit).Sum(l => l.Spent);
        public decimal Left => TotalLimit - SpentInLimited;
        public int UsedPercent => TotalLimit <= 0 ? 0 : (int)Math.Round(SpentInLimited * 100m / TotalLimit);
        public decimal Income { get; set; }
        public bool CanManage { get; set; }
        public List<string> Categories { get; set; } = new();
        public bool IsCurrentMonth { get; set; }
        public int DaysLeft { get; set; }
    }

    /// <summary>
    /// «Бюджет компании»: месячные лимиты расходов кассы организации по категориям и сколько уже потрачено.
    /// Смотрят — с правом «Просматривать финансы», меняют лимиты — с правом «Управлять финансами».
    /// </summary>
    public class BudgetController : WorkspaceBase
    {
        public const int MaxLines = 40;

        public BudgetController(AppDbContext db) : base(db) { }
        protected override string Area => "Budget";
        protected override string HomeUrl => "/Budget/Index";

        private static bool CanView(WsCtx ctx) => ctx.Can("Просматривать финансы") || ctx.Can("Управлять финансами");

        public async Task<IActionResult> Index(string? m, string? cur)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();
            if (!CanView(ctx))
            {
                TempData["FinErr"] = "Бюджет компании видят роли с правом «Просматривать финансы».";
                return Redirect("/Finance/Index");
            }

            var now = UserTime.Now;
            var month = DateTime.TryParseExact(m, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var pm) ? pm : new DateTime(now.Year, now.Month, 1);
            var next = month.AddMonths(1);

            var budgets = await Db.OrgBudgets.AsNoTracking().Where(b => b.OrganizationId == ctx.Org.Id).ToListAsync();
            // Транзакции берём с запасом в сутки: границы месяца считаем по времени пользователя.
            var tx = await Db.OrgTransactions.AsNoTracking()
                .Where(t => t.OrganizationId == ctx.Org.Id && !t.IsVoided && t.CreatedAt >= month.AddDays(-1) && t.CreatedAt < next.AddDays(1))
                .Select(t => new { t.Amount, t.Category, t.Currency, t.CreatedAt })
                .ToListAsync();
            tx = tx.Where(t => { var l = t.CreatedAt.L(); return l >= month && l < next; }).ToList();

            var currency = FinanceController.OrgCurrencies.Contains((cur ?? "").ToUpperInvariant()) ? cur!.ToUpperInvariant()
                : budgets.GroupBy(b => b.Currency).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault()
                ?? tx.GroupBy(t => t.Currency).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault()
                ?? "USD";

            var spent = tx.Where(t => t.Currency == currency && t.Amount < 0)
                .GroupBy(t => FinanceAnalytics.Norm(t.Category))
                .ToDictionary(g => g.Key, g => -g.Sum(t => t.Amount));
            var limits = budgets.Where(b => b.Currency == currency).ToDictionary(b => FinanceAnalytics.Norm(b.Category), b => b.Limit);

            var lines = limits.Keys.Union(spent.Keys)
                .Select(k => new BudgetLine { Category = k, Limit = limits.TryGetValue(k, out var lim) ? lim : 0, Spent = spent.TryGetValue(k, out var s) ? s : 0 })
                .OrderByDescending(l => l.HasLimit).ThenByDescending(l => l.Spent).ThenBy(l => l.Category)
                .ToList();

            var isCurrent = month.Year == now.Year && month.Month == now.Month;
            return View(new BudgetIndexModel
            {
                Month = month,
                Currency = currency,
                Currencies = FinanceController.OrgCurrencies.ToList(),
                Lines = lines,
                Income = tx.Where(t => t.Currency == currency && t.Amount > 0).Sum(t => t.Amount),
                CanManage = ctx.Can("Управлять финансами"),
                Categories = FinanceController.OrgCategories.Where(c => c != "взносы" && c != "продажи")
                    .Concat(lines.Select(l => l.Category)).Distinct().ToList(),
                IsCurrentMonth = isCurrent,
                DaysLeft = isCurrent ? (next - now.Date).Days : 0,
            });
        }

        private static decimal? ParseLimit(string? raw)
        {
            var s = new string((raw ?? "").Where(c => !char.IsWhiteSpace(c) && c != '\u00a0').ToArray()).Replace(',', '.');
            if (s.Length == 0) return null;
            return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d > 0 && d < 1_000_000_000_000m
                ? Math.Round(d, 2) : null;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(string? currency, string[]? category, string[]? limit, string? m)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();
            var cur = (currency ?? "").ToUpperInvariant();
            var back = $"/Budget/Index?cur={cur}" + (string.IsNullOrEmpty(m) ? "" : "&m=" + Uri.EscapeDataString(m));
            if (!ctx.Can("Управлять финансами")) return Fail("Лимиты меняет роль с правом «Управлять финансами»", back);
            if (!FinanceController.OrgCurrencies.Contains(cur)) return Fail("Эта валюта недоступна в кассе организации", back);

            var cats = category ?? Array.Empty<string>();
            var lines = new List<OrgBudget>();
            for (var i = 0; i < cats.Length && i < 100; i++)
            {
                var name = FinanceAnalytics.Norm(cats[i]);
                var raw = limit != null && i < limit.Length ? limit[i] : "";
                if (string.IsNullOrWhiteSpace(cats[i]) && string.IsNullOrWhiteSpace(raw)) continue;
                if (string.IsNullOrWhiteSpace(cats[i])) return Fail("У каждого лимита должна быть категория", back);
                if (name.Length > 40) name = name[..40];
                if (string.IsNullOrWhiteSpace(raw)) continue; // пустой лимит — категорию просто не ограничиваем
                var value = ParseLimit(raw);
                if (value == null) return Fail($"Лимит для «{name}» должен быть числом больше нуля", back);
                if (lines.Any(l => l.Category == name)) continue;
                lines.Add(new OrgBudget { OrganizationId = ctx.Org.Id, Category = name, Limit = value.Value, Currency = cur });
            }
            if (lines.Count > MaxLines) return Fail($"Не больше {MaxLines} категорий с лимитом", back);

            await Db.OrgBudgets.Where(b => b.OrganizationId == ctx.Org.Id && b.Currency == cur).ExecuteDeleteAsync();
            Db.OrgBudgets.AddRange(lines);
            Log(ctx, "ORG_BUDGET", $"org={ctx.Org.Id} cur={cur} lines={lines.Count}");
            await Db.SaveChangesAsync();
            var n = lines.Count;
            var word = n % 10 == 1 && n % 100 != 11 ? "категория" : n % 10 is >= 2 and <= 4 && (n % 100 < 10 || n % 100 >= 20) ? "категории" : "категорий";
            return Done(n == 0 ? "Лимиты сняты" : $"Бюджет сохранён: {n} {word} с лимитом", back);
        }
    }
}
