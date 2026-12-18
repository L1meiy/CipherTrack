using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;

namespace CipherTrack.Controllers
{
    public sealed class DmItem
    {
        public int ChannelId { get; init; }
        public int UserId { get; init; }
        public string Name { get; init; } = "";
        public string Avatar { get; init; } = "";
    }

    public sealed class ChatPageModel
    {
        public required ChatAccess Access { get; init; }
        public required List<Channel> Channels { get; init; }
        public required List<DmItem> Dms { get; init; }
        public Channel? Active { get; init; }
        public DmItem? ActiveDm { get; init; }
        public required List<MessageDto> Messages { get; init; }
        public required List<User> Members { get; init; }
        public bool CanWriteActive { get; init; }
    }

    [Authorize]
    public class ChatsController : Controller
    {
        private readonly AppDbContext _db;
        private readonly ChatService _chat;
        private readonly IHubContext<ChatHub> _hub;

        public ChatsController(AppDbContext db, ChatService chat, IHubContext<ChatHub> hub)
        {
            _db = db;
            _chat = chat;
            _hub = hub;
        }

        private int GetUserId() =>
            int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

        public async Task<IActionResult> Index(int? channelId)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");

            var channels = await _chat.GetVisibleChannelsAsync(access);
            var members = await _db.Users.AsNoTracking()
                .Where(u => u.OrgCode == access.Org.InviteCode)
                .OrderBy(u => u.Name)
                .ToListAsync();
            var memberById = members.ToDictionary(m => m.Id);

            var dms = (await _chat.GetDirectChannelsAsync(access))
                .Select(c =>
                {
                    var otherId = ChatService.OtherDmUserId(c, access.User.Id);
                    memberById.TryGetValue(otherId, out var other);
                    return new DmItem { ChannelId = c.Id, UserId = otherId, Name = other?.Name ?? "Бывший участник", Avatar = other?.AvatarUrl ?? "" };
                })
                .OrderBy(d => d.Name)
                .ToList();

            Channel? active = null;
            if (channelId.HasValue)
            {
                var requested = await _chat.FindChannelAsync(channelId.Value);
                if (requested != null && _chat.CanView(access, requested))
                    active = requested;
                else
                    return RedirectToAction("Index");
            }
            active ??= channels.FirstOrDefault();

            var model = new ChatPageModel
            {
                Access = access,
                Channels = channels,
                Dms = dms,
                Active = active,
                ActiveDm = active?.Type == ChatService.DmType ? dms.FirstOrDefault(d => d.ChannelId == active.Id) : null,
                Messages = active == null ? new() : await _chat.GetMessagesAsync(access, active.Id),
                Members = members,
                CanWriteActive = active != null && _chat.CanWriteTo(access, active)
            };

            ViewBag.UserName = access.User.Name;
            ViewBag.IsAdmin = access.IsAdmin;
            ViewBag.HasOrg = true;
            ViewBag.OrgName = access.Org.Name;
            return View(model);
        }

        /// <summary>Открыть (или создать) личный чат с участником.</summary>
        public async Task<IActionResult> Dm(int id)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");

            var channel = await _chat.GetOrCreateDmAsync(access, id);
            return channel == null ? RedirectToAction("Index") : RedirectToAction("Index", new { channelId = channel.Id });
        }

        [HttpPost]
        public async Task<IActionResult> CreateChannel(string name, string category, string type)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");

            var channelName = ChatService.NormalizeChannelName(name);
            if (!access.CanManageChannels || channelName.Length == 0)
                return RedirectToAction("Index");

            var nextOrder = await _db.Channels
                .Where(c => c.OrganizationId == access.Org.Id)
                .Select(c => (int?)c.SortOrder)
                .MaxAsync() ?? 0;

            var channel = new Channel
            {
                Name = channelName,
                Category = string.IsNullOrWhiteSpace(category) ? "Общее" : category.Trim(),
                Type = ChatService.NormalizeChannelType(type),
                SortOrder = nextOrder + 1,
                OrganizationId = access.Org.Id,
                CreatedAt = DateTime.Now
            };

            _db.Channels.Add(channel);
            _db.Logs.Add(new Log { Action = "CREATE_CHANNEL", Details = $"name=\"{channelName}\"", UserId = access.User.Id });
            await _db.SaveChangesAsync();

            return RedirectToAction("Index", new { channelId = channel.Id });
        }

        [HttpPost]
        public async Task<IActionResult> UpdateChannel(int id, string name, string? description, string type, bool isPrivate, string? allowedRoles)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");
            if (!access.CanManageChannels)
                return RedirectToAction("Index", new { channelId = id });

            var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == id && c.OrganizationId == access.Org.Id && c.Type != ChatService.DmType);
            if (channel == null)
                return RedirectToAction("Index");

            var channelName = ChatService.NormalizeChannelName(name);
            var roleNames = access.Roles.Select(r => r.Name).ToHashSet();
            var normalizedAllowedRoles = ChatService.ParseJsonList(allowedRoles).Where(roleNames.Contains).Distinct().ToList();

            if (channelName.Length > 0)
                channel.Name = channelName;
            channel.Description = (description ?? "").Trim();
            channel.Type = ChatService.NormalizeChannelType(type, channel.Type);
            channel.IsPrivate = isPrivate;
            channel.AllowedRolesJson = isPrivate ? JsonSerializer.Serialize(normalizedAllowedRoles) : "[]";

            _db.Logs.Add(new Log { Action = "UPDATE_CHANNEL", Details = $"id={id} name=\"{channel.Name}\"", UserId = access.User.Id });
            await _db.SaveChangesAsync();

            return RedirectToAction("Index", new { channelId = id });
        }

        [HttpPost]
        public async Task<IActionResult> Reorder([FromBody] int[] channelIds)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null || channelIds == null || channelIds.Length == 0)
                return BadRequest();
            if (!access.CanManageChannels)
                return StatusCode(StatusCodes.Status403Forbidden);

            var channels = await _db.Channels
                .Where(c => c.OrganizationId == access.Org.Id && c.Type != ChatService.DmType)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToListAsync();

            var channelMap = channels.ToDictionary(c => c.Id);
            var orderedIds = channelIds.Where(channelMap.ContainsKey).Distinct().ToList();
            orderedIds.AddRange(channels.Where(c => !orderedIds.Contains(c.Id)).Select(c => c.Id));

            for (var i = 0; i < orderedIds.Count; i++)
                channelMap[orderedIds[i]].SortOrder = i + 1;

            await _db.SaveChangesAsync();
            return Ok();
        }

        [HttpPost]
        public async Task<IActionResult> DeleteChannel(int id)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");
            if (!access.CanManageChannels)
                return RedirectToAction("Index");

            var channel = await _db.Channels.FirstOrDefaultAsync(c => c.Id == id && c.OrganizationId == access.Org.Id && c.Type != ChatService.DmType);
            if (channel != null)
            {
                _db.ChatMessages.RemoveRange(_db.ChatMessages.Where(m => m.ChannelId == id));
                await _db.StoredFiles.Where(sf => sf.ChannelId == channel.Id).ExecuteDeleteAsync(); // фото канала больше не нужны
                _db.Channels.Remove(channel);
                _db.Logs.Add(new Log { Action = "DELETE_CHANNEL", Details = $"id={id} name=\"{channel.Name}\"", UserId = access.User.Id });
                await _db.SaveChangesAsync();
            }

            return RedirectToAction("Index");
        }

        // Запасные варианты без JavaScript: основная работа идёт через SignalR (ChatHub).

        [HttpPost]
        public async Task<IActionResult> Send(int channelId, string text)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");

            var message = await _chat.SendAsync(access, channelId, text);
            if (message != null)
                await ChatHub.BroadcastNewAsync(_hub.Clients, _chat, access, channelId, message);

            return RedirectToAction("Index", new { channelId });
        }

        /// <summary>Отправка фото в канал или личку (подпись необязательна). Отвечает JSON: {ok, error}.</summary>
        [HttpPost]
        [RequestSizeLimit(ChatService.MaxImageBytes + 64 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = ChatService.MaxImageBytes + 64 * 1024)]
        public async Task<IActionResult> SendImage(int channelId, string? text, IFormFile? photo)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null) return Json(new { ok = false, error = "Нет доступа" });
            if (photo == null || photo.Length == 0) return Json(new { ok = false, error = "Выбери фото" });
            if (photo.Length > ChatService.MaxImageBytes) return Json(new { ok = false, error = "Фото больше 5 МБ" });

            byte[] data;
            using (var ms = new MemoryStream())
            {
                await photo.CopyToAsync(ms);
                data = ms.ToArray();
            }
            if (ChatService.DetectImageType(data) == null)
                return Json(new { ok = false, error = "Можно отправлять только фото: JPG, PNG, WEBP или GIF" });

            var message = await _chat.SendImageAsync(access, channelId, text, data);
            if (message == null) return Json(new { ok = false, error = "Нет права писать в этот канал" });

            await ChatHub.BroadcastNewAsync(_hub.Clients, _chat, access, channelId, message);
            return Json(new { ok = true, message });
        }

        /// <summary>Отправка файла (kind=file) или голосового (kind=voice). Отвечает JSON: {ok, error}.</summary>
        [HttpPost]
        [RequestSizeLimit(ChatService.MaxFileBytes + 64 * 1024)]
        [RequestFormLimits(MultipartBodyLengthLimit = ChatService.MaxFileBytes + 64 * 1024)]
        public async Task<IActionResult> SendFile(int channelId, string? text, IFormFile? file, string? kind, int duration)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null) return Json(new { ok = false, error = "Нет доступа" });
            if (file == null || file.Length == 0) return Json(new { ok = false, error = "Выбери файл" });
            var isVoice = kind == "voice";
            if (file.Length > (isVoice ? ChatService.MaxVoiceBytes : ChatService.MaxFileBytes))
                return Json(new { ok = false, error = isVoice ? "Голосовое слишком длинное" : "Файл больше 10 МБ" });

            byte[] data;
            using (var ms = new MemoryStream((int)file.Length))
            {
                await file.CopyToAsync(ms);
                data = ms.ToArray();
            }

            var (message, error) = await _chat.SendFileAsync(access, channelId, text, data, file.FileName, isVoice ? "voice" : "file", duration);
            if (message == null) return Json(new { ok = false, error });

            await ChatHub.BroadcastNewAsync(_hub.Clients, _chat, access, channelId, message);
            return Json(new { ok = true, message });
        }

        [HttpPost]
        public async Task<IActionResult> DeleteMessage(int id, int channelId)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access != null && await _chat.DeleteMessageAsync(access, id) is int ch)
                await _hub.Clients.Group(ChatHub.ChannelGroup(ch)).SendAsync("deleted", id);

            return RedirectToAction("Index", new { channelId });
        }

        [HttpPost]
        public async Task<IActionResult> TogglePinMessage(int id, int channelId)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access != null && await _chat.TogglePinAsync(access, id) is { } result)
                await _hub.Clients.Group(ChatHub.ChannelGroup(result.ChannelId)).SendAsync("pinned", id, result.Pinned);

            return RedirectToAction("Index", new { channelId });
        }
    }
}
