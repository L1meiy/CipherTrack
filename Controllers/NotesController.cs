using System.Security.Claims;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public class NotesIndexModel
    {
        public List<UserNote> Notes { get; set; } = new();
        public string Query { get; set; } = "";
        public bool IsPro { get; set; }
        public int Total { get; set; }
        public bool LimitReached => !IsPro && Total >= BillingService.FreeNotesLimit;
    }

    /// <summary>Личные заметки. Каждый видит только свои. Без Pro — до 10 заметок.</summary>
    [Authorize]
    public class NotesController : Controller
    {
        public static readonly string[] Colors = { "default", "blue", "green", "yellow", "red", "purple" };
        private const int MaxTitle = 120;
        private const int MaxBody = 10_000;

        private readonly AppDbContext _db;
        public NotesController(AppDbContext db) { _db = db; }

        public async Task<IActionResult> Index(string? q)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            var query = (q ?? "").Trim();
            var all = await _db.UserNotes.AsNoTracking().Where(n => n.UserId == me.Id).ToListAsync();
            var filtered = query.Length == 0
                ? all
                : all.Where(n => n.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || n.Body.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

            return View(new NotesIndexModel
            {
                Notes = filtered.OrderByDescending(n => n.IsPinned).ThenByDescending(n => n.UpdatedAt).ToList(),
                Query = query,
                IsPro = BillingService.IsPro(me),
                Total = all.Count
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(int? id, string? title, string? body, string? color)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");

            title = Clip((title ?? "").Trim(), MaxTitle);
            body = Clip((body ?? "").Trim(), MaxBody);
            color = Colors.Contains(color) ? color! : "default";
            if (title.Length == 0 && body.Length == 0)
            {
                TempData["NotesErr"] = "Пустую заметку сохранять не будем";
                return RedirectToAction("Index");
            }

            if (id is > 0)
            {
                var note = await _db.UserNotes.FirstOrDefaultAsync(n => n.Id == id && n.UserId == me.Id);
                if (note == null) return NotFound();
                note.Title = title;
                note.Body = body;
                note.Color = color;
                note.UpdatedAt = DateTime.Now;
                TempData["NotesOk"] = "Заметка сохранена";
            }
            else
            {
                var count = await _db.UserNotes.CountAsync(n => n.UserId == me.Id);
                if (!BillingService.IsPro(me) && count >= BillingService.FreeNotesLimit)
                {
                    TempData["NotesErr"] = $"Без Pro можно хранить до {BillingService.FreeNotesLimit} заметок. Оформи CipherTrack Pro, чтобы снять ограничение.";
                    return RedirectToAction("Index");
                }
                _db.UserNotes.Add(new UserNote { UserId = me.Id, Title = title, Body = body, Color = color });
                TempData["NotesOk"] = "Заметка создана";
            }

            await _db.SaveChangesAsync();
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Pin(int id)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            var note = await _db.UserNotes.FirstOrDefaultAsync(n => n.Id == id && n.UserId == me.Id);
            if (note == null) return NotFound();
            note.IsPinned = !note.IsPinned;
            await _db.SaveChangesAsync();
            return RedirectToAction("Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var me = await LoadAsync();
            if (me == null) return RedirectToAction("Login", "Auth");
            var deleted = await _db.UserNotes.Where(n => n.Id == id && n.UserId == me.Id).ExecuteDeleteAsync();
            if (deleted > 0) TempData["NotesOk"] = "Заметка удалена";
            return RedirectToAction("Index");
        }

        private static string Clip(string value, int max) => value.Length > max ? value.Substring(0, max) : value;

        private async Task<User?> LoadAsync()
        {
            if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id)) return null;
            var me = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
            return me == null || me.IsBanned ? null : me;
        }
    }
}
