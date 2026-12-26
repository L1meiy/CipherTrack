using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Models;
using CipherTrack.Services;

namespace CipherTrack.Controllers
{
    public sealed class CallRoomModel
    {
        public required int ChannelId { get; init; }
        public required string ChannelName { get; init; }
        public required bool IsPrivate { get; init; }
        public required string OrgName { get; init; }
        public required int MeId { get; init; }
        public required string MeName { get; init; }
        public required string MeAvatar { get; init; }
        public bool MinutesEnabled { get; init; }
        /// <summary>Личный звонок: собеседник.</summary>
        public bool IsDm { get; init; }
        public int PeerId { get; init; }
        public string PeerName { get; init; } = "";
        public string PeerAvatar { get; init; } = "";
    }

    /// <summary>Звонки в каналах организации: окно звонка и серверы для соединения. Сам звонок идёт через ChatHub.</summary>
    [Authorize]
    public class CallsController : Controller
    {
        private readonly ChatService _chat;
        private readonly IceService _ice;
        private readonly AppDbContext _db;

        public CallsController(ChatService chat, IceService ice, AppDbContext db)
        {
            _chat = chat;
            _ice = ice;
            _db = db;
        }

        private int GetUserId() =>
            int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

        public async Task<IActionResult> Room(int id)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null) return RedirectToAction("Index", "Dashboard");
            var channel = await _chat.FindChannelAsync(id);
            if (channel == null || !_chat.CanView(access, channel))
                return RedirectToAction("Index", "Chats");

            var isDm = channel.Type == ChatService.DmType;
            User? peer = null;
            if (isDm)
            {
                var peerId = ChatService.OtherDmUserId(channel, access.User.Id);
                peer = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == peerId);
                if (peer == null) return RedirectToAction("Index", "Chats");
            }

            Response.Headers.CacheControl = "no-store";
            return View(new CallRoomModel
            {
                MinutesEnabled = !isDm && access.Org.AiEnabled && await BillingService.HasAiPlanAsync(_db, access.Org.Id),
                IsDm = isDm,
                PeerId = peer?.Id ?? 0,
                PeerName = peer?.Name ?? "",
                PeerAvatar = peer?.AvatarUrl ?? "",
                ChannelId = channel.Id,
                ChannelName = isDm ? peer!.Name : channel.Name,
                IsPrivate = channel.IsPrivate,
                OrgName = access.Org.Name,
                MeId = access.User.Id,
                MeName = access.User.Name,
                MeAvatar = access.User.AvatarUrl ?? ""
            });
        }

        /// <summary>Позвонить человеку: личная переписка с ним (создаётся при первом звонке) и окно звонка.</summary>
        public async Task<IActionResult> Dm(int id)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null) return RedirectToAction("Index", "Dashboard");
            var channel = await _chat.GetOrCreateDmAsync(access, id);
            if (channel == null) return RedirectToAction("Index", "Chats");
            return Redirect($"/Calls/Room/{channel.Id}");
        }

        /// <summary>STUN/TURN для WebRTC. Только участникам организации; ответ не кэшируется.</summary>
        public async Task<IActionResult> Ice()
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null) return StatusCode(403);
            Response.Headers.CacheControl = "no-store";
            return Json(await _ice.GetAsync());
        }
    }
}
