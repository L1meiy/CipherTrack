using System.Security.Claims;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public class BillingIndexModel
    {
        public Organization? Org { get; set; }
        public bool CanManage { get; set; }
        public OrgSubscription? Active { get; set; }
        public List<Payment> Payments { get; set; } = new();
        public string Period { get; set; } = "month";
    }

    public class BillingCheckoutModel
    {
        public Organization? Org { get; set; }
        /// <summary>Оплата личного CipherTrack Pro, а не подписки организации.</summary>
        public bool Personal { get; set; }
        public DateTime? ProUntil { get; set; }
        public BillingPlan Plan { get; set; } = null!;
        public string Period { get; set; } = "month";
        public decimal Amount { get; set; }
        public OrgSubscription? Active { get; set; }
        public string Error { get; set; } = "";
        public string Holder { get; set; } = "";
    }

    public class BillingReceiptModel
    {
        public Payment Payment { get; set; } = null!;
        public string OrgName { get; set; } = "";
        public string PayerName { get; set; } = "";
        public DateTime? PeriodEnd { get; set; }
        public bool Fresh { get; set; }
    }

    public class BillingAllModel
    {
        public List<(Payment Payment, string OrgName)> Payments { get; set; } = new();
        public decimal Revenue30 { get; set; }
        public decimal RevenueTotal { get; set; }
        public int ActiveSubs { get; set; }
        public decimal Mrr { get; set; }
        public int Declined30 { get; set; }
    }

    /// <summary>
    /// Подписки организаций и демо-оплата. Покупать и отменять может админ организации или её владелец;
    /// остальные участники видят только текущий тариф. Список всех платежей — только админам платформы.
    /// </summary>
    [Authorize]
    public class BillingController : Controller
    {
        private readonly AppDbContext _db;
        public BillingController(AppDbContext db) { _db = db; }

        public async Task<IActionResult> Index(string? period)
        {
            var (me, org) = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            var model = new BillingIndexModel { Org = org, Period = period == "year" ? "year" : "month" };
            if (org != null)
            {
                await BillingService.ExpireDueAsync(_db, org.Id);
                model.CanManage = CanManage(me, org);
                model.Active = await BillingService.GetActiveAsync(_db, org.Id);
                if (model.CanManage)
                    model.Payments = await _db.Payments.AsNoTracking()
                        .Where(p => p.OrganizationId == org.Id)
                        .OrderByDescending(p => p.Id).Take(50).ToListAsync();
            }
            return View(model);
        }

        public async Task<IActionResult> Checkout(string? plan, string? period)
        {
            var (me, org) = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            if (org == null || !CanManage(me, org)) return Fail("Оплачивать подписку может только администратор организации");

            var p = BillingService.Find(plan);
            if (p == null || p.Key == "free") return Fail("Выберите платный тариф");
            var per = period == "year" ? "year" : "month";

            return View(new BillingCheckoutModel
            {
                Org = org,
                Plan = p,
                Period = per,
                Amount = BillingService.PriceFor(p, per),
                Active = await BillingService.GetActiveAsync(_db, org.Id),
                Holder = me.Name
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Pay(string plan, string period, string cardNumber, string cardExp, string cardCvc, string cardName)
        {
            var (me, org) = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            if (org == null || !CanManage(me, org)) return Fail("Оплачивать подписку может только администратор организации");

            var p = BillingService.Find(plan);
            if (p == null || p.Key == "free") return Fail("Выберите платный тариф");
            var per = period == "year" ? "year" : "month";

            var card = BillingService.CheckDemoCard(cardNumber, cardExp, cardCvc, cardName);
            if (!card.Valid)
            {
                // Данные карты обратно в форму не возвращаем: пользователь вводит их заново.
                return View("Checkout", new BillingCheckoutModel
                {
                    Org = org, Plan = p, Period = per,
                    Amount = BillingService.PriceFor(p, per),
                    Active = await BillingService.GetActiveAsync(_db, org.Id),
                    Error = card.Error,
                    Holder = (cardName ?? "").Trim()
                });
            }

            var payment = await BillingService.ChargeAsync(_db, me, org, p, per, card);
            _db.Logs.Add(new Log
            {
                Action = payment.Status == "succeeded" ? "BILLING_PAY" : "BILLING_DECLINED",
                Details = $"org=\"{org.Name}\" plan={p.Key} period={per} amount={payment.Amount} receipt={payment.ReceiptNo}",
                UserId = me.Id
            });
            await _db.SaveChangesAsync();

            if (payment.Status != "succeeded")
            {
                return View("Checkout", new BillingCheckoutModel
                {
                    Org = org, Plan = p, Period = per,
                    Amount = BillingService.PriceFor(p, per),
                    Active = await BillingService.GetActiveAsync(_db, org.Id),
                    Error = "Банк отклонил платёж (тестовая карта 4000 0000 0000 0002). Попробуйте другую карту.",
                    Holder = (cardName ?? "").Trim()
                });
            }

            return RedirectToAction("Receipt", new { id = payment.Id, fresh = 1 });
        }

        public async Task<IActionResult> Receipt(int id, int fresh = 0)
        {
            var (me, org) = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            var payment = await _db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
            var personal = payment != null && payment.Plan == BillingService.PersonalKey && payment.OrganizationId == 0;
            var allowed = payment != null && (me.IsPlatformAdmin
                || (personal && payment.UserId == me.Id)
                || (!personal && org != null && payment.OrganizationId == org.Id && CanManage(me, org)));
            if (!allowed) return Fail("Чек не найден");

            var payerUser = await _db.Users.AsNoTracking().Where(u => u.Id == payment!.UserId)
                .Select(u => new { u.Name, u.ProUntil }).FirstOrDefaultAsync();
            string orgName;
            DateTime? periodEnd;
            if (personal)
            {
                orgName = "Личная подписка";
                periodEnd = payerUser?.ProUntil > DateTime.Now ? payerUser.ProUntil : null;
            }
            else
            {
                orgName = await _db.Organizations.Where(o => o.Id == payment!.OrganizationId).Select(o => o.Name).FirstOrDefaultAsync() ?? "Удалённая организация";
                var active = await BillingService.GetActiveAsync(_db, payment!.OrganizationId);
                periodEnd = active?.Plan == payment.Plan ? active.CurrentPeriodEnd : null;
            }

            return View(new BillingReceiptModel
            {
                Payment = payment!,
                OrgName = orgName,
                PayerName = payerUser?.Name ?? "",
                PeriodEnd = periodEnd,
                Fresh = fresh == 1 && payment!.Status == "succeeded"
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel() => await SetRenewAsync(false);

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Resume() => await SetRenewAsync(true);

        private async Task<IActionResult> SetRenewAsync(bool renew)
        {
            var (me, org) = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            if (org == null || !CanManage(me, org)) return Fail("Нет прав на управление подпиской");

            var sub = await BillingService.GetActiveAsync(_db, org.Id);
            if (sub == null) return Fail("Активной подписки нет");

            sub.CancelAtPeriodEnd = !renew;
            _db.Logs.Add(new Log
            {
                Action = renew ? "BILLING_RESUME" : "BILLING_CANCEL",
                Details = $"org=\"{org.Name}\" plan={sub.Plan}",
                UserId = me.Id
            });
            await _db.SaveChangesAsync();

            TempData["BillingOk"] = renew
                ? "Автопродление включено"
                : $"Автопродление выключено. Тариф действует до {sub.CurrentPeriodEnd:dd.MM.yyyy}";
            return RedirectToAction("Index");
        }

        /// <summary>Все платежи платформы — только для администрации платформы.</summary>
        public async Task<IActionResult> All()
        {
            var (me, _) = await LoadAsync();
            if (me == null || !me.IsPlatformAdmin) return NotFound();

            await BillingService.ExpireDueAsync(_db);
            await BillingService.ExpirePersonalAsync(_db);
            var payments = await _db.Payments.AsNoTracking().OrderByDescending(p => p.Id).Take(300).ToListAsync();
            var orgNames = await _db.Organizations.AsNoTracking().ToDictionaryAsync(o => o.Id, o => o.Name);
            var payerIds = payments.Where(p => p.Plan == BillingService.PersonalKey).Select(p => p.UserId).Distinct().ToList();
            var payerNames = await _db.Users.AsNoTracking().Where(u => payerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name);
            var nowPro = DateTime.Now;
            var proUsers = await _db.Users.AsNoTracking().Where(u => u.ProUntil != null && u.ProUntil > nowPro)
                .Select(u => new { u.ProPeriod, u.ProAutoRenew }).ToListAsync();
            var since = DateTime.Now.AddDays(-30);
            var allSucceeded = await _db.Payments.AsNoTracking().Where(p => p.Status == "succeeded").Select(p => new { p.Amount, p.CreatedAt }).ToListAsync();
            var now = DateTime.Now;
            var active = await _db.OrgSubscriptions.AsNoTracking().Where(s => s.Status == "active" && s.CurrentPeriodEnd > now).ToListAsync();

            return View(new BillingAllModel
            {
                Payments = payments.Select(p => (p,
                    p.Plan == BillingService.PersonalKey
                        ? "Личный Pro · " + (payerNames.TryGetValue(p.UserId, out var pn) ? pn : "удалённый пользователь")
                        : orgNames.TryGetValue(p.OrganizationId, out var n) ? n : "Удалённая организация")).ToList(),
                RevenueTotal = allSucceeded.Sum(p => p.Amount),
                Revenue30 = allSucceeded.Where(p => p.CreatedAt >= since).Sum(p => p.Amount),
                ActiveSubs = active.Count + proUsers.Count,
                Mrr = active.Sum(s =>
                {
                    var plan = BillingService.Find(s.Plan);
                    if (plan == null) return 0m;
                    return s.Period == "year" ? Math.Round(plan.YearPrice / 12m, 2) : plan.MonthPrice;
                }) + proUsers.Where(u => u.ProAutoRenew).Sum(u => u.ProPeriod == "year"
                    ? Math.Round(BillingService.PersonalPro.YearPrice / 12m, 2)
                    : BillingService.PersonalPro.MonthPrice),
                Declined30 = payments.Count(p => p.Status == "declined" && p.CreatedAt >= since)
            });
        }

        private IActionResult Fail(string message)
        {
            TempData["BillingErr"] = message;
            return RedirectToAction("Index");
        }

        private static bool CanManage(User me, Organization org) => me.IsAdmin || org.OwnerId == me.Id;

        private async Task<(User? Me, Organization? Org)> LoadAsync()
        {
            if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id)) return (null, null);
            var me = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (me == null || me.IsBanned) return (null, null);
            var org = string.IsNullOrWhiteSpace(me.OrgCode) ? null : await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == me.OrgCode);
            return (me, org);
        }
    }
}
