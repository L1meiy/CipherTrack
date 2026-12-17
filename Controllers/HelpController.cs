using System.Security.Claims;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public class HelpTicketRow
    {
        public int Id { get; set; }
        public string Subject { get; set; } = "";
        public string Status { get; set; } = "open";
        public bool Unread { get; set; }
        public bool Mine { get; set; }
        public string AuthorName { get; set; } = "";
        public string AuthorLogin { get; set; } = "";
        public string LastText { get; set; } = "";
        public int Messages { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class HelpIndexModel
    {
        public string Tab { get; set; } = "updates";
        public List<PlatformNotice> Updates { get; set; } = new();
        public List<HelpTicketRow> Tickets { get; set; } = new();
        /// <summary>Администратор платформы: видит все обращения и отвечает от имени поддержки.</summary>
        public bool IsStaff { get; set; }
        public string Filter { get; set; } = "active";
        public int OpenCount { get; set; }
        public bool CanCreate { get; set; } = true;
    }

    public class HelpMessageRow
    {
        public string Text { get; set; } = "";
        public bool IsStaff { get; set; }
        public bool Mine { get; set; }
        public string AuthorName { get; set; } = "";
        public DateTime CreatedAt { get; set; }
    }

    public class HelpTicketModel
    {
        public SupportTicket Ticket { get; set; } = new();
        public string AuthorName { get; set; } = "";
        public string AuthorLogin { get; set; } = "";
        public List<HelpMessageRow> Messages { get; set; } = new();
        /// <summary>Смотрит сотрудник поддержки (а не автор обращения).</summary>
        public bool StaffView { get; set; }
    }

    /// <summary>
    /// «Обновления и поддержка»: лента объявлений платформы и обращения в поддержку.
    /// Обращение видят только его автор и администраторы платформы.
    /// </summary>
    [Authorize]
    public class HelpController : Controller
    {
        public const int MaxSubject = 120;
        public const int MaxText = 4000;
        public const int MaxActiveTickets = 3;
        private const int MaxMessagesPer10Min = 15;

        private readonly AppDbContext _db;
        private readonly IHubContext<ChatHub> _hub;

        public HelpController(AppDbContext db, IHubContext<ChatHub> hub)
        {
            _db = db;
            _hub = hub;
        }

        public async Task<IActionResult> Index(string? tab, string? filter)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            var model = new HelpIndexModel
            {
                Tab = tab == "support" ? "support" : "updates",
                IsStaff = me.IsPlatformAdmin,
                Filter = filter == "all" ? "all" : "active"
            };

            if (model.Tab == "updates")
            {
                model.Updates = await _db.PlatformNotices.AsNoTracking()
                    .OrderByDescending(n => n.Id).Take(100).ToListAsync();
                return View(model);
            }

            var query = _db.SupportTickets.AsNoTracking().AsQueryable();
            if (!me.IsPlatformAdmin) query = query.Where(t => t.UserId == me.Id);
            if (model.Filter == "active") query = query.Where(t => t.Status != "closed");
            var tickets = await query.OrderByDescending(t => t.UpdatedAt).Take(200).ToListAsync();

            var ids = tickets.Select(t => t.Id).ToList();
            var userIds = tickets.Select(t => t.UserId).Distinct().ToList();
            var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Login }).ToDictionaryAsync(u => u.Id);
            var stats = await _db.SupportMessages.AsNoTracking().Where(m => ids.Contains(m.TicketId))
                .GroupBy(m => m.TicketId)
                .Select(g => new { TicketId = g.Key, Count = g.Count(), LastId = g.Max(m => m.Id) })
                .ToListAsync();
            var lastIds = stats.Select(s => s.LastId).ToList();
            var lastTexts = await _db.SupportMessages.AsNoTracking().Where(m => lastIds.Contains(m.Id))
                .Select(m => new { m.TicketId, m.Text }).ToDictionaryAsync(m => m.TicketId, m => m.Text);
            var counts = stats.ToDictionary(s => s.TicketId, s => s.Count);

            model.Tickets = tickets.Select(t =>
            {
                var mine = t.UserId == me.Id;
                users.TryGetValue(t.UserId, out var author);
                return new HelpTicketRow
                {
                    Id = t.Id,
                    Subject = t.Subject,
                    Status = t.Status,
                    Mine = mine,
                    Unread = mine ? t.UserUnread : t.StaffUnread,
                    AuthorName = author?.Name ?? "Удалённый пользователь",
                    AuthorLogin = author?.Login ?? "",
                    LastText = RichText.Plain(lastTexts.TryGetValue(t.Id, out var txt) ? txt : "", 140),
                    Messages = counts.TryGetValue(t.Id, out var c) ? c : 0,
                    UpdatedAt = t.UpdatedAt
                };
            })
            .OrderByDescending(r => r.Unread).ThenByDescending(r => r.UpdatedAt)
            .ToList();

            model.OpenCount = await _db.SupportTickets.CountAsync(t => t.UserId == me.Id && t.Status != "closed");
            model.CanCreate = model.OpenCount < MaxActiveTickets;
            return View(model);
        }

        public async Task<IActionResult> Ticket(int id)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            var ticket = await _db.SupportTickets.FirstOrDefaultAsync(t => t.Id == id);
            if (ticket == null || !CanSee(me, ticket)) return NotFound();

            var staffView = IsStaffFor(me, ticket);
            if (staffView && ticket.StaffUnread) { ticket.StaffUnread = false; await _db.SaveChangesAsync(); }
            if (!staffView && ticket.UserUnread) { ticket.UserUnread = false; await _db.SaveChangesAsync(); }

            var messages = await _db.SupportMessages.AsNoTracking().Where(m => m.TicketId == id)
                .OrderBy(m => m.Id).ToListAsync();
            var userIds = messages.Select(m => m.UserId).Append(ticket.UserId).Distinct().ToList();
            var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Login }).ToDictionaryAsync(u => u.Id);
            users.TryGetValue(ticket.UserId, out var author);

            return View(new HelpTicketModel
            {
                Ticket = ticket,
                AuthorName = author?.Name ?? "Удалённый пользователь",
                AuthorLogin = author?.Login ?? "",
                StaffView = staffView,
                Messages = messages.Select(m => new HelpMessageRow
                {
                    Text = m.Text,
                    IsStaff = m.IsStaff,
                    Mine = m.UserId == me.Id,
                    // Сотрудники поддержки для пользователя — просто «Поддержка CipherTrack».
                    AuthorName = m.IsStaff && !staffView
                        ? "Поддержка CipherTrack"
                        : users.TryGetValue(m.UserId, out var u) ? u.Name : "Удалённый пользователь",
                    CreatedAt = m.CreatedAt
                }).ToList()
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> NewTicket(string? subject, string? text)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            subject = (subject ?? "").Trim();
            text = (text ?? "").Trim();
            if (subject.Length == 0 || text.Length == 0) return Fail("Укажи тему и опиши вопрос");
            if (subject.Length > MaxSubject) return Fail($"Тема длиннее {MaxSubject} символов");
            if (text.Length > MaxText) return Fail($"Сообщение длиннее {MaxText} символов");
            if (await _db.SupportTickets.CountAsync(t => t.UserId == me.Id && t.Status != "closed") >= MaxActiveTickets)
                return Fail($"Одновременно можно держать открытыми до {MaxActiveTickets} обращений — закрой решённые");
            if (await TooFastAsync(me.Id)) return Fail("Слишком много сообщений подряд. Подожди несколько минут");

            var now = DateTime.Now;
            var ticket = new SupportTicket { UserId = me.Id, Subject = subject, Status = "open", StaffUnread = true, CreatedAt = now, UpdatedAt = now };
            _db.SupportTickets.Add(ticket);
            await _db.SaveChangesAsync();
            _db.SupportMessages.Add(new SupportMessage { TicketId = ticket.Id, UserId = me.Id, Text = text, IsStaff = false, CreatedAt = now });
            _db.Logs.Add(new Log { Action = "SUPPORT_TICKET", Details = $"ticket={ticket.Id}", UserId = me.Id });
            await _db.SaveChangesAsync();

            await NotifyStaffAsync(me.Id, $"Поддержка · {me.Name}", subject, ticket.Id);
            TempData["HelpOk"] = "Обращение отправлено. Ответ придёт сюда и уведомлением";
            return Redirect($"/Help/Ticket/{ticket.Id}");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Reply(int id, string? text)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            var ticket = await _db.SupportTickets.FirstOrDefaultAsync(t => t.Id == id);
            if (ticket == null || !CanSee(me, ticket)) return NotFound();

            text = (text ?? "").Trim();
            if (text.Length == 0) return TicketFail(id, "Сообщение пустое");
            if (text.Length > MaxText) return TicketFail(id, $"Сообщение длиннее {MaxText} символов");
            if (await TooFastAsync(me.Id)) return TicketFail(id, "Слишком много сообщений подряд. Подожди несколько минут");

            var staff = IsStaffFor(me, ticket);
            var now = DateTime.Now;
            _db.SupportMessages.Add(new SupportMessage { TicketId = id, UserId = me.Id, Text = text, IsStaff = staff, CreatedAt = now });
            ticket.UpdatedAt = now;
            if (staff)
            {
                ticket.Status = "answered";
                ticket.UserUnread = true;
            }
            else
            {
                ticket.Status = "open";
                ticket.StaffUnread = true;
            }
            await _db.SaveChangesAsync();

            if (staff)
                await NotifyUserAsync(ticket.UserId, "Ответ поддержки", ticket.Subject, id);
            else
                await NotifyStaffAsync(me.Id, $"Поддержка · {me.Name}", RichText.Plain(text, 120), id);

            return Redirect($"/Help/Ticket/{id}#end");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Close(int id)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            var ticket = await _db.SupportTickets.FirstOrDefaultAsync(t => t.Id == id);
            if (ticket == null || !CanSee(me, ticket)) return NotFound();

            ticket.Status = "closed";
            ticket.StaffUnread = false;
            ticket.UpdatedAt = DateTime.Now;
            _db.Logs.Add(new Log { Action = "SUPPORT_CLOSE", Details = $"ticket={id}", UserId = me.Id });
            await _db.SaveChangesAsync();
            TempData["HelpOk"] = "Обращение закрыто. Если вопрос вернётся — просто напиши в нём снова";
            return Redirect($"/Help/Ticket/{id}");
        }

        // ---------- Вспомогательное ----------

        private static bool CanSee(User me, SupportTicket t) => t.UserId == me.Id || me.IsPlatformAdmin;
        private static bool IsStaffFor(User me, SupportTicket t) => me.IsPlatformAdmin && t.UserId != me.Id;

        private async Task<bool> TooFastAsync(int userId)
        {
            var since = DateTime.Now.AddMinutes(-10);
            return await _db.SupportMessages.CountAsync(m => m.UserId == userId && m.CreatedAt > since) >= MaxMessagesPer10Min;
        }

        private async Task NotifyUserAsync(int userId, string title, string text, int ticketId)
        {
            try
            {
                await _hub.Clients.Group(ChatHub.UserGroup(userId))
                    .SendAsync("support", new { title, text, url = $"/Help/Ticket/{ticketId}", ticketId });
            }
            catch { /* уведомление не обязательно — ответ всё равно виден на странице */ }
        }

        private async Task NotifyStaffAsync(int fromUserId, string title, string text, int ticketId)
        {
            var staff = await _db.Users.AsNoTracking()
                .Where(u => u.IsPlatformAdmin && !u.IsBanned && u.Id != fromUserId)
                .Select(u => u.Id).ToListAsync();
            foreach (var id in staff)
                await NotifyUserAsync(id, title, text, ticketId);
        }

        private IActionResult Fail(string message)
        {
            TempData["HelpErr"] = message;
            return Redirect("/Help/Index?tab=support");
        }

        private IActionResult TicketFail(int id, string message)
        {
            TempData["HelpErr"] = message;
            return Redirect($"/Help/Ticket/{id}");
        }

        private async Task<User?> LoadAsync()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            if (!int.TryParse(claim?.Value, out var id)) return null;
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            return user == null || user.IsBanned ? null : user;
        }
    }
}
