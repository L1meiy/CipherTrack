using CipherTrack.Controllers;
using CipherTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services
{
    public sealed class AnDay
    {
        public DateTime Date { get; init; }
        public int Messages { get; set; }
        public int TasksDone { get; set; }
        public int TasksCreated { get; set; }
        public int Responses { get; set; }
        public int ActiveMembers { get; set; }
        public decimal Income { get; set; }
        public decimal Expense { get; set; }
    }

    public sealed class AnMember
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string Role { get; init; } = "";
        public int Messages { get; set; }
        public int TasksDone { get; set; }
        public int TasksOpen { get; set; }
        public int Overdue { get; set; }
        public int Responses { get; set; }
        public int ActiveDays { get; set; }
        public DateTime? LastActive { get; set; }
        /// <summary>Условный «вес» активности: сообщения + 5 за задачу + 2 за ответ на форму.</summary>
        public int Score => Messages + TasksDone * 5 + Responses * 2;
    }

    public sealed record AnTaskRow(string Title, string Assignee, string Project, DateTime CompletedAt, DateTime? DueAt, bool? OnTime);
    public sealed record AnTxRow(DateTime Date, decimal Amount, string Currency, string Category, string Comment, string Author);
    public sealed record AnMoney(string Currency, decimal Income, decimal Expense);

    public sealed class AnReport
    {
        public string OrgName { get; init; } = "";
        public string Period { get; init; } = "week";
        public string PeriodLabel { get; init; } = "";
        public DateTime From { get; init; }
        public DateTime To { get; init; }
        public DateTime GeneratedAt { get; init; }
        public List<AnDay> Days { get; init; } = new();
        public List<AnMember> Members { get; init; } = new();

        public int MembersTotal { get; set; }
        public int ActiveMembers { get; set; }
        public int PrevActiveMembers { get; set; }
        public int Messages { get; set; }
        public int PrevMessages { get; set; }
        public int TasksDone { get; set; }
        public int PrevTasksDone { get; set; }
        public int TasksCreated { get; set; }
        public int TasksOpen { get; set; }
        public int TasksOverdue { get; set; }
        public int? OnTimePercent { get; set; }
        public int Responses { get; set; }

        public bool HasFinance { get; set; }
        public string Currency { get; set; } = "USD";
        public decimal Income { get; set; }
        public decimal Expense { get; set; }
        public decimal PrevIncome { get; set; }
        public decimal PrevExpense { get; set; }
        public List<AnMoney> OtherCurrencies { get; set; } = new();
        public List<(string Category, decimal Sum)> TopExpenses { get; set; } = new();
        public List<AnTxRow> Transactions { get; set; } = new();
        public List<AnTaskRow> DoneTasks { get; set; } = new();

        public decimal Balance => Income - Expense;

        /// <summary>Изменение к прошлому периоду в процентах; null — сравнивать не с чем.</summary>
        public static int? Delta(decimal now, decimal prev) =>
            prev == 0 ? (now == 0 ? 0 : null) : (int)Math.Round((now - prev) / Math.Abs(prev) * 100);
    }

    /// <summary>
    /// Сводка по организации за неделю или месяц: активность участников, задачи, касса.
    /// Личные переписки не учитываются — только сообщения в каналах.
    /// </summary>
    public static class OrgAnalytics
    {
        public static readonly (string Key, string Label, int Days)[] Periods =
        {
            ("week", "7 дней", 7), ("month", "30 дней", 30),
        };

        public static string NormalizePeriod(string? p) => Periods.Any(x => x.Key == p) ? p! : "week";

        public static async Task<AnReport> BuildAsync(AppDbContext db, Organization org, string period, bool withFinance)
        {
            period = NormalizePeriod(period);
            var n = Periods.First(x => x.Key == period).Days;
            var today = UserTime.Now.Date;
            var from = today.AddDays(-(n - 1));
            var prevFrom = from.AddDays(-n);
            // Запас по серверному времени, чтобы точно захватить оба периода в часовом поясе зрителя.
            var bound = DateTime.Now.Date.AddDays(-(2 * n + 2));

            DateTime Day(DateTime serverTime) => serverTime.L().Date;
            bool InCur(DateTime d) => d >= from && d <= today;
            bool InPrev(DateTime d) => d >= prevFrom && d < from;

            var users = await db.Users.AsNoTracking()
                .Where(u => u.OrgCode == org.InviteCode && !u.IsBanned)
                .Select(u => new { u.Id, u.Name, u.Login, u.Role, u.IsAdmin })
                .ToListAsync();

            var messages = await db.ChatMessages.AsNoTracking()
                .Where(m => m.Channel!.OrganizationId == org.Id && m.Channel.Type != ChatService.DmType && m.CreatedAt >= bound)
                .Select(m => new { m.UserId, m.CreatedAt })
                .ToListAsync();

            var tasks = await db.OrgTasks.AsNoTracking()
                .Where(t => t.OrganizationId == org.Id)
                .Select(t => new { t.Title, t.Status, t.AssigneeId, t.ProjectId, t.CreatedAt, t.CompletedAt, t.DueAt })
                .ToListAsync();

            var projects = await db.OrgProjects.AsNoTracking()
                .Where(p => p.OrganizationId == org.Id)
                .ToDictionaryAsync(p => p.Id, p => p.Name);

            var responses = await db.FormResponses.AsNoTracking()
                .Where(r => r.Form!.OrganizationId == org.Id && r.CreatedAt >= bound)
                .Select(r => new { r.UserId, r.CreatedAt })
                .ToListAsync();

            var report = new AnReport
            {
                OrgName = org.Name,
                Period = period,
                PeriodLabel = $"{from:dd.MM.yyyy} — {today:dd.MM.yyyy}",
                From = from,
                To = today,
                GeneratedAt = UserTime.Now,
                Days = Enumerable.Range(0, n).Select(i => new AnDay { Date = from.AddDays(i) }).ToList(),
                MembersTotal = users.Count,
            };
            var dayIndex = report.Days.ToDictionary(d => d.Date);

            var members = users.ToDictionary(u => u.Id, u => new AnMember
            {
                Id = u.Id,
                Name = string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name.Trim(),
                Role = u.Id == org.OwnerId ? "Владелец" : !string.IsNullOrWhiteSpace(u.Role) ? u.Role : u.IsAdmin ? "Администратор" : "Участник",
            });
            var activeDays = new Dictionary<int, HashSet<DateTime>>();
            var prevActive = new HashSet<int>();

            void Touch(int userId, DateTime serverTime)
            {
                var d = Day(serverTime);
                if (!members.TryGetValue(userId, out var mem)) return;
                if (mem.LastActive == null || serverTime.L() > mem.LastActive) mem.LastActive = serverTime.L();
                if (InCur(d))
                {
                    if (!activeDays.TryGetValue(userId, out var set)) activeDays[userId] = set = new HashSet<DateTime>();
                    set.Add(d);
                }
                else if (InPrev(d)) prevActive.Add(userId);
            }

            foreach (var m in messages)
            {
                var d = Day(m.CreatedAt);
                Touch(m.UserId, m.CreatedAt);
                if (InCur(d))
                {
                    report.Messages++;
                    dayIndex[d].Messages++;
                    if (members.TryGetValue(m.UserId, out var mem)) mem.Messages++;
                }
                else if (InPrev(d)) report.PrevMessages++;
            }

            foreach (var r in responses)
            {
                var d = Day(r.CreatedAt);
                Touch(r.UserId, r.CreatedAt);
                if (!InCur(d)) continue;
                report.Responses++;
                dayIndex[d].Responses++;
                if (members.TryGetValue(r.UserId, out var mem)) mem.Responses++;
            }

            int onTime = 0, withDue = 0;
            foreach (var t in tasks)
            {
                var created = Day(t.CreatedAt);
                if (InCur(created)) { report.TasksCreated++; dayIndex[created].TasksCreated++; }

                if (t.Status != "done")
                {
                    report.TasksOpen++;
                    var overdue = t.DueAt != null && t.DueAt.Value.Date < today;
                    if (overdue) report.TasksOverdue++;
                    if (t.AssigneeId is int a && members.TryGetValue(a, out var am))
                    {
                        am.TasksOpen++;
                        if (overdue) am.Overdue++;
                    }
                    continue;
                }
                if (t.CompletedAt == null) continue;
                var done = Day(t.CompletedAt.Value);
                if (t.AssigneeId is int who) Touch(who, t.CompletedAt.Value);
                if (InPrev(done)) { report.PrevTasksDone++; continue; }
                if (!InCur(done)) continue;

                report.TasksDone++;
                dayIndex[done].TasksDone++;
                bool? ok = null;
                if (t.DueAt != null) { ok = done <= t.DueAt.Value.Date; withDue++; if (ok == true) onTime++; }
                var assignee = t.AssigneeId is int id && members.TryGetValue(id, out var dm) ? dm : null;
                if (assignee != null) assignee.TasksDone++;
                report.DoneTasks.Add(new AnTaskRow(t.Title, assignee?.Name ?? "—",
                    t.ProjectId is int pid && projects.TryGetValue(pid, out var pn) ? pn : "",
                    t.CompletedAt.Value.L(), t.DueAt, ok));
            }
            report.OnTimePercent = withDue == 0 ? null : (int)Math.Round(onTime * 100.0 / withDue);
            report.DoneTasks = report.DoneTasks.OrderByDescending(x => x.CompletedAt).ToList();

            foreach (var (uid, set) in activeDays)
            {
                members[uid].ActiveDays = set.Count;
                foreach (var d in set) dayIndex[d].ActiveMembers++;
            }
            report.ActiveMembers = activeDays.Count;
            report.PrevActiveMembers = prevActive.Count;

            if (withFinance)
            {
                report.HasFinance = true;
                var txs = await db.OrgTransactions.AsNoTracking()
                    .Where(t => t.OrganizationId == org.Id && !t.IsVoided && t.CreatedAt >= bound)
                    .Select(t => new { t.Amount, t.Currency, t.Category, t.Comment, t.CreatedAt, t.UserId })
                    .ToListAsync();
                var cur = txs.Where(t => InCur(Day(t.CreatedAt)) || InPrev(Day(t.CreatedAt)))
                    .GroupBy(t => t.Currency).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "USD";
                report.Currency = cur;
                var names = members.ToDictionary(x => x.Key, x => x.Value.Name);
                var missing = txs.Select(t => t.UserId).Where(id => !names.ContainsKey(id)).Distinct().ToList();
                if (missing.Count > 0)
                    foreach (var u in await db.Users.AsNoTracking().Where(u => missing.Contains(u.Id)).Select(u => new { u.Id, u.Name, u.Login }).ToListAsync())
                        names[u.Id] = string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name;

                var other = new Dictionary<string, (decimal inc, decimal exp)>();
                var cats = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in txs)
                {
                    var d = Day(t.CreatedAt);
                    if (InPrev(d) && t.Currency == cur)
                    {
                        if (t.Amount > 0) report.PrevIncome += t.Amount; else report.PrevExpense += -t.Amount;
                        continue;
                    }
                    if (!InCur(d)) continue;
                    report.Transactions.Add(new AnTxRow(t.CreatedAt.L(), t.Amount, t.Currency, t.Category, t.Comment, names.GetValueOrDefault(t.UserId, "—")));
                    if (t.Currency != cur)
                    {
                        var o = other.GetValueOrDefault(t.Currency);
                        other[t.Currency] = t.Amount > 0 ? (o.inc + t.Amount, o.exp) : (o.inc, o.exp - t.Amount);
                        continue;
                    }
                    if (t.Amount > 0) { report.Income += t.Amount; dayIndex[d].Income += t.Amount; }
                    else
                    {
                        report.Expense += -t.Amount; dayIndex[d].Expense += -t.Amount;
                        var c = string.IsNullOrWhiteSpace(t.Category) ? "другое" : t.Category.Trim();
                        cats[c] = cats.GetValueOrDefault(c) - t.Amount;
                    }
                }
                report.OtherCurrencies = other.Select(x => new AnMoney(x.Key, x.Value.inc, x.Value.exp)).OrderBy(x => x.Currency).ToList();
                report.TopExpenses = cats.OrderByDescending(x => x.Value).Take(6).Select(x => (x.Key, x.Value)).ToList();
                report.Transactions = report.Transactions.OrderByDescending(x => x.Date).ToList();
            }

            report.Members.AddRange(members.Values
                .OrderByDescending(m => m.Score).ThenByDescending(m => m.ActiveDays).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase));
            return report;
        }
    }
}
