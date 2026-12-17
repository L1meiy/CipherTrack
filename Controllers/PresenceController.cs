using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;

namespace CipherTrack.Controllers
{
    /// <summary>Статус присутствия: в сети / не беспокоить / невидимка, и отметка «я тут».</summary>
    [Authorize]
    public class PresenceController : Controller
    {
        private readonly AppDbContext _db;
        private readonly IHubContext<ChatHub> _hub;

        public PresenceController(AppDbContext db, IHubContext<ChatHub> hub)
        {
            _db = db;
            _hub = hub;
        }

        private int UserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

        /// <summary>Пульс со страницы. Саму отметку ставит проверка сессии на каждом запросе.</summary>
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult Ping() => NoContent();

        [HttpPost]
        public async Task<IActionResult> Set(string? mode)
        {
            mode = mode == PresenceTracker.Online ? "" : PresenceTracker.NormalizeMode(mode);
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == UserId);
            if (user == null) return Unauthorized();

            user.PresenceMode = mode;
            await _db.SaveChangesAsync();
            PresenceTracker.SetMode(user.Id, mode);
            await BroadcastAsync(_db, _hub, user.Id, user.OrgCode);
            return Json(new { mode = mode == "" ? PresenceTracker.Online : mode });
        }

        /// <summary>Статусы участников своей организации — чат обновляет по ним список «в сети».</summary>
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Org()
        {
            var orgCode = await _db.Users.AsNoTracking().Where(u => u.Id == UserId).Select(u => u.OrgCode).FirstOrDefaultAsync();
            if (string.IsNullOrWhiteSpace(orgCode)) return Json(new Dictionary<int, string>());

            var ids = await _db.Users.AsNoTracking().Where(u => u.OrgCode == orgCode).Select(u => u.Id).ToListAsync();
            return Json(ids.ToDictionary(id => id, id => id == UserId ? SelfStatus(id) : PresenceTracker.StatusFor(id)));
        }

        /// <summary>Свой статус: невидимку человек видит как «невидимка», а не «не в сети».</summary>
        private static string SelfStatus(int id)
        {
            var mode = PresenceTracker.ModeOf(id);
            return mode == "" ? PresenceTracker.Online : mode;
        }

        /// <summary>Сообщает организации новый статус человека.</summary>
        public static async Task BroadcastAsync(AppDbContext db, IHubContext<ChatHub> hub, int userId, string? orgCode)
        {
            if (string.IsNullOrWhiteSpace(orgCode)) return;
            var orgId = await db.Organizations.AsNoTracking().Where(o => o.InviteCode == orgCode).Select(o => (int?)o.Id).FirstOrDefaultAsync();
            if (orgId == null) return;
            var status = PresenceTracker.StatusFor(userId);
            PresenceTracker.MarkAnnounced(userId, status);
            await hub.Clients.Group(ChatHub.OrgGroup(orgId.Value)).SendAsync("presence", userId, status);
        }
    }
}
