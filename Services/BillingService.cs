using CipherTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services
{
    public sealed record BillingPlan(
        string Key,
        string Name,
        decimal MonthPrice,
        decimal YearPrice,
        string Tagline,
        string[] Features,
        bool GrantsOfficial);

    /// <summary>Результат проверки карты в демо-оплате.</summary>
    public sealed record DemoCardResult(bool Valid, bool Declined, string Brand, string Last4, string Error);

    /// <summary>
    /// Подписки организаций. Оплата сейчас демонстрационная: принимаются только тестовые карты,
    /// деньги не списываются, номер карты и CVC нигде не сохраняются (только последние 4 цифры тестовой карты для чека).
    /// Чтобы принимать настоящие платежи, ChargeAsync нужно заменить вызовом платёжного провайдера (ЮKassa, CloudPayments, Stripe).
    /// </summary>
    public static class BillingService
    {
        public const string Currency = "RUB";

        public static readonly IReadOnlyList<BillingPlan> Plans = new[]
        {
            new BillingPlan("free", "Базовый", 0m, 0m,
                "Всё нужное, чтобы начать",
                new[] { "Чаты, роли, формы", "Личные сообщения", "Финансы организации", "Вступление открытое или по заявке" },
                false),
            new BillingPlan("pro", "Pro", 299m, 2990m,
                "Для активных сообществ",
                new[] { "Всё из «Базового»", "Значок Pro в каталоге", "Выше в каталоге организаций", "Чеки и история платежей" },
                false),
            new BillingPlan("official", "Официальная", 990m, 9900m,
                "Для официальных организаций",
                new[] { "Всё из Pro", "Статус «Официальная» с галочкой", "Вступление по токенам доступа", "Выпуск и продажа токенов участникам", "ИИ-помощник: итоги каналов, отчёты, задачи по описанию" },
                true),
        };

        // ---------- Личная подписка CipherTrack Pro (для людей, не для организаций) ----------

        /// <summary>Ключ плана личного Pro в Payments.Plan. Такие платежи хранятся с OrganizationId = 0.</summary>
        public const string PersonalKey = "personal";

        /// <summary>Тариф, в который входят ИИ-функции организации.</summary>
        public const string AiPlan = "official";

        /// <summary>Выключает ИИ у организаций без оплаченного тарифа с ИИ (например, включённый до того, как ИИ стал платным).</summary>
        public static async Task SyncAiFlagsAsync(AppDbContext db)
        {
            var now = DateTime.Now;
            var paid = db.OrgSubscriptions
                .Where(s => s.Status == "active" && s.Plan == AiPlan && s.CurrentPeriodEnd > now)
                .Select(s => s.OrganizationId);
            await db.Organizations.Where(o => o.AiEnabled && !paid.Contains(o.Id))
                .ExecuteUpdateAsync(u => u.SetProperty(o => o.AiEnabled, false));
        }

        /// <summary>У организации оплачен тариф с ИИ (подписка активна и не истекла).</summary>
        public static Task<bool> HasAiPlanAsync(AppDbContext db, int orgId)
        {
            var now = DateTime.Now;
            return db.OrgSubscriptions.AnyAsync(s => s.OrganizationId == orgId && s.Status == "active" && s.Plan == AiPlan && s.CurrentPeriodEnd > now);
        }

        public static readonly BillingPlan PersonalPro = new(PersonalKey, "CipherTrack Pro", 149m, 1490m,
            "Личная подписка",
            new[]
            {
                "Значок PRO рядом с именем в чатах и профиле",
                "Переливающийся цвет имени в чатах",
                "Свой цвет интерфейса",
                "GIF-аватар и анимированный баннер",
                "Безлимитные заметки (без Pro — до 10)",
                "Длинный статус в профиле — до 200 символов"
            },
            false);

        /// <summary>Сколько заметок можно без Pro.</summary>
        public const int FreeNotesLimit = 10;
        public const int FreeStatusLength = 80;
        public const int ProStatusLength = 200;

        /// <summary>Стили имени для Pro: ключ, название, CSS-градиент.</summary>
        public static readonly IReadOnlyList<(string Key, string Name, string Gradient)> NameStyles = new[]
        {
            ("aurora", "Аврора", "linear-gradient(90deg,#22d3ee,#a78bfa,#f472b6,#22d3ee)"),
            ("sunset", "Закат", "linear-gradient(90deg,#f97316,#f43f5e,#facc15,#f97316)"),
            ("ocean", "Океан", "linear-gradient(90deg,#0ea5e9,#2563eb,#14b8a6,#0ea5e9)"),
            ("neon", "Неон", "linear-gradient(90deg,#a3e635,#22d3ee,#e879f9,#a3e635)"),
            ("gold", "Золото", "linear-gradient(90deg,#fde68a,#f59e0b,#fef3c7,#f59e0b)"),
            ("fire", "Пламя", "linear-gradient(90deg,#ef4444,#f97316,#fde047,#ef4444)"),
        };

        public static readonly IReadOnlyList<string> AccentColors = new[]
        {
            "#3b82f6", "#8b5cf6", "#ec4899", "#ef4444", "#f97316", "#eab308", "#22c55e", "#14b8a6", "#06b6d4"
        };

        public static bool IsPro(User? user) => user?.ProUntil != null && user.ProUntil > DateTime.Now;

        public static string SafeNameStyle(string? key) => NameStyles.Any(s => s.Key == key) ? key! : "";

        public static string SafeAccent(string? color) =>
            color != null && System.Text.RegularExpressions.Regex.IsMatch(color, "^#[0-9a-fA-F]{6}$") ? color.ToLowerInvariant() : "";

        public static string? NameGradient(string? key) => NameStyles.FirstOrDefault(s => s.Key == key).Gradient;

        /// <summary>Оплата личного Pro (демо). Продлевает от текущей даты окончания, если Pro ещё действует.</summary>
        public static async Task<Payment> ChargePersonalAsync(AppDbContext db, User user, string period, DemoCardResult card)
        {
            var amount = PriceFor(PersonalPro, period);
            var payment = new Payment
            {
                OrganizationId = 0,
                UserId = user.Id,
                Plan = PersonalKey,
                Period = period,
                Amount = amount,
                Currency = Currency,
                Status = card.Declined ? "declined" : "succeeded",
                Provider = "demo",
                CardBrand = card.Brand,
                CardLast4 = card.Last4,
                Description = $"CipherTrack Pro на {PeriodName(period)}",
                CreatedAt = DateTime.Now
            };
            db.Payments.Add(payment);

            if (!card.Declined)
            {
                var now = DateTime.Now;
                var from = user.ProUntil != null && user.ProUntil > now ? user.ProUntil.Value : now;
                user.ProUntil = AddPeriod(from, period);
                user.ProPeriod = period;
                user.ProAutoRenew = true;
            }

            await db.SaveChangesAsync();
            payment.ReceiptNo = $"CT-{payment.CreatedAt:yyyyMMdd}-{payment.Id:D5}";
            await db.SaveChangesAsync();
            return payment;
        }

        /// <summary>
        /// Личные Pro с истёкшим сроком: при включённом автопродлении проводит демо-платёж (не больше 24 периодов),
        /// иначе Pro просто заканчивается (ProUntil остаётся в прошлом, оформление имени перестаёт показываться).
        /// </summary>
        public static async Task ExpirePersonalAsync(AppDbContext db, int? userId = null)
        {
            var now = DateTime.Now;
            var due = await db.Users
                .Where(u => u.ProUntil != null && u.ProUntil <= now && u.ProAutoRenew && (userId == null || u.Id == userId))
                .ToListAsync();
            if (due.Count == 0) return;

            foreach (var user in due)
            {
                var lastCard = await db.Payments
                    .Where(p => p.UserId == user.Id && p.Plan == PersonalKey && p.Status == "succeeded" && p.CardLast4 != "")
                    .OrderByDescending(p => p.Id)
                    .Select(p => new { p.CardBrand, p.CardLast4 })
                    .FirstOrDefaultAsync();
                if (lastCard == null || user.IsBanned)
                {
                    user.ProAutoRenew = false;
                    continue;
                }

                for (var i = 0; i < 24 && user.ProUntil <= now; i++)
                {
                    var renewal = new Payment
                    {
                        OrganizationId = 0,
                        UserId = user.Id,
                        Plan = PersonalKey,
                        Period = user.ProPeriod,
                        Amount = PriceFor(PersonalPro, user.ProPeriod),
                        Currency = Currency,
                        Status = "succeeded",
                        Provider = "demo",
                        CardBrand = lastCard.CardBrand,
                        CardLast4 = lastCard.CardLast4,
                        Description = $"Автопродление CipherTrack Pro на {PeriodName(user.ProPeriod)}",
                        CreatedAt = user.ProUntil!.Value
                    };
                    db.Payments.Add(renewal);
                    await db.SaveChangesAsync();
                    renewal.ReceiptNo = $"CT-{renewal.CreatedAt:yyyyMMdd}-{renewal.Id:D5}";
                    user.ProUntil = AddPeriod(user.ProUntil.Value, user.ProPeriod);
                }
            }

            await db.SaveChangesAsync();
        }

        public static BillingPlan? Find(string? key) => Plans.FirstOrDefault(p => p.Key == key);

        public static string PlanName(string? key) => key == PersonalKey ? PersonalPro.Name : Find(key)?.Name ?? "Базовый";

        public static string PeriodName(string? period) => period == "year" ? "год" : "месяц";

        public static decimal PriceFor(BillingPlan plan, string period) => period == "year" ? plan.YearPrice : plan.MonthPrice;

        public static DateTime AddPeriod(DateTime from, string period) => period == "year" ? from.AddYears(1) : from.AddMonths(1);

        public static string FormatMoney(decimal amount) =>
            amount.ToString("#,0.##", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) + " ₽";

        /// <summary>Действующая подписка организации (активная и не истёкшая).</summary>
        public static Task<OrgSubscription?> GetActiveAsync(AppDbContext db, int orgId)
        {
            var now = DateTime.Now;
            return db.OrgSubscriptions
                .Where(s => s.OrganizationId == orgId && s.Status == "active" && s.CurrentPeriodEnd > now)
                .OrderByDescending(s => s.Id)
                .FirstOrDefaultAsync();
        }

        /// <summary>
        /// Проверка карты в демо-режиме. Принимаются только тестовые номера:
        /// 4242 4242 4242 4242 и 5555 5555 5555 4444 — успешная оплата, 4000 0000 0000 0002 — отказ банка.
        /// </summary>
        public static DemoCardResult CheckDemoCard(string? number, string? exp, string? cvc, string? holder)
        {
            var digits = new string((number ?? "").Where(char.IsDigit).ToArray());
            if (digits.Length != 16)
                return new DemoCardResult(false, false, "", "", "Номер карты должен состоять из 16 цифр");

            var known = digits switch
            {
                "4242424242424242" => ("Visa", false),
                "5555555555554444" => ("Mastercard", false),
                "4000000000000002" => ("Visa", true),
                _ => ("", false)
            };
            if (known.Item1.Length == 0)
                return new DemoCardResult(false, false, "", "", "Это демо-оплата: используйте тестовую карту 4242 4242 4242 4242. Настоящие карты не принимаются.");

            var expParts = (exp ?? "").Replace(" ", "").Split('/');
            if (expParts.Length != 2 || !int.TryParse(expParts[0], out var month) || !int.TryParse(expParts[1], out var year) || month < 1 || month > 12)
                return new DemoCardResult(false, false, "", "", "Срок действия укажите в формате ММ/ГГ");
            if (year < 100) year += 2000;
            var now = DateTime.Now;
            if (year < now.Year || (year == now.Year && month < now.Month) || year > now.Year + 20)
                return new DemoCardResult(false, false, "", "", "Срок действия карты истёк");

            var cvcDigits = (cvc ?? "").Trim();
            if (cvcDigits.Length != 3 || !cvcDigits.All(char.IsDigit))
                return new DemoCardResult(false, false, "", "", "CVC — три цифры на обратной стороне карты");

            if (string.IsNullOrWhiteSpace(holder) || holder.Trim().Length > 60)
                return new DemoCardResult(false, false, "", "", "Укажите имя владельца карты");

            return new DemoCardResult(true, known.Item2, known.Item1, digits[^4..], "");
        }

        /// <summary>
        /// Проводит платёж (демо) и включает или продлевает тариф. Возвращает сохранённый платёж.
        /// При отказе банка платёж сохраняется со статусом declined, тариф не меняется.
        /// </summary>
        public static async Task<Payment> ChargeAsync(AppDbContext db, User user, Organization org, BillingPlan plan, string period, DemoCardResult card)
        {
            var amount = PriceFor(plan, period);
            var payment = new Payment
            {
                OrganizationId = org.Id,
                UserId = user.Id,
                Plan = plan.Key,
                Period = period,
                Amount = amount,
                Currency = Currency,
                Status = card.Declined ? "declined" : "succeeded",
                Provider = "demo",
                CardBrand = card.Brand,
                CardLast4 = card.Last4,
                Description = $"Подписка «{plan.Name}» на {PeriodName(period)}",
                CreatedAt = DateTime.Now
            };
            db.Payments.Add(payment);

            if (!card.Declined)
                await ApplyPlanAsync(db, org, plan, period, user.Id);

            await db.SaveChangesAsync();
            payment.ReceiptNo = $"CT-{payment.CreatedAt:yyyyMMdd}-{payment.Id:D5}";
            await db.SaveChangesAsync();
            return payment;
        }

        /// <summary>Включает тариф: тот же тариф продлевается, другой — начинается заново с сегодняшнего дня.</summary>
        private static async Task ApplyPlanAsync(AppDbContext db, Organization org, BillingPlan plan, string period, int userId)
        {
            var now = DateTime.Now;
            var current = await GetActiveAsync(db, org.Id);

            if (current != null && current.Plan == plan.Key)
            {
                current.CurrentPeriodEnd = AddPeriod(current.CurrentPeriodEnd > now ? current.CurrentPeriodEnd : now, period);
                current.Period = period;
                current.CancelAtPeriodEnd = false;
                return;
            }

            var grantedOfficial = false;
            if (current != null)
            {
                current.Status = "cancelled";
                current.CurrentPeriodEnd = now;
                grantedOfficial = current.GrantedOfficial;
            }

            if (plan.GrantsOfficial)
            {
                if (!org.IsOfficial)
                {
                    org.IsOfficial = true;
                    grantedOfficial = true;
                }
            }
            else if (grantedOfficial)
            {
                // Переход с «Официальной» на Pro: снимаем статус, который давала подписка.
                RemoveOfficial(org);
                grantedOfficial = false;
            }

            org.Plan = plan.Key;
            if (plan.Key != AiPlan) org.AiEnabled = false; // ИИ входит только в «Официальную»
            db.OrgSubscriptions.Add(new OrgSubscription
            {
                OrganizationId = org.Id,
                Plan = plan.Key,
                Period = period,
                Status = "active",
                StartedAt = now,
                CurrentPeriodEnd = AddPeriod(now, period),
                GrantedOfficial = plan.GrantsOfficial && grantedOfficial,
                CreatedById = userId
            });
        }

        private static void RemoveOfficial(Organization org)
        {
            org.IsOfficial = false;
            if (org.JoinMode == "token")
                org.JoinMode = "request";
        }

        /// <summary>
        /// Обрабатывает подписки, у которых закончился оплаченный период: с включённым продлением
        /// проводит демо-платёж автопродления, без него — завершает подписку и возвращает тариф «Базовый».
        /// Вызывается при старте сервера и при открытии страницы подписки.
        /// </summary>
        public static async Task ExpireDueAsync(AppDbContext db, int? orgId = null)
        {
            var now = DateTime.Now;
            var due = await db.OrgSubscriptions
                .Where(s => s.Status == "active" && s.CurrentPeriodEnd <= now && (orgId == null || s.OrganizationId == orgId))
                .ToListAsync();
            if (due.Count == 0) return;

            foreach (var sub in due)
            {
                var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == sub.OrganizationId);
                var plan = Find(sub.Plan);
                if (org == null || plan == null)
                {
                    sub.Status = "expired";
                    continue;
                }

                var lastCard = await db.Payments
                    .Where(p => p.OrganizationId == org.Id && p.Status == "succeeded" && p.CardLast4 != "")
                    .OrderByDescending(p => p.Id)
                    .Select(p => new { p.CardBrand, p.CardLast4 })
                    .FirstOrDefaultAsync();

                if (!sub.CancelAtPeriodEnd && lastCard != null)
                {
                    // Автопродление: в демо-режиме «списание» всегда успешно. Не больше 24 периодов за раз.
                    for (var i = 0; i < 24 && sub.CurrentPeriodEnd <= now; i++)
                    {
                        var renewal = new Payment
                        {
                            OrganizationId = org.Id,
                            UserId = sub.CreatedById,
                            Plan = plan.Key,
                            Period = sub.Period,
                            Amount = PriceFor(plan, sub.Period),
                            Currency = Currency,
                            Status = "succeeded",
                            Provider = "demo",
                            CardBrand = lastCard.CardBrand,
                            CardLast4 = lastCard.CardLast4,
                            Description = $"Автопродление «{plan.Name}» на {PeriodName(sub.Period)}",
                            CreatedAt = sub.CurrentPeriodEnd
                        };
                        db.Payments.Add(renewal);
                        await db.SaveChangesAsync();
                        renewal.ReceiptNo = $"CT-{renewal.CreatedAt:yyyyMMdd}-{renewal.Id:D5}";
                        sub.CurrentPeriodEnd = AddPeriod(sub.CurrentPeriodEnd, sub.Period);
                    }
                    if (sub.CurrentPeriodEnd > now) continue;
                }

                sub.Status = "expired";
                var otherActive = await db.OrgSubscriptions.AnyAsync(s =>
                    s.OrganizationId == org.Id && s.Id != sub.Id && s.Status == "active" && s.CurrentPeriodEnd > now);
                if (!otherActive)
                {
                    org.Plan = "free";
                    org.AiEnabled = false;
                    if (sub.GrantedOfficial)
                        RemoveOfficial(org);
                }
            }

            await db.SaveChangesAsync();
        }
    }
}
