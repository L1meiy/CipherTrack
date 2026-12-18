using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
    }

    /// <summary>Звонки в каналах организации: окно звонка и серверы для соединения. Сам звонок идёт через ChatHub.</summary>
    [Authorize]
    public class CallsController : Controller
    {
        private readonly ChatService _chat;
        private readonly IceService _ice;

        public CallsController(ChatService chat, IceService ice)
        {
            _chat = chat;
            _ice = ice;
        }

        private int GetUserId() =>
            int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

        public async Task<IActionResult> Room(int id)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null) return RedirectToAction("Index", "Dashboard");
            var channel = await _chat.FindChannelAsync(id);
            if (channel == null || channel.Type == ChatService.DmType || !_chat.CanView(access, channel))
                return RedirectToAction("Index", "Chats");

            Response.Headers.CacheControl = "no-store";
            return View(new CallRoomModel
            {
                ChannelId = channel.Id,
                ChannelName = channel.Name,
                IsPrivate = channel.IsPrivate,
                OrgName = access.Org.Name,
                MeId = access.User.Id,
                MeName = access.User.Name,
                MeAvatar = access.User.AvatarUrl ?? ""
            });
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
