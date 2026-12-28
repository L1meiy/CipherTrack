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
        /// <summary>Последнее сообщение, непрочитанные и упоминания по каждому каналу и личке.</summary>
        public Dictionary<int, ChatListInfo> Info { get; init; } = new();
        /// <summary>Кто видит открытый канал (для панели «О канале»).</summary>
        public List<int> ChannelMemberIds { get; init; } = new();
        public List<MessageDto> Files { get; init; } = new();
        public Dictionary<int, string> Departments { get; init; } = new();
        /// <summary>До какого сообщения был прочитан канал до открытия — отсюда «Новые сообщения».</summary>
        public int LastReadId { get; init; }
        public bool DeferredHistory { get; init; }
        public bool Muted { get; init; }
        public int OpenThread { get; init; }
        public Dictionary<string, int> Emoji { get; init; } = new();
        public int JumpTo { get; init; }
    }

    public sealed class ChatSearchModel
    {
        public required ChatAccess Access { get; init; }
        public string Query { get; init; } = "";
        public int? ChannelId { get; init; }
        public int? FromId { get; init; }
        public string Period { get; init; } = "all";
        public bool Files { get; init; }
        public string Sort { get; init; } = "new";
        public List<SearchHit> Hits { get; init; } = new();
        public List<Channel> Channels { get; init; } = new();
        public List<User> Members { get; init; } = new();
        public bool Searched { get; init; }
    }

    public sealed class ChatNewModel
    {
        public required ChatAccess Access { get; init; }
        public List<User> Members { get; init; } = new();
        public Dictionary<int, string> Departments { get; init; } = new();
        public List<int> Preselected { get; init; } = new();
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

        public async Task<IActionResult> Index(int? channelId, int? m, int? thread, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // SQLite открывает соединение синхронно. Переиспользуем его для серии запросов
            // одного экрана, закрытие выполняет DbContext в конце запроса.
            if (_db.Database.IsSqlite()) _db.Database.OpenConnection();
            var access = await _chat.GetAccessAsync(GetUserId(), cancellationToken);
            if (access == null)
                return RedirectToAction("Index", "Dashboard");

            var channels = await _chat.GetVisibleChannelsAsync(access, cancellationToken);
            var members = await _db.Users.AsNoTracking()
                .Where(u => u.OrgCode == access.Org.InviteCode)
                .OrderBy(u => u.Name)
                .Select(u => new User
                {
                    Id = u.Id, Name = u.Name, Login = u.Login, AvatarUrl = u.AvatarUrl, BannerColor = u.BannerColor,
                    Role = u.Role, RolesJson = u.RolesJson, ExtraPermsJson = u.ExtraPermsJson, IsAdmin = u.IsAdmin,
                    IsBanned = u.IsBanned, Status = u.Status, StatusUntil = u.StatusUntil, DepartmentId = u.DepartmentId, CreatedAt = u.CreatedAt,
                    ProUntil = u.ProUntil, NameStyle = u.NameStyle
                })
                .ToListAsync(cancellationToken);
            var memberById = members.ToDictionary(m => m.Id);

            var direct = await _chat.GetDirectChannelsAsync(access, cancellationToken);
            var dms = direct
                .Select(c =>
                {
                    var otherId = ChatService.OtherDmUserId(c, access.User.Id);
                    memberById.TryGetValue(otherId, out var other);
                    return new DmItem { ChannelId = c.Id, UserId = otherId, Name = other?.Name ?? "Бывший участник", Avatar = other?.AvatarUrl ?? "" };
                })
                .ToList();

            Channel? active = null;
            if (channelId.HasValue)
            {
                var requested = channels.Concat(direct).FirstOrDefault(c => c.Id == channelId.Value);
                if (requested != null && _chat.CanView(access, requested))
                    active = requested;
                else
                    return RedirectToAction("Index");
            }
            active ??= channels.FirstOrDefault();

            // Кэш никогда не определяет доступ. Список разрешённых чатов уже получен с сервера.
            // При переходе к старому сообщению или треду всегда загружаем нужный фрагмент сразу.
            var deferred = active != null && m.GetValueOrDefault() == 0 && thread.GetValueOrDefault() == 0 &&
                Request.Cookies["ct-chat-warm"]?.Split('.').Contains(active.Id.ToString()) == true &&
                User.HasClaim(c => c.Type == "ChatSession");
            var info = deferred ? new Dictionary<int, ChatListInfo>() :
                await _chat.ListInfoAsync(access, channels.Select(c => c.Id).Concat(dms.Select(d => d.ChannelId)).ToList(), cancellationToken);
            // Последние сверху — как в мессенджерах.
            dms = dms.OrderByDescending(d => info.TryGetValue(d.ChannelId, out var i) && i.LastAt != null ? i.LastAt : DateTime.MinValue).ThenBy(d => d.Name).ToList();
            var lastRead = active != null && info.TryGetValue(active.Id, out var ai) ? ai.LastReadId : 0;
            if (active != null)
            {
                if (info.TryGetValue(active.Id, out var cur)) { cur.Unread = 0; cur.Mention = false; }
            }

            // Открыть тред из уведомления или поиска: ответ ведёт к своему корню.
            var jump = m ?? 0;
            var openThread = thread ?? 0;
            if (active != null && jump > 0)
            {
                var target = await _db.ChatMessages.AsNoTracking().Where(x => x.Id == jump && x.ChannelId == active.Id).Select(x => new { x.ParentId }).FirstOrDefaultAsync(cancellationToken);
                if (target == null) jump = 0;
                else if (target.ParentId is int root) { openThread = root; jump = root; }
            }

            var memberIds = new List<int>();
            if (active != null)
            {
                memberIds = active.Type == ChatService.DmType
                    ? active.DmKey.Split(':').Select(int.Parse).ToList()
                    : members.Where(u => !u.IsBanned && _chat.CanView(new ChatAccess(u, access.Org, access.Roles, OrgMembership.ForUser(access.Roles, u)), active)).Select(u => u.Id).ToList();
            }

            var departments = await _db.OrgDepartments.AsNoTracking().Where(d => d.OrganizationId == access.Org.Id).ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);

            var model = new ChatPageModel
            {
                Access = access,
                Channels = channels,
                Dms = dms,
                Active = active,
                ActiveDm = active?.Type == ChatService.DmType ? dms.FirstOrDefault(d => d.ChannelId == active.Id) : null,
                DeferredHistory = deferred,
                Messages = active == null || deferred ? new() : await _chat.GetMessagesAsync(access, active.Id, around: jump > 0 ? jump : null, cancellationToken: cancellationToken),
                Members = members,
                Emoji = await _db.OrgImages.Where(i => i.OrganizationId == access.Org.Id && i.Slot > 0)
                    .Select(i => new { i.Name, i.Id }).ToDictionaryAsync(i => i.Name, i => i.Id, cancellationToken),
                CanWriteActive = active != null && _chat.CanWriteTo(access, active),
                Info = info,
                ChannelMemberIds = memberIds,
                Files = active == null ? new() : await _chat.RecentFilesAsync(access, active.Id, cancellationToken: cancellationToken),
                Departments = departments,
                LastReadId = lastRead,
                Muted = active != null && info.TryGetValue(active.Id, out var mi) && mi.Muted,
                OpenThread = openThread,
                JumpTo = jump
            };

            if (active != null && await _chat.ReadNotesAsync(access.User.Id, channelId: active.Id))
                await _hub.Clients.Group(ChatHub.UserGroup(access.User.Id)).SendAsync("bell");

            if (!deferred && active != null && info[active.Id].LastMessageId > lastRead)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _chat.MarkReadAsync(access, active);
            }

            ViewBag.UserName = access.User.Name;
            ViewBag.IsAdmin = access.IsAdmin;
            ViewBag.HasOrg = true;
            ViewBag.OrgName = access.Org.Name;
            return View(model);
        }

        // Резервный путь, если WebSocket ещё не поднялся после сна.
        [HttpGet]
        public async Task<IActionResult> Sync(int organizationId, int channelId, int around, CancellationToken cancellationToken)
        {
            var access = await _chat.GetAccessAsync(GetUserId(), cancellationToken);
            if (access == null || access.Org.Id != organizationId) return StatusCode(403);
            var snapshot = await _chat.SnapshotAsync(access, channelId, around, cancellationToken);
            return snapshot == null ? StatusCode(403) : Json(snapshot);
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

        /// <summary>Тред сообщения: корень и ответы (JSON для боковой панели).</summary>
        [HttpGet]
        public async Task<IActionResult> Thread(int id)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null) return Json(new { ok = false, error = "Нет доступа" });
            var thread = await _chat.GetThreadAsync(access, id);
            if (thread == null) return Json(new { ok = false, error = "Сообщение удалено или недоступно" });
            var channel = await _chat.FindChannelAsync(thread.Value.Root.ChannelId);
            if (await _chat.ReadNotesAsync(access.User.Id, threadId: id))
                await _hub.Clients.Group(ChatHub.UserGroup(access.User.Id)).SendAsync("bell");
            return Json(new { ok = true, root = thread.Value.Root, replies = thread.Value.Replies, canWrite = channel != null && _chat.CanWriteTo(access, channel) });
        }

        /// <summary>Включить или выключить уведомления канала для себя.</summary>
        [HttpPost]
        public async Task<IActionResult> Mute(int channelId, bool muted)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            var channel = await _chat.FindChannelAsync(channelId);
            if (access == null || channel == null || !await _chat.SetMutedAsync(access, channel, muted))
                return Json(new { ok = false, error = "Нет доступа к каналу" });
            return Json(new { ok = true, muted });
        }

        /// <summary>Поиск сообщений по всем доступным каналам и личным перепискам.</summary>
        [HttpGet]
        public async Task<IActionResult> Search(string? q, int? channel, int? from, string? period, bool files = false, string? sort = null)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");

            period = period is "day" or "week" or "month" ? period : "all";
            sort = sort == "old" ? "old" : "new";
            var searched = !string.IsNullOrWhiteSpace(q) || from != null || files;
            var model = new ChatSearchModel
            {
                Access = access,
                Query = (q ?? "").Trim(),
                ChannelId = channel,
                FromId = from,
                Period = period,
                Files = files,
                Sort = sort,
                Searched = searched,
                Hits = searched ? await _chat.SearchAsync(access, q, channel, from, period, files, sort) : new(),
                Channels = await _chat.GetVisibleChannelsAsync(access),
                Members = await _db.Users.AsNoTracking().Where(u => u.OrgCode == access.Org.InviteCode).OrderBy(u => u.Name).ToListAsync()
            };
            ViewBag.UserName = access.User.Name;
            ViewBag.IsAdmin = access.IsAdmin;
            ViewBag.HasOrg = true;
            ViewBag.OrgName = access.Org.Name;
            return View(model);
        }

        /// <summary>«Новое сообщение»: выбрать одного или нескольких людей и написать им лично.</summary>
        [HttpGet]
        public async Task<IActionResult> New(int? to)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");
            var model = new ChatNewModel
            {
                Access = access,
                Members = await _db.Users.AsNoTracking().Where(u => u.OrgCode == access.Org.InviteCode && u.Id != access.User.Id && !u.IsBanned).OrderBy(u => u.Name).ToListAsync(),
                Departments = await _db.OrgDepartments.AsNoTracking().Where(d => d.OrganizationId == access.Org.Id).ToDictionaryAsync(d => d.Id, d => d.Name),
                Preselected = to is int t ? new List<int> { t } : new()
            };
            ViewBag.UserName = access.User.Name;
            ViewBag.IsAdmin = access.IsAdmin;
            ViewBag.HasOrg = true;
            ViewBag.OrgName = access.Org.Name;
            return View(model);
        }

        public const int MaxRecipients = 20;

        [HttpPost]
        [ActionName("New")]
        public async Task<IActionResult> NewPost(int[]? to, string? text)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");

            var ids = (to ?? Array.Empty<int>()).Where(id => id != access.User.Id).Distinct().Take(MaxRecipients).ToList();
            if (ids.Count == 0)
            {
                TempData["ChatErr"] = "Выбери, кому написать";
                return RedirectToAction("New");
            }
            if (ids.Count > 1 && string.IsNullOrWhiteSpace(text))
            {
                TempData["ChatErr"] = "Напиши сообщение — оно уйдёт каждому лично";
                return RedirectToAction("New");
            }

            int? first = null;
            foreach (var id in ids)
            {
                var channel = await _chat.GetOrCreateDmAsync(access, id);
                if (channel == null) continue;
                first ??= channel.Id;
                if (string.IsNullOrWhiteSpace(text)) continue;
                var message = await _chat.SendAsync(access, channel.Id, text);
                if (message != null)
                    await ChatHub.BroadcastNewAsync(_hub.Clients, _chat, access, channel.Id, message);
            }
            if (first == null)
            {
                TempData["ChatErr"] = "Этих людей нет в организации";
                return RedirectToAction("New");
            }
            if (ids.Count > 1) TempData["ChatOk"] = $"Отправлено лично: {ids.Count}";
            return RedirectToAction("Index", new { channelId = first });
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
                await _db.MessageReactions.Where(r => _db.ChatMessages.Any(m => m.Id == r.MessageId && m.ChannelId == id)).ExecuteDeleteAsync();
                await _db.Notifications.Where(n => n.ChannelId == id).ExecuteDeleteAsync();
                _db.ChatMessages.RemoveRange(_db.ChatMessages.Where(m => m.ChannelId == id));
                await _db.StoredFiles.Where(sf => sf.ChannelId == channel.Id).ExecuteDeleteAsync(); // фото канала больше не нужны
                await _db.ChannelReads.Where(r => r.ChannelId == channel.Id).ExecuteDeleteAsync();
                _db.Channels.Remove(channel);
                _db.Logs.Add(new Log { Action = "DELETE_CHANNEL", Details = $"id={id} name=\"{channel.Name}\"", UserId = access.User.Id });
                await _db.SaveChangesAsync();
            }

            return RedirectToAction("Index");
        }

        // Запасные варианты без JavaScript: основная работа идёт через SignalR (ChatHub).

        [HttpPost]
        public async Task<IActionResult> Send(int channelId, string text, int? parentId)
        {
            var access = await _chat.GetAccessAsync(GetUserId());
            if (access == null)
                return RedirectToAction("Index", "Dashboard");

            var message = await _chat.SendAsync(access, channelId, text, parentId > 0 ? parentId : null);
            if (message != null)
                await ChatHub.BroadcastNewAsync(_hub.Clients, _chat, access, channelId, message);

            return RedirectToAction("Index", parentId > 0 ? (object)new { channelId, thread = parentId } : new { channelId });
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
            if (access != null && await _chat.DeleteMessageAsync(access, id) is { } deleted)
                await _hub.Clients.Group(ChatHub.ChannelGroup(deleted.ChannelId)).SendAsync("deleted", id, deleted.ParentId);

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
