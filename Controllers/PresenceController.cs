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
            await BroadcastAsync(_db, _hub.Clients, user.Id);
            return Json(new { mode = mode == "" ? PresenceTracker.Online : mode });
        }

        /// <summary>Статусы участников открытой организации — чат обновляет по ним список «в сети».</summary>
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Org()
        {
            var me = UserId;
            var ids = await _db.OrgMembers.AsNoTracking()
                .Where(m => _db.Users.Any(u => u.Id == me && u.OrgCode == m.Organization!.InviteCode))
                .Select(m => m.UserId).ToListAsync();
            return Json(ids.Append(me).Distinct().ToDictionary(id => id, id => id == UserId ? SelfStatus(id) : PresenceTracker.StatusFor(id)));
        }

        /// <summary>Свой статус: невидимку человек видит как «невидимка», а не «не в сети».</summary>
        private static string SelfStatus(int id)
        {
            var mode = PresenceTracker.ModeOf(id);
            return mode == "" ? PresenceTracker.Online : mode;
        }

        /// <summary>Сообщает новый статус человека всем его организациям, какая бы из них ни была у него открыта.</summary>
        public static async Task BroadcastAsync(AppDbContext db, IHubClients<IClientProxy> clients, int userId, CancellationToken ct = default)
        {
            var status = PresenceTracker.StatusFor(userId);
            PresenceTracker.MarkAnnounced(userId, status);
            var orgs = await db.OrgMembers.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.OrganizationId).ToListAsync(ct);
            if (orgs.Count > 0)
                await clients.Groups(orgs.Select(ChatHub.OrgGroup).ToList()).SendAsync("presence", userId, status, ct);
        }
    }
}
