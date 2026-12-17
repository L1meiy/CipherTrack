using System.Globalization;

namespace CipherTrack.Services
{
    /// <summary>Одна операция для аналитики: время уже в поясе пользователя, сумма со знаком.</summary>
    public readonly record struct FinPoint(DateTime At, decimal Amount, string Category, string Currency);

    public sealed class FinInsight
    {
        public string Icon { get; set; } = "chart";
        public string Label { get; set; } = "";
        public string Value { get; set; } = "";
        public string Note { get; set; } = "";
        /// <summary>good | bad | neutral — только оттенок подписи, смысл всегда есть в тексте.</summary>
        public string Tone { get; set; } = "neutral";
    }

    public sealed class FinMonth
    {
        public string Label { get; set; } = "";
        public string FullLabel { get; set; } = "";
        public decimal Income { get; set; }
        public decimal Expense { get; set; }
    }

    public sealed class FinDay
    {
        public DateTime Date { get; set; }
        public decimal Balance { get; set; }
        public decimal Income { get; set; }
        public decimal Expense { get; set; }
    }

    public sealed class FinSlice
    {
        public string Name { get; set; } = "";
        public decimal Value { get; set; }
        public int Count { get; set; }
        public string Color { get; set; } = "";
        public double Share { get; set; }
    }

    public sealed class FinHeatCell
    {
        public DateTime Date { get; set; }
        public decimal Expense { get; set; }
        public int Level { get; set; }
        public bool Future { get; set; }
    }

    public sealed class FinBudgetRow
    {
        public string Category { get; set; } = "";
        public string Currency { get; set; } = "USD";
        public decimal Limit { get; set; }
        public decimal Spent { get; set; }
        public decimal Forecast { get; set; }
        public double Pct => Limit <= 0 ? 0 : (double)(Spent / Limit) * 100;
        public string State => Pct >= 100 ? "over" : Pct >= 80 ? "warn" : "ok";
        /// <summary>Сколько можно тратить в день до конца месяца, чтобы уложиться.</summary>
        public decimal PerDayLeft { get; set; }
    }

    public sealed class FinCharts
    {
        public string Currency { get; set; } = "USD";
        public List<string> Currencies { get; set; } = new();
        public List<FinInsight> Insights { get; set; } = new();
        public List<FinMonth> Months { get; set; } = new();
        public List<FinDay> Days { get; set; } = new();
        public List<FinSlice> Donut { get; set; } = new();
        public decimal DonutTotal { get; set; }
        public string DonutPeriod { get; set; } = "";
        public List<List<FinHeatCell>> Heat { get; set; } = new();
        public decimal HeatMax { get; set; }
        public bool HasData { get; set; }
    }

    /// <summary>Аналитика финансов: «Финансовый пульс», данные для диаграмм и бюджеты. Всё в одной валюте за раз — суммы разных валют не складываются.</summary>
    public static class FinanceAnalytics
    {
        // Категориальная палитра (тёмная тема) — фиксированный порядок слотов; цвет закреплён за категорией, а не за местом в рейтинге.
        public static readonly string[] Slots = { "#338ced", "#e76624", "#00a888", "#d28e05", "#e24d8b", "#0aac23", "#9887ef", "#eb6263" };
        public const string OtherColor = "#6b7686";
        // Последовательная синяя шкала для тепловой карты (больше трат — светлее на тёмном фоне).
        public static readonly string[] HeatRamp = { "", "#1757ac", "#2a72d6", "#5aa2f2", "#a9cffb" };

        private static readonly string[] PersonalOrder = { "покупки", "питание", "транспорт", "жильё", "развлечения", "здоровье", "накопления", "зарплата" };
        private static readonly string[] OrgOrder = { "закупки", "аренда", "зарплата", "транспорт", "налоги", "маркетинг", "продажи", "взносы" };

        private static readonly string[] WeekdayNames = { "воскресенье", "понедельник", "вторник", "среда", "четверг", "пятница", "суббота" };
        private static readonly string[] WeekdayShort = { "вс", "пн", "вт", "ср", "чт", "пт", "сб" };

        public static string Weekday(DateTime d) => WeekdayShort[(int)d.DayOfWeek];

        /// <param name="points">Все действующие (не зачёркнутые / не аннулированные) операции.</param>
        /// <param name="period">Операции выбранного периода (для кольцевой диаграммы).</param>
        public static FinCharts Build(IReadOnlyList<FinPoint> points, IReadOnlyList<FinPoint> period, string? wantCurrency,
                                      string preferredCurrency, bool forOrg, DateTime now, string periodLabel)
        {
            var c = new FinCharts();
            c.Currencies = points.GroupBy(p => p.Currency).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
            c.Currency = wantCurrency != null && c.Currencies.Contains(wantCurrency) ? wantCurrency
                       : c.Currencies.Contains(preferredCurrency) ? preferredCurrency
                       : c.Currencies.FirstOrDefault() ?? preferredCurrency;
            var cur = c.Currency;
            var pts = points.Where(p => p.Currency == cur).ToList();
            c.HasData = pts.Count > 0;
            var today = now.Date;

            // ----- 6 месяцев -----
            var firstMonth = new DateTime(now.Year, now.Month, 1).AddMonths(-5);
            for (int i = 0; i < 6; i++)
            {
                var m = firstMonth.AddMonths(i);
                var inMonth = pts.Where(p => p.At >= m && p.At < m.AddMonths(1)).ToList();
                c.Months.Add(new FinMonth
                {
                    Label = MonthShort(m.Month) + (m.Month == 1 || i == 0 ? " " + (m.Year % 100).ToString("00") : ""),
                    FullLabel = MonthFull(m.Month) + " " + m.Year,
                    Income = inMonth.Where(p => p.Amount > 0).Sum(p => p.Amount),
                    Expense = -inMonth.Where(p => p.Amount < 0).Sum(p => p.Amount),
                });
            }

            // ----- Баланс за 30 дней -----
            var start = today.AddDays(-29);
            decimal bal = pts.Where(p => p.At < start).Sum(p => p.Amount);
            var byDay = pts.Where(p => p.At >= start).GroupBy(p => p.At.Date).ToDictionary(g => g.Key, g => g.ToList());
            for (int i = 0; i < 30; i++)
            {
                var d = start.AddDays(i);
                decimal inc = 0, exp = 0;
                if (byDay.TryGetValue(d, out var list))
                {
                    inc = list.Where(p => p.Amount > 0).Sum(p => p.Amount);
                    exp = -list.Where(p => p.Amount < 0).Sum(p => p.Amount);
                }
                bal += inc - exp;
                c.Days.Add(new FinDay { Date = d, Balance = bal, Income = inc, Expense = exp });
            }

            // ----- Кольцо расходов по категориям за период -----
            var order = forOrg ? OrgOrder : PersonalOrder;
            var groups = period.Where(p => p.Currency == cur && p.Amount < 0 && !IsTransfer(p))
                .GroupBy(p => Norm(p.Category))
                .Select(g => (Name: g.Key, Value: -g.Sum(p => p.Amount), Count: g.Count()))
                .OrderByDescending(g => g.Value).ToList();
            c.DonutTotal = groups.Sum(g => g.Value);
            c.DonutPeriod = periodLabel;
            var shown = groups.Count > 8 ? groups.Take(7).ToList() : groups.Take(8).ToList();
            var rest = groups.Skip(shown.Count).ToList();
            // Сначала закрепляем слоты за известными категориями, остальным — свободные по порядку.
            var used = new HashSet<int>();
            var color = new Dictionary<string, string>();
            foreach (var g in shown)
            {
                int idx = Array.IndexOf(order, g.Name);
                if (g.Name == "другое") { color[g.Name] = OtherColor; continue; }
                if (idx >= 0 && idx < Slots.Length && used.Add(idx)) color[g.Name] = Slots[idx];
            }
            foreach (var g in shown.Where(g => !color.ContainsKey(g.Name)))
            {
                int free = Enumerable.Range(0, Slots.Length).FirstOrDefault(i => !used.Contains(i), -1);
                if (free < 0) { color[g.Name] = OtherColor; continue; }
                used.Add(free);
                color[g.Name] = Slots[free];
            }
            foreach (var g in shown)
                c.Donut.Add(new FinSlice { Name = g.Name, Value = g.Value, Count = g.Count, Color = color[g.Name], Share = Share(g.Value, c.DonutTotal) });
            if (rest.Count > 0)
            {
                var other = c.Donut.FirstOrDefault(s => s.Name == "другое");
                if (other == null) { other = new FinSlice { Name = "другое", Color = OtherColor }; c.Donut.Add(other); }
                other.Value += rest.Sum(r => r.Value);
                other.Count += rest.Sum(r => r.Count);
                other.Share = Share(other.Value, c.DonutTotal);
            }
            // «Другое» всегда последним.
            c.Donut = c.Donut.OrderBy(s => s.Name == "другое" ? 1 : 0).ThenByDescending(s => s.Value).ToList();

            // ----- Тепловая карта трат: 18 недель, недели с понедельника -----
            const int weeks = 18;
            int dow = ((int)today.DayOfWeek + 6) % 7; // пн = 0
            var heatStart = today.AddDays(-dow - (weeks - 1) * 7);
            var expByDay = pts.Where(p => p.Amount < 0 && !IsTransfer(p) && p.At >= heatStart).GroupBy(p => p.At.Date)
                .ToDictionary(g => g.Key, g => -g.Sum(p => p.Amount));
            c.HeatMax = expByDay.Count == 0 ? 0 : expByDay.Values.Max();
            for (int w = 0; w < weeks; w++)
            {
                var col = new List<FinHeatCell>();
                for (int d = 0; d < 7; d++)
                {
                    var date = heatStart.AddDays(w * 7 + d);
                    expByDay.TryGetValue(date, out var v);
                    int level = v <= 0 || c.HeatMax <= 0 ? 0 : (int)Math.Ceiling((double)(v / c.HeatMax) * 4);
                    col.Add(new FinHeatCell { Date = date, Expense = v, Level = Math.Clamp(level, v > 0 ? 1 : 0, 4), Future = date > today });
                }
                c.Heat.Add(col);
            }

            c.Insights = Insights(pts.Where(p => !IsTransfer(p)).ToList(), cur, now, forOrg);
            return c;
        }

        private static List<FinInsight> Insights(List<FinPoint> pts, string cur, DateTime now, bool forOrg)
        {
            var list = new List<FinInsight>();
            if (pts.Count == 0) return list;
            var today = now.Date;
            var monthStart = new DateTime(now.Year, now.Month, 1);
            int daysInMonth = DateTime.DaysInMonth(now.Year, now.Month);
            int dayN = now.Day;
            var prevStart = monthStart.AddMonths(-1);
            int prevDays = DateTime.DaysInMonth(prevStart.Year, prevStart.Month);
            var prevSameEnd = prevStart.AddDays(Math.Min(dayN, prevDays));

            decimal mtdExp = -pts.Where(p => p.Amount < 0 && p.At >= monthStart).Sum(p => p.Amount);
            decimal mtdInc = pts.Where(p => p.Amount > 0 && p.At >= monthStart).Sum(p => p.Amount);
            decimal prevSameExp = -pts.Where(p => p.Amount < 0 && p.At >= prevStart && p.At < prevSameEnd).Sum(p => p.Amount);

            // 1. Расходы месяца против того же отрезка прошлого месяца.
            var i1 = new FinInsight { Icon = "down", Label = forOrg ? "Расходы кассы в этом месяце" : "Потрачено в этом месяце", Value = Money(mtdExp, cur) };
            if (prevSameExp > 0)
            {
                var diff = (double)((mtdExp - prevSameExp) / prevSameExp) * 100;
                i1.Note = Math.Abs(diff) < 1 ? $"как и за {dayN} дн. прошлого месяца"
                        : $"{(diff > 0 ? "на " + Math.Round(diff) + "% больше" : "на " + Math.Round(-diff) + "% меньше")}, чем за {dayN} дн. прошлого месяца";
                i1.Tone = diff > 5 ? "bad" : diff < -5 ? "good" : "neutral";
            }
            else i1.Note = mtdExp > 0 ? "в прошлом месяце за это время трат не было" : "трат пока не было";
            list.Add(i1);

            // 2. Прогноз до конца месяца при текущем темпе.
            if (mtdExp > 0 || mtdInc > 0)
            {
                decimal forecast = dayN >= 3 ? Math.Round(mtdExp / dayN * daysInMonth, 2) : mtdExp;
                decimal net = mtdInc - forecast;
                list.Add(new FinInsight
                {
                    Icon = "target",
                    Label = "Прогноз трат на месяц",
                    Value = Money(forecast, cur),
                    Note = dayN < 3 ? "прогноз появится с 3-го числа" : $"итог месяца ≈ {Signed(net)} {cur} при текущем темпе",
                    Tone = dayN < 3 ? "neutral" : net >= 0 ? "good" : "bad",
                });
            }

            // 3. Главная статья расходов за 30 дней.
            var last30 = pts.Where(p => p.Amount < 0 && p.At >= today.AddDays(-29)).ToList();
            decimal total30 = -last30.Sum(p => p.Amount);
            if (total30 > 0)
            {
                var top = last30.GroupBy(p => Norm(p.Category)).Select(g => (g.Key, V: -g.Sum(p => p.Amount))).OrderByDescending(g => g.V).First();
                list.Add(new FinInsight
                {
                    Icon = "tag",
                    Label = "Больше всего уходит на",
                    Value = Cap(top.Key),
                    Note = $"{Math.Round(Share(top.V, total30))}% трат за 30 дней · {Money(top.V, cur)}",
                });
                list.Add(new FinInsight
                {
                    Icon = "calendar",
                    Label = "В среднем в день",
                    Value = Money(Math.Round(total30 / 30, 2), cur),
                    Note = "по тратам последних 30 дней",
                });
            }

            // 4. Самый «дорогой» день недели за 90 дней.
            var last90 = pts.Where(p => p.Amount < 0 && p.At >= today.AddDays(-89)).ToList();
            if (last90.Count >= 5)
            {
                var byDow = last90.GroupBy(p => p.At.DayOfWeek)
                    .Select(g => (Dow: g.Key, Avg: -g.Sum(p => p.Amount) / Math.Max(1, CountWeekdays(today.AddDays(-89), today, g.Key))))
                    .OrderByDescending(g => g.Avg).First();
                list.Add(new FinInsight
                {
                    Icon = "flame",
                    Label = "Самый дорогой день недели",
                    Value = Cap(WeekdayNames[(int)byDow.Dow]),
                    Note = $"в среднем {Money(Math.Round(byDow.Avg, 2), cur)} за этот день",
                });
            }

            // 5. Серия дней без трат.
            var spentDays = pts.Where(p => p.Amount < 0).Select(p => p.At.Date).ToHashSet();
            if (spentDays.Count > 0)
            {
                int streak = 0;
                var d = today;
                while (!spentDays.Contains(d) && streak < 365) { streak++; d = d.AddDays(-1); }
                int best = 0, run = 0;
                var since = pts.Min(p => p.At).Date;
                if (since < today.AddDays(-89)) since = today.AddDays(-89);
                for (var x = since; x <= today; x = x.AddDays(1))
                {
                    run = spentDays.Contains(x) ? 0 : run + 1;
                    best = Math.Max(best, run);
                }
                list.Add(new FinInsight
                {
                    Icon = "streak",
                    Label = "Дней без трат подряд",
                    Value = streak.ToString(CultureInfo.InvariantCulture),
                    Note = streak == 0 ? $"сегодня уже были траты · рекорд: {best}" : $"рекорд: {best}",
                    Tone = streak >= 2 ? "good" : "neutral",
                });
            }
            return list;
        }

        /// <summary>Бюджеты на текущий месяц: потрачено, прогноз к концу месяца, сколько можно тратить в день.</summary>
        public static List<FinBudgetRow> Budgets(IEnumerable<FinBudget> budgets, IReadOnlyList<FinPoint> points, DateTime now)
        {
            var monthStart = new DateTime(now.Year, now.Month, 1);
            int daysInMonth = DateTime.DaysInMonth(now.Year, now.Month);
            int daysLeft = daysInMonth - now.Day + 1;
            var rows = new List<FinBudgetRow>();
            foreach (var b in budgets)
            {
                var cat = Norm(b.Category);
                decimal spent = -points.Where(p => p.Amount < 0 && p.At >= monthStart && p.Currency == b.Currency && Norm(p.Category) == cat).Sum(p => p.Amount);
                rows.Add(new FinBudgetRow
                {
                    Category = cat, Currency = b.Currency, Limit = b.Limit, Spent = spent,
                    Forecast = now.Day >= 3 ? Math.Round(spent / now.Day * daysInMonth, 2) : spent,
                    PerDayLeft = Math.Max(0, Math.Round((b.Limit - spent) / Math.Max(1, daysLeft), 2)),
                });
            }
            return rows.OrderByDescending(r => r.Pct).ToList();
        }

        /// <summary>Перевод в копилку или из неё — не трата и не доход, в аналитику трат не попадает.</summary>
        public static bool IsTransfer(FinPoint p) => Norm(p.Category) == "накопления";

        public static string Norm(string? category)
        {
            var s = (category ?? "").Trim().ToLowerInvariant();
            return s.Length == 0 ? "другое" : s;
        }

        private static int CountWeekdays(DateTime from, DateTime to, DayOfWeek dow)
        {
            int n = 0;
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1)) if (d.DayOfWeek == dow) n++;
            return n;
        }

        private static double Share(decimal v, decimal total) => total <= 0 ? 0 : (double)(v / total) * 100;
        private static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];
        private static string Money(decimal v, string cur) => FinMoney.Money(v) + " " + cur;
        private static string Signed(decimal v) => (v > 0 ? "+" : v < 0 ? "−" : "") + FinMoney.Money(v);

        private static readonly string[] ShortM = { "янв", "фев", "мар", "апр", "май", "июн", "июл", "авг", "сен", "окт", "ноя", "дек" };
        private static readonly string[] FullM = { "Январь", "Февраль", "Март", "Апрель", "Май", "Июнь", "Июль", "Август", "Сентябрь", "Октябрь", "Ноябрь", "Декабрь" };
        public static string MonthShort(int m) => ShortM[m - 1];
        public static string MonthFull(int m) => FullM[m - 1];
    }

    /// <summary>Формат денег без зависимости от контроллера: 1 234 567,89.</summary>
    public static class FinMoney
    {
        private static readonly NumberFormatInfo Nfi = new() { NumberGroupSeparator = " ", NumberDecimalSeparator = ",", NumberGroupSizes = new[] { 3 } };
        public static string Money(decimal d) => Math.Abs(d).ToString("#,0.##", Nfi);
    }
}
