using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    [Authorize]
    public class FinanceController : Controller
    {
        private readonly AppDbContext _db;
        private readonly IHubContext<ChatHub> _hub;
        private readonly ILogger<FinanceController> _log;
        public FinanceController(AppDbContext db, IHubContext<ChatHub> hub, ILogger<FinanceController> log) { _db = db; _hub = hub; _log = log; }

        public const decimal MaxAmount = 1_000_000_000_000m;
        public const int MaxComment = 300;
        public const int MaxCategory = 40;
        public const int MaxGoalName = 40;
        public const string SavingsCategory = "накопления";

        public static readonly IReadOnlyList<string> PersonalCurrencies = new[] { "USD", "EUR", "RUB", "UAH", "KZT", "GBP", "BTC" };
        public static readonly IReadOnlyList<string> OrgCurrencies = new[] { "USD", "EUR", "RUB", "UAH", "KZT" };
        public static readonly IReadOnlyList<string> PersonalCategories = new[] { "зарплата", "покупки", "питание", "транспорт", "жильё", "развлечения", "здоровье", "другое" };
        public static readonly IReadOnlyList<string> OrgCategories = new[] { "взносы", "продажи", "зарплата", "закупки", "аренда", "транспорт", "налоги", "маркетинг", "другое" };

        // ===================== Страница =====================

        public async Task<IActionResult> Index(string? tab, string? filter, string? search, string? from, string? to,
                                               string? type, string? category, string? cur)
        {
            var userId = GetUserId();
            var settings = await LoadSettingsAsync(userId);
            var vm = new FinancePageVm
            {
                UserName = User.FindFirst("FullName")?.Value ?? "",
                Query = new FinanceQuery(filter, search, from, to, type, category),
                Flash = TempData["FinOk"] as string ?? "",
                FlashError = TempData["FinErr"] as string ?? "",
                FlashWarn = TempData["FinWarn"] as string ?? "",
                Settings = settings,
            };

            var ctx = await GetOrgContextAsync(userId);
            vm.IsAdmin = ctx?.IsAdmin == true;
            vm.HasOrg = ctx != null;
            vm.OrgName = ctx?.Org.Name ?? "";
            vm.Tab = tab == "org" && ctx != null ? "org" : "personal";
            if (!vm.Query.DatesValid) vm.FlashError = "Неверный период: укажите даты в формате ГГГГ-ММ-ДД.";
            var now = UserTime.Now;

            if (vm.Tab == "personal")
            {
                var all = await _db.Transactions.AsNoTracking().Where(t => t.UserId == userId).ToListAsync();
                vm.PersonalCategoriesUsed = PersonalCategories.Concat(all.Select(t => t.Category)).Where(c => !string.IsNullOrWhiteSpace(c))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c).ToList();
                vm.Personal = Apply(all, vm.Query, t => t.CreatedAt, t => t.Amount, t => t.Category, t => t.Comment)
                    .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).ToList();
                var periodActive = Apply(all, vm.Query.PeriodOnly(), t => t.CreatedAt, t => t.Amount, t => t.Category, t => t.Comment)
                    .Where(t => !t.IsStriked).ToList();
                vm.Totals = Totals(all.Where(t => !t.IsStriked), periodActive, t => t.Currency, t => t.Amount);

                var points = all.Where(t => !t.IsStriked).Select(t => new FinPoint(t.CreatedAt.L(), t.Amount, t.Category, t.Currency)).ToList();
                var periodPoints = periodActive.Select(t => new FinPoint(t.CreatedAt.L(), t.Amount, t.Category, t.Currency)).ToList();
                vm.Charts = FinanceAnalytics.Build(points, periodPoints, cur, settings.Currency, false, now, vm.PeriodLabel);
                vm.Budgets = FinanceAnalytics.Budgets(settings.Budgets, points, now);
                return View(vm);
            }

            // ----- вкладка организации -----
            vm.OrgCanView = ctx!.CanView;
            vm.OrgCanManage = ctx.CanManage;
            if (!ctx.CanView) return View(vm);

            var rows = await _db.OrgTransactions.AsNoTracking()
                .Where(t => t.OrganizationId == ctx.Org.Id)
                .Select(t => new OrgTxRow
                {
                    Id = t.Id, UserId = t.UserId, Author = t.User != null ? t.User.Name : "",
                    Amount = t.Amount, Category = t.Category, Comment = t.Comment, Currency = t.Currency,
                    IsVoided = t.IsVoided, CreatedAt = t.CreatedAt
                })
                .ToListAsync();

            vm.OrgCategoriesUsed = OrgCategories.Concat(rows.Select(r => r.Category))
                .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c).ToList();
            vm.OrgRows = Apply(rows, vm.Query, r => r.CreatedAt, r => r.Amount, r => r.Category, r => r.Comment)
                .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToList();

            var active = rows.Where(r => !r.IsVoided).ToList();
            var periodRows = Apply(active, vm.Query.PeriodOnly(), r => r.CreatedAt, r => r.Amount, r => r.Category, r => r.Comment).ToList();
            vm.Totals = Totals(active, periodRows, r => r.Currency, r => r.Amount);

            var orgPoints = active.Select(r => new FinPoint(r.CreatedAt.L(), r.Amount, r.Category, r.Currency)).ToList();
            var orgPeriod = periodRows.Select(r => new FinPoint(r.CreatedAt.L(), r.Amount, r.Category, r.Currency)).ToList();
            var orgCur = OrgCurrencies.Contains(settings.Currency) ? settings.Currency : "USD";
            vm.Charts = FinanceAnalytics.Build(orgPoints, orgPeriod, cur, orgCur, true, now, vm.PeriodLabel);

            var chartRows = periodRows.Where(r => r.Currency == vm.Charts.Currency).ToList();
            vm.MemberBars = chartRows.GroupBy(r => r.UserId)
                .Select(g => new MemberBar
                {
                    Name = string.IsNullOrWhiteSpace(g.First().Author) ? "Удалённый пользователь" : g.First().Author,
                    Income = g.Where(r => r.Amount > 0).Sum(r => r.Amount),
                    Expense = -g.Where(r => r.Amount < 0).Sum(r => r.Amount),
                    Count = g.Count(),
                })
                .OrderByDescending(m => m.Income + m.Expense).ToList();

            return View(vm);
        }

        // ===================== Быстрая запись одной строкой =====================

        /// <summary>Живой предпросмотр: что получится из строки «кофе 250».</summary>
        [HttpGet]
        public async Task<IActionResult> QuickPreview(string? text, string? tab)
        {
            var userId = GetUserId();
            bool org = tab == "org";
            var entry = await ParseQuickAsync(userId, text, org);
            return Json(new
            {
                ok = entry.Ok,
                error = entry.Error,
                amount = entry.Ok ? FinanceFormat.Money(entry.Amount) : "",
                income = entry.IsIncome,
                currency = entry.Currency,
                symbol = FinanceFormat.Symbol(entry.Currency),
                category = entry.Category,
                comment = entry.Comment,
                learned = entry.CategorySource == "history",
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Quick(string? text, string? tab, string? back, string? category)
        {
            var userId = GetUserId();
            bool org = tab == "org";
            var entry = await ParseQuickAsync(userId, text, org);
            if (!entry.Ok) return Fail(entry.Error, org ? "org" : "personal", back);
            // Человек мог поправить категорию в предпросмотре.
            if (!string.IsNullOrWhiteSpace(category)) entry.Category = PickCategory(category, null);
            var amount = entry.IsIncome ? entry.Amount : -entry.Amount;

            if (!org)
            {
                await AddPersonalAsync(userId, amount, entry.Comment, entry.Category, entry.Currency);
                TempData["FinOk"] = $"{(entry.IsIncome ? "Доход" : "Расход")} {FinanceFormat.Signed(amount)} {entry.Currency} · {entry.Category}";
                return Back("personal", back);
            }

            var ctx = await GetOrgContextAsync(userId);
            if (ctx == null || !ctx.CanManage) return Fail("Нет прав на управление финансами организации.", "org", back);
            if (!OrgCurrencies.Contains(entry.Currency)) return Fail("Эта валюта недоступна в кассе организации.", "org", back);
            await AddOrgAsync(ctx, userId, amount, entry.Comment, entry.Category, entry.Currency);
            TempData["FinOk"] = $"{(entry.IsIncome ? "Доход" : "Расход")} {FinanceFormat.Signed(amount)} {entry.Currency} записан в кассу";
            return Back("org", back);
        }

        private async Task<QuickEntry> ParseQuickAsync(int userId, string? text, bool org)
        {
            var settings = await LoadSettingsAsync(userId);
            List<(string, string)> past;
            if (org)
            {
                var code = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.OrgCode).FirstOrDefaultAsync() ?? "";
                past = (await _db.OrgTransactions.AsNoTracking()
                        .Where(t => t.Organization != null && t.Organization.InviteCode == code && code != "")
                        .OrderByDescending(t => t.Id).Take(400).Select(t => new { t.Comment, t.Category }).ToListAsync())
                    .Select(t => (t.Comment, t.Category)).ToList();
            }
            else
            {
                past = (await _db.Transactions.AsNoTracking().Where(t => t.UserId == userId)
                        .OrderByDescending(t => t.Id).Take(400).Select(t => new { t.Comment, t.Category }).ToListAsync())
                    .Select(t => (t.Comment, t.Category)).ToList();
            }
            var allowed = org ? OrgCurrencies : PersonalCurrencies;
            var defCur = allowed.Contains(settings.Currency) ? settings.Currency : "USD";
            return FinanceQuick.Parse(text, defCur, org, FinanceQuick.BuildHistory(past), allowed.ToList());
        }

        // ===================== Личные операции =====================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Add(string? amount, string? type, string? comment, string? category, string? categoryCustom, string? currency, string? back)
        {
            var userId = GetUserId();
            var value = ParseAmount(amount, type, allowSignedInput: true);
            if (value == null) return Fail("Сумма должна быть больше нуля и не больше 1 000 000 000 000.", "personal", back);

            var text = (comment ?? "").Trim();
            if (text.Length > MaxComment) return Fail($"Комментарий длиннее {MaxComment} символов.", "personal", back);

            var cat = PickCategory(category, categoryCustom);
            var cur = PersonalCurrencies.Contains((currency ?? "").ToUpperInvariant()) ? currency!.ToUpperInvariant() : "USD";

            await AddPersonalAsync(userId, value.Value, text, cat, cur);
            TempData["FinOk"] = "Операция добавлена";
            return Back("personal", back);
        }

        /// <summary>Записывает личную операцию и, если это расход, проверяет бюджет категории.</summary>
        private async Task AddPersonalAsync(int userId, decimal amount, string comment, string category, string currency)
        {
            _db.Transactions.Add(new Transaction { Amount = amount, Comment = comment, Category = category, Currency = currency, UserId = userId });
            _db.Logs.Add(new Log { Action = "ADD_TX", Details = $"amount={amount.ToString(CultureInfo.InvariantCulture)} {currency} category={category}", UserId = userId });
            await _db.SaveChangesAsync();
            if (amount < 0) await CheckBudgetAsync(userId, -amount, category, currency);
        }

        /// <summary>Предупреждение, когда эта трата перевела бюджет категории за 80% или 100%.</summary>
        private async Task CheckBudgetAsync(int userId, decimal spentNow, string category, string currency)
        {
            var settings = await LoadSettingsAsync(userId);
            if (!settings.NotifyBudget) return;
            var cat = FinanceAnalytics.Norm(category);
            var budget = settings.Budgets.FirstOrDefault(b => FinanceAnalytics.Norm(b.Category) == cat && b.Currency == currency && b.Limit > 0);
            if (budget == null) return;

            var now = UserTime.Now;
            var monthStart = new DateTime(now.Year, now.Month, 1);
            var since = DateTime.Now.AddDays(-32); // грубый отбор в базе, точный — по поясу пользователя
            var rows = await _db.Transactions.AsNoTracking()
                .Where(t => t.UserId == userId && !t.IsStriked && t.Amount < 0 && t.Currency == currency && t.CreatedAt >= since)
                .Select(t => new { t.Amount, t.Category, t.CreatedAt }).ToListAsync();
            var after = -rows.Where(r => FinanceAnalytics.Norm(r.Category) == cat && r.CreatedAt.L() >= monthStart).Sum(r => r.Amount);
            var before = after - spentNow;
            var limit = budget.Limit;
            string money(decimal v) => FinanceFormat.Money(v) + " " + currency;
            if (after >= limit && before < limit)
                TempData["FinWarn"] = $"Бюджет «{cat}» превышен: {money(after)} из {money(limit)}";
            else if (after >= limit * 0.8m && before < limit * 0.8m)
                TempData["FinWarn"] = $"Бюджет «{cat}» израсходован на {Math.Round(after / limit * 100)}%: осталось {money(limit - after)}";
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id, string? back)
        {
            var userId = GetUserId();
            var tx = await _db.Transactions.FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId);
            if (tx != null)
            {
                _db.Transactions.Remove(tx);
                _db.Logs.Add(new Log { Action = "DELETE_TX", Details = $"id={id}", UserId = userId });
                await _db.SaveChangesAsync();
                TempData["FinOk"] = "Операция удалена";
            }
            return Back("personal", back);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Strike(int id, string? back)
        {
            var userId = GetUserId();
            var tx = await _db.Transactions.FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId);
            if (tx != null)
            {
                tx.IsStriked = !tx.IsStriked;
                await _db.SaveChangesAsync();
            }
            return Back("personal", back);
        }

        public async Task<IActionResult> Export(string? filter, string? search, string? from, string? to, string? type, string? category)
        {
            var userId = GetUserId();
            var all = await _db.Transactions.AsNoTracking().Where(t => t.UserId == userId).ToListAsync();
            var q = new FinanceQuery(filter, search, from, to, type, category);
            var txs = Apply(all, q, t => t.CreatedAt, t => t.Amount, t => t.Category, t => t.Comment)
                .OrderByDescending(t => t.CreatedAt).ToList();

            var sb = new StringBuilder();
            CsvLine(sb, "ID", "Дата", "Сумма", "Валюта", "Категория", "Комментарий", "Зачёркнута");
            foreach (var t in txs)
                CsvLine(sb, t.Id, t.CreatedAt.L().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                    t.Amount, t.Currency, t.Category, t.Comment, t.IsStriked ? "да" : "нет");
            return CsvFile(sb, $"transactions-{DateTime.Now:yyyyMMdd}.csv");
        }

        // ===================== Настройки, бюджеты, копилки =====================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Settings(string? currency, bool notifyOrg, bool notifyBudget, string? bigThreshold,
                                                  string[]? budgetCategory, string[]? budgetLimit, string[]? budgetCurrency, string? back, string? tab)
        {
            var userId = GetUserId();
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return Unauthorized();
            var s = FinanceSettings.Parse(user.FinanceJson);
            var t = tab == "org" ? "org" : "personal";

            var c = (currency ?? "").Trim().ToUpperInvariant();
            s.Currency = PersonalCurrencies.Contains(c) ? c : "USD";
            s.NotifyOrg = notifyOrg;
            s.NotifyBudget = notifyBudget;
            if (string.IsNullOrWhiteSpace(bigThreshold)) s.BigThreshold = 0;
            else
            {
                var big = ParseAmount(bigThreshold, "income", allowSignedInput: false);
                if (big == null) return Fail("Порог крупной операции должен быть положительным числом.", t, back);
                s.BigThreshold = big.Value;
            }

            var budgets = new List<FinBudget>();
            var cats = budgetCategory ?? Array.Empty<string>();
            for (int i = 0; i < cats.Length && i < 100; i++)
            {
                var cat = FinanceAnalytics.Norm(PickCategory(cats[i], null));
                var rawLimit = budgetLimit != null && i < budgetLimit.Length ? budgetLimit[i] : "";
                if (string.IsNullOrWhiteSpace(cats[i]) && string.IsNullOrWhiteSpace(rawLimit)) continue;
                var limit = ParseAmount(rawLimit, "income", allowSignedInput: false);
                if (limit == null) return Fail($"Укажите лимит больше нуля для бюджета «{cat}».", t, back);
                var bc = (budgetCurrency != null && i < budgetCurrency.Length ? budgetCurrency[i] : s.Currency ?? "USD").Trim().ToUpperInvariant();
                if (!PersonalCurrencies.Contains(bc)) bc = s.Currency!;
                if (budgets.Any(b => b.Category == cat && b.Currency == bc)) continue;
                budgets.Add(new FinBudget { Category = cat, Limit = limit.Value, Currency = bc });
            }
            if (budgets.Count > FinanceSettings.MaxBudgets) return Fail($"Не больше {FinanceSettings.MaxBudgets} бюджетов.", t, back);
            s.Budgets = budgets;

            user.FinanceJson = s.ToJson();
            _db.Logs.Add(new Log { Action = "FIN_SETTINGS", Details = $"cur={s.Currency} budgets={budgets.Count} notifyOrg={notifyOrg} notifyBudget={notifyBudget}", UserId = userId });
            await _db.SaveChangesAsync();
            TempData["FinOk"] = "Настройки финансов сохранены";
            return Back(t, back);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GoalAdd(string? name, string? target, string? currency, string? back)
        {
            var userId = GetUserId();
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return Unauthorized();
            var s = FinanceSettings.Parse(user.FinanceJson);

            var n = (name ?? "").Trim();
            if (n.Length == 0) return Fail("Назовите копилку, например: «Отпуск».", "personal", back);
            if (n.Length > MaxGoalName) n = n[..MaxGoalName];
            var value = ParseAmount(target, "income", allowSignedInput: false);
            if (value == null) return Fail("Цель копилки должна быть больше нуля.", "personal", back);
            if (s.Goals.Count >= FinanceSettings.MaxGoals) return Fail($"Не больше {FinanceSettings.MaxGoals} копилок.", "personal", back);
            var c = (currency ?? "").Trim().ToUpperInvariant();
            if (!PersonalCurrencies.Contains(c)) c = s.Currency;

            s.Goals.Add(new FinGoal { Id = Guid.NewGuid().ToString("N")[..10], Name = n, Target = value.Value, Currency = c, CreatedAt = DateTime.Now });
            user.FinanceJson = s.ToJson();
            await _db.SaveChangesAsync();
            TempData["FinOk"] = $"Копилка «{n}» создана";
            return Back("personal", back);
        }

        /// <summary>Пополнить копилку или снять из неё. record — записать перевод как операцию (расход «накопления» / доход).</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GoalMove(string? id, string? amount, string? mode, bool record, string? back)
        {
            var userId = GetUserId();
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return Unauthorized();
            var s = FinanceSettings.Parse(user.FinanceJson);
            var goal = s.Goals.FirstOrDefault(g => g.Id == id);
            if (goal == null) return Fail("Копилка не найдена.", "personal", back);

            var value = ParseAmount(amount, "income", allowSignedInput: false);
            if (value == null) return Fail("Сумма должна быть больше нуля.", "personal", back);
            bool withdraw = mode == "withdraw";
            if (withdraw && value.Value > goal.Saved) return Fail($"В копилке только {FinanceFormat.Money(goal.Saved)} {goal.Currency}.", "personal", back);
            if (!withdraw && goal.Saved + value.Value > MaxAmount) return Fail("Слишком большая сумма.", "personal", back);

            goal.Saved += withdraw ? -value.Value : value.Value;
            user.FinanceJson = s.ToJson();
            if (record)
            {
                _db.Transactions.Add(new Transaction
                {
                    UserId = userId, Currency = goal.Currency, Category = SavingsCategory,
                    Amount = withdraw ? value.Value : -value.Value,
                    Comment = (withdraw ? "Из копилки «" : "В копилку «") + goal.Name + "»",
                });
            }
            await _db.SaveChangesAsync();
            bool reached = !withdraw && goal.Saved >= goal.Target && goal.Saved - value.Value < goal.Target;
            TempData["FinOk"] = reached ? $"Цель «{goal.Name}» достигнута!"
                : withdraw ? $"Снято {FinanceFormat.Money(value.Value)} {goal.Currency} из «{goal.Name}»"
                : $"«{goal.Name}»: +{FinanceFormat.Money(value.Value)} {goal.Currency}";
            return Back("personal", back);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GoalDelete(string? id, string? back)
        {
            var userId = GetUserId();
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return Unauthorized();
            var s = FinanceSettings.Parse(user.FinanceJson);
            var goal = s.Goals.FirstOrDefault(g => g.Id == id);
            if (goal != null)
            {
                s.Goals.Remove(goal);
                user.FinanceJson = s.ToJson();
                await _db.SaveChangesAsync();
                TempData["FinOk"] = $"Копилка «{goal.Name}» удалена";
            }
            return Back("personal", back);
        }

        // ===================== Касса организации =====================

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> OrgAdd(string? amount, string? type, string? comment, string? category, string? categoryCustom, string? currency, string? back)
        {
            var userId = GetUserId();
            var ctx = await GetOrgContextAsync(userId);
            if (ctx == null || !ctx.CanManage) return Fail("Нет прав на управление финансами организации.", "org", back);

            if (type != "income" && type != "expense") return Fail("Выберите тип операции.", "org", back);
            var value = ParseAmount(amount, type, allowSignedInput: false);
            if (value == null) return Fail("Сумма должна быть больше нуля и не больше 1 000 000 000 000.", "org", back);

            var text = (comment ?? "").Trim();
            if (text.Length > MaxComment) return Fail($"Комментарий длиннее {MaxComment} символов.", "org", back);

            var cur = (currency ?? "").Trim().ToUpperInvariant();
            if (!OrgCurrencies.Contains(cur)) return Fail("Недопустимая валюта.", "org", back);

            await AddOrgAsync(ctx, userId, value.Value, text, PickCategory(category, categoryCustom), cur);
            TempData["FinOk"] = type == "income" ? "Доход записан в кассу" : "Расход записан в кассу";
            return Back("org", back);
        }

        private async Task AddOrgAsync(OrgContext ctx, int userId, decimal amount, string comment, string category, string currency)
        {
            var tx = new OrgTransaction
            {
                OrganizationId = ctx.Org.Id, UserId = userId, Amount = amount,
                Category = category, Comment = comment, Currency = currency,
            };
            _db.OrgTransactions.Add(tx);
            await _db.SaveChangesAsync();
            _db.Logs.Add(new Log
            {
                Action = "ORG_TX_ADD",
                Details = $"org={ctx.Org.Id} id={tx.Id} amount={amount.ToString(CultureInfo.InvariantCulture)} {currency} category={category}",
                UserId = userId
            });
            await _db.SaveChangesAsync();
            await NotifyOrgAsync(ctx.Org, userId, amount, currency, category, comment);
        }

        /// <summary>Уведомление участникам, которые видят кассу и не отключили уведомления. Крупные операции — отдельной пометкой.</summary>
        private async Task NotifyOrgAsync(Organization org, int authorId, decimal amount, string currency, string category, string comment)
        {
            try
            {
                var members = await _db.Users.AsNoTracking()
                    .Where(u => u.OrgCode == org.InviteCode && u.Id != authorId && !u.IsBanned)
                    .Select(u => new { u.Id, u.IsAdmin, u.Role, u.RolesJson, u.FinanceJson }).ToListAsync();
                if (members.Count == 0) return;
                var author = await _db.Users.AsNoTracking().Where(u => u.Id == authorId).Select(u => u.Name).FirstOrDefaultAsync() ?? "";
                var abs = Math.Abs(amount);
                var text = $"{author}: {FinanceFormat.Signed(amount)} {currency} · {category}" + (comment.Length > 0 ? " — " + (comment.Length > 80 ? comment[..80] + "…" : comment) : "");

                var normal = new List<string>();
                var big = new List<string>();
                foreach (var m in members)
                {
                    var (canView, _) = Permissions(org, m.IsAdmin, m.Role, m.RolesJson);
                    if (!canView) continue;
                    var s = FinanceSettings.Parse(m.FinanceJson);
                    bool isBig = s.BigThreshold > 0 && abs >= s.BigThreshold;
                    if (!s.NotifyOrg && !isBig) continue; // крупные приходят, даже если обычные выключены
                    (isBig ? big : normal).Add(ChatHub.UserGroup(m.Id));
                }
                var url = "/Finance/Index?tab=org";
                var title = amount >= 0 ? "Касса: доход" : "Касса: расход";
                if (normal.Count > 0)
                    await _hub.Clients.Groups(normal).SendAsync("finance", new { title, text, url, big = false });
                if (big.Count > 0)
                    await _hub.Clients.Groups(big).SendAsync("finance", new { title = "Крупная операция в кассе", text, url, big = true });
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Finance notification failed");
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> OrgVoid(int id, string? back)
        {
            var userId = GetUserId();
            var ctx = await GetOrgContextAsync(userId);
            if (ctx == null || !ctx.CanManage) return Fail("Нет прав на управление финансами организации.", "org", back);

            var tx = await _db.OrgTransactions.FirstOrDefaultAsync(t => t.Id == id && t.OrganizationId == ctx.Org.Id);
            if (tx == null) return Fail("Операция не найдена.", "org", back);

            tx.IsVoided = !tx.IsVoided;
            _db.Logs.Add(new Log { Action = "ORG_TX_VOID", Details = $"org={ctx.Org.Id} id={id} voided={(tx.IsVoided ? "true" : "false")}", UserId = userId });
            await _db.SaveChangesAsync();
            TempData["FinOk"] = tx.IsVoided ? "Операция аннулирована" : "Операция восстановлена";
            return Back("org", back);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> OrgDelete(int id, string? back)
        {
            var userId = GetUserId();
            var ctx = await GetOrgContextAsync(userId);
            if (ctx == null || !ctx.CanManage) return Fail("Нет прав на управление финансами организации.", "org", back);

            var tx = await _db.OrgTransactions.FirstOrDefaultAsync(t => t.Id == id && t.OrganizationId == ctx.Org.Id);
            if (tx == null) return Fail("Операция не найдена.", "org", back);

            _db.OrgTransactions.Remove(tx);
            _db.Logs.Add(new Log
            {
                Action = "ORG_TX_DELETE",
                Details = $"org={ctx.Org.Id} id={id} amount={tx.Amount.ToString(CultureInfo.InvariantCulture)} {tx.Currency}",
                UserId = userId
            });
            await _db.SaveChangesAsync();
            TempData["FinOk"] = "Операция удалена";
            return Back("org", back);
        }

        public async Task<IActionResult> OrgExport(string? filter, string? search, string? from, string? to, string? type, string? category)
        {
            var ctx = await GetOrgContextAsync(GetUserId());
            if (ctx == null || !ctx.CanView) return Forbid();

            var rows = await _db.OrgTransactions.AsNoTracking()
                .Where(t => t.OrganizationId == ctx.Org.Id)
                .Select(t => new OrgTxRow
                {
                    Id = t.Id, UserId = t.UserId, Author = t.User != null ? t.User.Name : "",
                    Amount = t.Amount, Category = t.Category, Comment = t.Comment, Currency = t.Currency,
                    IsVoided = t.IsVoided, CreatedAt = t.CreatedAt
                })
                .ToListAsync();
            var q = new FinanceQuery(filter, search, from, to, type, category);
            var list = Apply(rows, q, r => r.CreatedAt, r => r.Amount, r => r.Category, r => r.Comment)
                .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToList();

            var sb = new StringBuilder();
            CsvLine(sb, "ID", "Дата", "Автор", "Тип", "Сумма", "Валюта", "Категория", "Комментарий", "Аннулирована");
            foreach (var r in list)
                CsvLine(sb, r.Id, r.CreatedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                    r.Author, r.Amount >= 0 ? "доход" : "расход", r.Amount, r.Currency, r.Category, r.Comment, r.IsVoided ? "да" : "нет");
            return CsvFile(sb, $"org-ledger-{DateTime.Now:yyyyMMdd}.csv");
        }

        // ===================== Вспомогательное =====================

        private sealed class OrgContext
        {
            public required Organization Org { get; init; }
            public bool IsAdmin { get; init; }
            public bool CanView { get; init; }
            public bool CanManage { get; init; }
        }

        /// <summary>Организация пользователя и его права на кассу — всегда из базы, не из cookie.</summary>
        private async Task<OrgContext?> GetOrgContextAsync(int userId)
        {
            var me = await _db.Users.AsNoTracking().Where(u => u.Id == userId)
                .Select(u => new { u.OrgCode, u.IsAdmin, u.Role, u.RolesJson }).FirstOrDefaultAsync();
            if (me == null || string.IsNullOrWhiteSpace(me.OrgCode)) return null;

            var org = await _db.Organizations.AsNoTracking().Include(o => o.Roles)
                .FirstOrDefaultAsync(o => o.InviteCode == me.OrgCode);
            if (org == null) return null;

            var (canView, canManage) = Permissions(org, me.IsAdmin, me.Role, me.RolesJson);
            return new OrgContext { Org = org, IsAdmin = me.IsAdmin, CanView = canView, CanManage = canManage };
        }

        /// <summary>Права участника на кассу по его ролям (org.Roles должны быть загружены).</summary>
        private static (bool canView, bool canManage) Permissions(Organization org, bool isAdmin, string? role, string? rolesJson)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(role)) names.Add(role);
            try
            {
                foreach (var n in JsonSerializer.Deserialize<List<string>>(rolesJson ?? "[]") ?? new List<string>())
                    if (!string.IsNullOrWhiteSpace(n)) names.Add(n);
            }
            catch (JsonException) { }

            var perms = new List<string>();
            var matched = org.Roles.Where(r => names.Contains(r.Name)).ToList();
            if (matched.Count == 0) perms.AddRange(OrgMembership.DefaultMemberPermissions);
            else foreach (var r in matched) perms.AddRange(OrgMembership.PermissionsFor(org.Roles, r.Name));

            bool canManage = isAdmin || OrgMembership.Has(perms, "Управлять финансами");
            bool canView = canManage || OrgMembership.Has(perms, "Просматривать финансы");
            return (canView, canManage);
        }

        private async Task<FinanceSettings> LoadSettingsAsync(int userId)
        {
            var json = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.FinanceJson).FirstOrDefaultAsync();
            return FinanceSettings.Parse(json);
        }

        private static IEnumerable<T> Apply<T>(IEnumerable<T> src, FinanceQuery q, Func<T, DateTime> date, Func<T, decimal> amount,
                                               Func<T, string> category, Func<T, string> comment)
        {
            var (start, end) = q.Range();
            if (start != null) src = src.Where(x => date(x) >= start.Value);
            if (end != null) src = src.Where(x => date(x) < end.Value);
            if (q.Type == "income") src = src.Where(x => amount(x) > 0);
            else if (q.Type == "expense") src = src.Where(x => amount(x) < 0);
            if (!string.IsNullOrEmpty(q.Category))
                src = src.Where(x => string.Equals((category(x) ?? "").Trim(), q.Category, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(q.Search))
                src = src.Where(x => (comment(x) ?? "").Contains(q.Search, StringComparison.CurrentCultureIgnoreCase)
                                  || (category(x) ?? "").Contains(q.Search, StringComparison.CurrentCultureIgnoreCase));
            return src;
        }

        private static List<CurrencyTotal> Totals<T>(IEnumerable<T> allActive, IEnumerable<T> periodActive, Func<T, string> currency, Func<T, decimal> amount)
        {
            var result = new Dictionary<string, CurrencyTotal>();
            CurrencyTotal Get(string c) => result.TryGetValue(c, out var t) ? t : result[c] = new CurrencyTotal { Currency = c };
            foreach (var x in allActive) Get(currency(x)).Balance += amount(x);
            foreach (var x in periodActive)
            {
                var t = Get(currency(x));
                var a = amount(x);
                if (a > 0) t.Income += a; else t.Expense -= a;
                t.Count++;
            }
            return result.Values.OrderByDescending(t => t.Count).ThenBy(t => t.Currency).ToList();
        }

        private static decimal? ParseAmount(string? raw, string? type, bool allowSignedInput)
        {
            var s = (raw ?? "").Trim().Replace(" ", "").Replace(" ", "").Replace(',', '.');
            if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v))
                return null;
            if (!allowSignedInput && v < 0) return null;
            var abs = Math.Round(Math.Abs(v), 2, MidpointRounding.AwayFromZero);
            if (abs <= 0 || abs > MaxAmount) return null;
            return type switch
            {
                "income" => abs,
                "expense" => -abs,
                _ => v < 0 ? -abs : abs,
            };
        }

        private static string PickCategory(string? category, string? custom)
        {
            var c = category == "__custom" || string.IsNullOrWhiteSpace(category) ? custom : category;
            c = (c ?? "").Trim().ToLowerInvariant();
            if (c.Length == 0) c = "другое";
            if (c.Length > MaxCategory) c = c[..MaxCategory];
            return c;
        }

        private IActionResult Fail(string message, string tab, string? back)
        {
            TempData["FinErr"] = message;
            return Back(tab, back);
        }

        /// <summary>Возврат на страницу с теми же фильтрами. back — только строка запроса, без схемы и хоста.</summary>
        private IActionResult Back(string tab, string? back)
        {
            if (!string.IsNullOrEmpty(back) && back.StartsWith('?') && back.Length < 600 && !back.Contains('\\'))
            {
                var url = "/Finance/Index" + back;
                if (Url.IsLocalUrl(url)) return LocalRedirect(url);
            }
            return LocalRedirect(tab == "org" ? "/Finance/Index?tab=org" : "/Finance/Index");
        }


        /// <summary>Безопасная ячейка CSV: кавычки удваиваются, формулы (= + - @) обезвреживаются апострофом.</summary>
        public static string CsvCell(string? value)
        {
            var s = (value ?? "").Replace("\r", " ").Replace("\n", " ");
            if (s.Length > 0 && (s[0] == '=' || s[0] == '+' || s[0] == '-' || s[0] == '@' || s[0] == '\t'))
                s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>Строка CSV. Числа (decimal, int) пишутся как есть, весь текст — через CsvCell.</summary>
        private static void CsvLine(StringBuilder sb, params object?[] cells)
        {
            sb.Append(string.Join(";", cells.Select(c => c switch
            {
                decimal d => d.ToString("0.00", CultureInfo.InvariantCulture),
                int i => i.ToString(CultureInfo.InvariantCulture),
                _ => CsvCell(c as string),
            })));
            sb.Append("\r\n");
        }

        private FileContentResult CsvFile(StringBuilder sb, string name)
        {
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return File(bytes, "text/csv; charset=utf-8", name);
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return claim != null && int.TryParse(claim.Value, out var id) ? id : 0;
        }
    }

    // ===================== Модели страницы =====================

    public sealed class FinanceQuery
    {
        public string Filter { get; }
        public string Search { get; }
        public string From { get; }
        public string To { get; }
        public string Type { get; }
        public string Category { get; }
        public bool DatesValid { get; } = true;
        private readonly DateTime? _from, _to;

        public FinanceQuery(string? filter, string? search, string? from, string? to, string? type, string? category)
        {
            Filter = filter is "today" or "week" or "month" or "custom" ? filter : "all";
            Search = (search ?? "").Trim();
            if (Search.Length > 100) Search = Search[..100];
            Type = type is "income" or "expense" ? type : "all";
            Category = (category ?? "").Trim();
            if (Category.Length > FinanceController.MaxCategory) Category = Category[..FinanceController.MaxCategory];
            From = (from ?? "").Trim();
            To = (to ?? "").Trim();
            if (Filter == "custom")
            {
                if (From.Length > 0)
                {
                    if (DateTime.TryParseExact(From, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)) _from = f;
                    else DatesValid = false;
                }
                if (To.Length > 0)
                {
                    if (DateTime.TryParseExact(To, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) _to = t.AddDays(1);
                    else DatesValid = false;
                }
                if (!DatesValid) { _from = null; _to = null; From = ""; To = ""; }
            }
            else { From = ""; To = ""; }
        }

        private FinanceQuery(FinanceQuery src)
        {
            Filter = src.Filter; From = src.From; To = src.To; _from = src._from; _to = src._to;
            Search = ""; Type = "all"; Category = "";
        }

        /// <summary>Только период (без типа, категории и поиска) — для сводки и графиков.</summary>
        public FinanceQuery PeriodOnly() => new(this);

        public (DateTime? start, DateTime? end) Range()
        {
            var today = DateTime.Today;
            return Filter switch
            {
                "today" => (today, today.AddDays(1)),
                "week" => (DateTime.Now.AddDays(-7), null),
                "month" => (DateTime.Now.AddMonths(-1), null),
                "custom" => (_from, _to),
                _ => (null, null),
            };
        }

        public bool IsFiltered => Filter != "all" || Search.Length > 0 || Type != "all" || Category.Length > 0;

        /// <summary>Строка запроса с текущими фильтрами (значения экранируются).</summary>
        public string ToQueryString(string tab, IDictionary<string, string?>? overrides = null)
        {
            var d = new Dictionary<string, string?>
            {
                ["tab"] = tab == "org" ? "org" : null,
                ["filter"] = Filter == "all" ? null : Filter,
                ["from"] = Filter == "custom" && From.Length > 0 ? From : null,
                ["to"] = Filter == "custom" && To.Length > 0 ? To : null,
                ["type"] = Type == "all" ? null : Type,
                ["category"] = Category.Length > 0 ? Category : null,
                ["search"] = Search.Length > 0 ? Search : null,
            };
            if (overrides != null) foreach (var kv in overrides) d[kv.Key] = kv.Value;
            var parts = d.Where(kv => !string.IsNullOrEmpty(kv.Value))
                .Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value!));
            var s = string.Join("&", parts);
            return s.Length == 0 ? "" : "?" + s;
        }
    }

    public sealed class CurrencyTotal
    {
        public string Currency { get; set; } = "USD";
        public decimal Balance { get; set; }
        public decimal Income { get; set; }
        public decimal Expense { get; set; }
        public int Count { get; set; }
    }

    public sealed class OrgTxRow
    {
        public int Id { get; set; }
        public int UserId { get; set; }
        public string Author { get; set; } = "";
        public decimal Amount { get; set; }
        public string Category { get; set; } = "";
        public string Comment { get; set; } = "";
        public string Currency { get; set; } = "USD";
        public bool IsVoided { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public sealed class MemberBar
    {
        public string Name { get; set; } = "";
        public decimal Income { get; set; }
        public decimal Expense { get; set; }
        public int Count { get; set; }
    }

    public sealed class FinancePageVm
    {
        public string Tab { get; set; } = "personal";
        public string UserName { get; set; } = "";
        public bool IsAdmin { get; set; }
        public bool HasOrg { get; set; }
        public string OrgName { get; set; } = "";
        public FinanceQuery Query { get; set; } = new(null, null, null, null, null, null);
        public string Flash { get; set; } = "";
        public string FlashError { get; set; } = "";
        public string FlashWarn { get; set; } = "";
        public List<CurrencyTotal> Totals { get; set; } = new();
        public FinanceSettings Settings { get; set; } = new();
        public FinCharts Charts { get; set; } = new();
        public List<FinBudgetRow> Budgets { get; set; } = new();

        public List<Transaction> Personal { get; set; } = new();
        public List<string> PersonalCategoriesUsed { get; set; } = new();

        public bool OrgCanView { get; set; }
        public bool OrgCanManage { get; set; }
        public List<OrgTxRow> OrgRows { get; set; } = new();
        public List<string> OrgCategoriesUsed { get; set; } = new();
        public List<MemberBar> MemberBars { get; set; } = new();

        public bool IsOrg => Tab == "org";
        public bool CanWrite => !IsOrg || OrgCanManage;
        /// <summary>Строка запроса текущего вида (с валютой графиков) — чтобы после действия вернуться туда же.</summary>
        public string Back => Query.ToQueryString(Tab, new Dictionary<string, string?> { ["cur"] = Charts.Currencies.Count > 1 ? Charts.Currency : null });
        public string PeriodLabel => Query.Filter switch
        {
            "today" => "сегодня", "week" => "за 7 дней", "month" => "за месяц", "custom" => "за период", _ => "за всё время",
        };
    }

    /// <summary>Иконки в стиле Lucide (16px, stroke=currentColor) для страницы финансов.</summary>
    public static class FinIcon
    {
        private static readonly Dictionary<string, string> Paths = new()
        {
            ["plus"] = "<path d=\"M5 12h14\"/><path d=\"M12 5v14\"/>",
            ["download"] = "<path d=\"M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4\"/><polyline points=\"7 10 12 15 17 10\"/><line x1=\"12\" x2=\"12\" y1=\"15\" y2=\"3\"/>",
            ["search"] = "<circle cx=\"11\" cy=\"11\" r=\"8\"/><path d=\"m21 21-4.3-4.3\"/>",
            ["x"] = "<path d=\"M18 6 6 18\"/><path d=\"m6 6 12 12\"/>",
            ["trash"] = "<path d=\"M3 6h18\"/><path d=\"M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6\"/><path d=\"M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2\"/>",
            ["ban"] = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"m4.9 4.9 14.2 14.2\"/>",
            ["restore"] = "<path d=\"M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8\"/><path d=\"M3 3v5h5\"/>",
            ["strike"] = "<path d=\"M16 4H9a3 3 0 0 0-2.83 4\"/><path d=\"M14 12a4 4 0 0 1 0 8H6\"/><line x1=\"4\" x2=\"20\" y1=\"12\" y2=\"12\"/>",
            ["lock"] = "<rect width=\"18\" height=\"11\" x=\"3\" y=\"11\" rx=\"2\" ry=\"2\"/><path d=\"M7 11V7a5 5 0 0 1 10 0v4\"/>",
            ["up"] = "<polyline points=\"22 7 13.5 15.5 8.5 10.5 2 17\"/><polyline points=\"16 7 22 7 22 13\"/>",
            ["down"] = "<polyline points=\"22 17 13.5 8.5 8.5 13.5 2 7\"/><polyline points=\"16 17 22 17 22 11\"/>",
            ["receipt"] = "<path d=\"M4 2v20l2-1 2 1 2-1 2 1 2-1 2 1 2-1 2 1V2l-2 1-2-1-2 1-2-1-2 1-2-1-2 1Z\"/><path d=\"M16 8h-6a2 2 0 1 0 0 4h4a2 2 0 1 1 0 4H8\"/><path d=\"M12 17.5v-11\"/>",
            ["wallet"] = "<path d=\"M19 7V4a1 1 0 0 0-1-1H5a2 2 0 0 0 0 4h15a1 1 0 0 1 1 1v4h-3a2 2 0 0 0 0 4h3a1 1 0 0 0 1-1v-2a1 1 0 0 0-1-1\"/><path d=\"M3 5v14a2 2 0 0 0 2 2h15a1 1 0 0 0 1-1v-4\"/>",
            ["building"] = "<path d=\"M6 22V4a2 2 0 0 1 2-2h8a2 2 0 0 1 2 2v18Z\"/><path d=\"M6 12H4a2 2 0 0 0-2 2v6a2 2 0 0 0 2 2h2\"/><path d=\"M18 9h2a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2h-2\"/><path d=\"M10 6h4\"/><path d=\"M10 10h4\"/><path d=\"M10 14h4\"/><path d=\"M10 18h4\"/>",
            ["users"] = "<path d=\"M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2\"/><circle cx=\"9\" cy=\"7\" r=\"4\"/><path d=\"M22 21v-2a4 4 0 0 0-3-3.87\"/><path d=\"M16 3.13a4 4 0 0 1 0 7.75\"/>",
            ["tag"] = "<path d=\"M12.586 2.586A2 2 0 0 0 11.172 2H4a2 2 0 0 0-2 2v7.172a2 2 0 0 0 .586 1.414l8.704 8.704a2.426 2.426 0 0 0 3.42 0l6.58-6.58a2.426 2.426 0 0 0 0-3.42z\"/><circle cx=\"7.5\" cy=\"7.5\" r=\".5\" fill=\"currentColor\"/>",
            ["chart"] = "<path d=\"M3 3v16a2 2 0 0 0 2 2h16\"/><path d=\"M18 17V9\"/><path d=\"M13 17V5\"/><path d=\"M8 17v-3\"/>",
            ["table"] = "<path d=\"M12 3v18\"/><rect width=\"18\" height=\"18\" x=\"3\" y=\"3\" rx=\"2\"/><path d=\"M3 9h18\"/><path d=\"M3 15h18\"/>",
            ["target"] = "<circle cx=\"12\" cy=\"12\" r=\"10\"/><circle cx=\"12\" cy=\"12\" r=\"6\"/><circle cx=\"12\" cy=\"12\" r=\"2\"/>",
            ["calendar"] = "<path d=\"M8 2v4\"/><path d=\"M16 2v4\"/><rect width=\"18\" height=\"18\" x=\"3\" y=\"4\" rx=\"2\"/><path d=\"M3 10h18\"/>",
            ["flame"] = "<path d=\"M8.5 14.5A2.5 2.5 0 0 0 11 12c0-1.38-.5-2-1-3-1.072-2.143-.224-4.054 2-6 .5 2.5 2 4.9 4 6.5 2 1.6 3 3.5 3 5.5a7 7 0 1 1-14 0c0-1.153.433-2.294 1-3a2.5 2.5 0 0 0 2.5 2.5z\"/>",
            ["streak"] = "<path d=\"M4 14a1 1 0 0 1-.78-1.63l9.9-10.2a.5.5 0 0 1 .86.46l-1.92 6.02A1 1 0 0 0 13 10h7a1 1 0 0 1 .78 1.63l-9.9 10.2a.5.5 0 0 1-.86-.46l1.92-6.02A1 1 0 0 0 11 14z\"/>",
            ["zap"] = "<path d=\"M4 14a1 1 0 0 1-.78-1.63l9.9-10.2a.5.5 0 0 1 .86.46l-1.92 6.02A1 1 0 0 0 13 10h7a1 1 0 0 1 .78 1.63l-9.9 10.2a.5.5 0 0 1-.86-.46l1.92-6.02A1 1 0 0 0 11 14z\"/>",
            ["settings"] = "<path d=\"M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z\"/><circle cx=\"12\" cy=\"12\" r=\"3\"/>",
            ["piggy"] = "<path d=\"M19 5c-1.5 0-2.8 1.4-3 2-3.5-1.5-11-.3-11 5 0 1.8 0 3 2 4.5V20h4v-2h3v2h4v-4c1-.5 1.7-1 2-2h2v-4h-2c0-1-.5-1.5-1-2V5z\"/><path d=\"M2 9v1c0 1.1.9 2 2 2h1\"/><path d=\"M16 11h.01\"/>",
            ["bell"] = "<path d=\"M10.268 21a2 2 0 0 0 3.464 0\"/><path d=\"M3.262 15.326A1 1 0 0 0 4 17h16a1 1 0 0 0 .74-1.673C19.41 13.956 18 12.499 18 8A6 6 0 0 0 6 8c0 4.499-1.411 5.956-2.738 7.326\"/>",
            ["sparkles"] = "<path d=\"M9.937 15.5A2 2 0 0 0 8.5 14.063l-6.135-1.582a.5.5 0 0 1 0-.962L8.5 9.936A2 2 0 0 0 9.937 8.5l1.582-6.135a.5.5 0 0 1 .963 0L14.063 8.5A2 2 0 0 0 15.5 9.937l6.135 1.581a.5.5 0 0 1 0 .964L15.5 14.063a2 2 0 0 0-1.437 1.437l-1.582 6.135a.5.5 0 0 1-.963 0z\"/>",
            ["minus"] = "<path d=\"M5 12h14\"/>",
            ["pulse"] = "<path d=\"M22 12h-2.48a2 2 0 0 0-1.93 1.46l-2.35 8.36a.25.25 0 0 1-.48 0L9.24 2.18a.25.25 0 0 0-.48 0l-2.35 8.36A2 2 0 0 1 4.49 12H2\"/>",
            ["enter"] = "<polyline points=\"9 10 4 15 9 20\"/><path d=\"M20 4v7a4 4 0 0 1-4 4H4\"/>",
            ["scale"] = "<path d=\"m16 16 3-8 3 8c-.87.65-1.92 1-3 1s-2.13-.35-3-1Z\"/><path d=\"m2 16 3-8 3 8c-.87.65-1.92 1-3 1s-2.13-.35-3-1Z\"/><path d=\"M7 21h10\"/><path d=\"M12 3v18\"/><path d=\"M3 7h2c2 0 5-1 7-2 2 1 5 2 7 2h2\"/>",
        };

        public static Microsoft.AspNetCore.Html.HtmlString Get(string name, int size = 16) =>
            new($"<svg width=\"{size}\" height=\"{size}\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\">{(Paths.TryGetValue(name, out var p) ? p : "")}</svg>");
    }

    public static class FinanceFormat
    {
        private static readonly NumberFormatInfo Nfi = new() { NumberGroupSeparator = " ", NumberDecimalSeparator = ",", NumberGroupSizes = new[] { 3 } };
        private static readonly string[] Short = { "янв", "фев", "мар", "апр", "май", "июн", "июл", "авг", "сен", "окт", "ноя", "дек" };
        private static readonly string[] Full = { "Январь", "Февраль", "Март", "Апрель", "Май", "Июнь", "Июль", "Август", "Сентябрь", "Октябрь", "Ноябрь", "Декабрь" };

        public static string MonthShort(int m) => Short[m - 1];
        public static string MonthFull(int m) => Full[m - 1];

        /// <summary>1 234 567,89</summary>
        public static string Money(decimal d) => Math.Abs(d).ToString("#,0.00", Nfi);
        public static string Signed(decimal d) => (d > 0 ? "+" : d < 0 ? "−" : "") + Money(d);
        public static string Raw(decimal d) => d.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>Короткая подпись оси: 950, 1,2 тыс., 3,4 млн.</summary>
        public static string Compact(decimal d)
        {
            var a = Math.Abs(d);
            string s = a >= 1_000_000_000m ? (a / 1_000_000_000m).ToString("0.#", Nfi) + " млрд"
                     : a >= 1_000_000m ? (a / 1_000_000m).ToString("0.#", Nfi) + " млн"
                     : a >= 1_000m ? (a / 1_000m).ToString("0.#", Nfi) + " тыс"
                     : a.ToString("0", Nfi);
            return (d < 0 ? "−" : "") + s;
        }

        public static string Symbol(string cur) => cur switch
        {
            "USD" => "$", "EUR" => "€", "RUB" => "₽", "UAH" => "₴", "KZT" => "₸", "GBP" => "£", "BTC" => "₿",
            _ => cur,
        };

        /// <summary>«Красивая» верхняя граница шкалы.</summary>
        public static decimal NiceMax(decimal v)
        {
            if (v <= 0) return 1;
            var exp = Math.Pow(10, Math.Floor(Math.Log10((double)v)));
            var f = (double)v / exp;
            double nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
            return (decimal)(nice * exp);
        }
    }
}
