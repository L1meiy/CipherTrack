using System.Security.Claims;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public class ProIndexModel
    {
        public User Me { get; set; } = null!;
        public bool IsPro { get; set; }
        public string Period { get; set; } = "month";
        public List<Payment> Payments { get; set; } = new();
        public int NotesCount { get; set; }
    }

    /// <summary>
    /// Личная подписка CipherTrack Pro: оформление (демо-оплата), отмена продления и настройки Pro-оформления.
    /// Оплата демонстрационная, как и у подписок организаций: только тестовые карты.
    /// </summary>
    [Authorize]
    public class ProController : Controller
    {
        private readonly AppDbContext _db;
        public ProController(AppDbContext db) { _db = db; }

        public async Task<IActionResult> Index(string? period)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            await BillingService.ExpirePersonalAsync(_db, me.Id);

            return View(new ProIndexModel
            {
                Me = me,
                IsPro = BillingService.IsPro(me),
                Period = period == "year" ? "year" : "month",
                Payments = await _db.Payments.AsNoTracking()
                    .Where(p => p.UserId == me.Id && p.Plan == BillingService.PersonalKey)
                    .OrderByDescending(p => p.Id).Take(30).ToListAsync(),
                NotesCount = await _db.UserNotes.CountAsync(n => n.UserId == me.Id)
            });
        }

        public async Task<IActionResult> Checkout(string? period)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            var per = period == "year" ? "year" : "month";
            return View("~/Views/Billing/Checkout.cshtml", CheckoutModel(me, per, "", me.Name));
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Pay(string period, string cardNumber, string cardExp, string cardCvc, string cardName)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            var per = period == "year" ? "year" : "month";

            var card = BillingService.CheckDemoCard(cardNumber, cardExp, cardCvc, cardName);
            if (!card.Valid)
                return View("~/Views/Billing/Checkout.cshtml", CheckoutModel(me, per, card.Error, (cardName ?? "").Trim()));

            var payment = await BillingService.ChargePersonalAsync(_db, me, per, card);
            _db.Logs.Add(new Log
            {
                Action = payment.Status == "succeeded" ? "PRO_PAY" : "PRO_DECLINED",
                Details = $"period={per} amount={payment.Amount} receipt={payment.ReceiptNo}",
                UserId = me.Id
            });
            await _db.SaveChangesAsync();

            if (payment.Status != "succeeded")
                return View("~/Views/Billing/Checkout.cshtml", CheckoutModel(me, per,
                    "Банк отклонил платёж (тестовая карта 4000 0000 0000 0002). Попробуйте другую карту.", (cardName ?? "").Trim()));

            return RedirectToAction("Receipt", "Billing", new { id = payment.Id, fresh = 1 });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel() => await SetRenewAsync(false);

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Resume() => await SetRenewAsync(true);

        private async Task<IActionResult> SetRenewAsync(bool renew)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            if (!BillingService.IsPro(me))
            {
                TempData["ProErr"] = "Pro не активен";
                return RedirectToAction("Index");
            }

            me.ProAutoRenew = renew;
            _db.Logs.Add(new Log { Action = renew ? "PRO_RESUME" : "PRO_CANCEL", Details = $"until={me.ProUntil:yyyy-MM-dd}", UserId = me.Id });
            await _db.SaveChangesAsync();
            TempData["ProOk"] = renew ? "Автопродление включено" : $"Автопродление выключено. Pro действует до {me.ProUntil:dd.MM.yyyy}";
            return RedirectToAction("Index");
        }

        /// <summary>Сохраняет Pro-оформление: стиль имени и цвет интерфейса.</summary>
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveStyle(string? nameStyle, string? accentColor)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            if (!BillingService.IsPro(me))
            {
                TempData["ProErr"] = "Оформление доступно только с Pro";
                return RedirectToAction("Index");
            }

            me.NameStyle = BillingService.SafeNameStyle(nameStyle);
            me.AccentColor = BillingService.SafeAccent(accentColor);
            await _db.SaveChangesAsync();
            TempData["ProOk"] = "Оформление сохранено";
            return RedirectToAction("Index");
        }

        private static BillingCheckoutModel CheckoutModel(User me, string period, string error, string holder) => new()
        {
            Personal = true,
            ProUntil = me.ProUntil,
            Plan = BillingService.PersonalPro,
            Period = period,
            Amount = BillingService.PriceFor(BillingService.PersonalPro, period),
            Error = error,
            Holder = holder
        };

        private async Task<User?> LoadAsync()
        {
            if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id)) return null;
            var me = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            return me == null || me.IsBanned ? null : me;
        }
    }
}
