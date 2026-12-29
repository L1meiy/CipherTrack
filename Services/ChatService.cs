using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Controllers;
using CipherTrack.Models;

namespace CipherTrack.Services
{
    /// <summary>
    /// Пользователь, организация и его права в ней. Права берутся из членства (Member), а не из User:
    /// в User лежат права открытой сейчас организации, а канал или звонок могут быть из другой.
    /// </summary>
    public sealed record ChatAccess(User User, OrgMember Member, Organization Org, List<OrgRole> Roles, List<string> Permissions)
    {
        public bool IsAdmin => Member.IsAdmin;
        public List<string> UserRoles { get; } = BuildUserRoles(Member);

        public bool Can(params string[] variants) =>
            IsAdmin || Permissions.Any(p =>
                p.StartsWith("Все права", StringComparison.OrdinalIgnoreCase) ||
                variants.Any(v => string.Equals(p, v, StringComparison.OrdinalIgnoreCase)));

        public bool CanReadChannels => Can("Читать", "Читать каналы");
        public bool CanWrite => Can("Писать", "Писать в каналах");
        public bool CanManageChannels => Can("Создавать каналы");
        public bool CanDeleteMessages => Can("Удалять", "Удалять сообщения");
        public bool CanPinMessages => Can("Закреплять посты");
        public bool CanKickMembers => Can("Кикать участников");
        public bool CanManageRoles => Can("Управлять ролями");

        private static List<string> BuildUserRoles(OrgMember member)
        {
            var roles = ChatService.ParseJsonList(member.RolesJson);
            if (!string.IsNullOrWhiteSpace(member.Role) && !roles.Contains(member.Role))
                roles.Insert(0, member.Role);
            return roles;
        }
    }

    public sealed record MessageDto(
        int Id, int ChannelId, int UserId, string Name, string Avatar, string Role, string RoleColor,
        string Text, string CreatedAt, string Time, bool Pinned, bool Pro = false, string NameStyle = "", string Image = "",
        string File = "", string FileKind = "", string FileName = "", int FileSize = 0, int Duration = 0,
        int ParentId = 0, int Replies = 0, string LastReply = "",
        bool Edited = false, List<ReactionDto>? Reactions = null);

    /// <summary>Реакция под сообщением: кто её поставил, по порядку.</summary>
    public sealed record ReactionDto(string Emoji, List<int> Users);

    /// <summary>Строка списка чатов: последнее сообщение, непрочитанные и упоминания.</summary>
    public sealed class ChatListInfo
    {
        public int ChannelId { get; init; }
        public string LastAuthor { get; set; } = "";
        public int LastAuthorId { get; set; }
        public string LastText { get; set; } = "";
        public DateTime? LastAt { get; set; }
        public int Unread { get; set; }
        public bool Mention { get; set; }
        public bool Muted { get; set; }
        public int LastMessageId { get; set; }
        public int LastReadId { get; set; }
    }

    /// <summary>Найденное сообщение для страницы поиска.</summary>
    public sealed record SearchHit(MessageDto Message, int ChannelId, string ChannelName, bool IsDm, int RootId);

    /// <summary>
    /// Кто сейчас в сети. «В сети» — человек что-то делал в приложении (открывал страницы, окно на экране)
    /// за последние <see cref="ActiveWindow"/>. Подключён, но окно свёрнуто/вкладка скрыта давно — «отошёл».
    /// Нет ни подключения, ни активности — «не в сети». Режимы: "" — обычный, "dnd" — не беспокоить, "invisible" — для других не в сети.
    /// </summary>
    public static class PresenceTracker
    {
        public const string Online = "online", Idle = "idle", Dnd = "dnd", Invisible = "invisible", Offline = "offline";
        public static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(2.5);

        private static readonly ConcurrentDictionary<int, int> Connections = new();
        private static readonly ConcurrentDictionary<int, DateTime> LastActive = new();
        private static readonly ConcurrentDictionary<int, string> Modes = new();
        /// <summary>Последний статус, который мы сообщили организациям человека, — чтобы рассылать только изменения.</summary>
        private static readonly ConcurrentDictionary<int, string> Announced = new();

        public static void Connected(int userId)
        {
            LastActive[userId] = DateTime.UtcNow; // открыл страницу — значит, активен
            Connections.AddOrUpdate(userId, 1, (_, n) => n + 1);
        }

        /// <summary>Закрыл страницу. Если других открытых окон нет и он не вернётся за ~30 секунд — станет «не в сети».</summary>
        public static void Disconnected(int userId)
        {
            RemoveConnection(userId);
            if (IsConnected(userId)) return;
            var soon = DateTime.UtcNow - ActiveWindow + TimeSpan.FromSeconds(30);
            LastActive.AddOrUpdate(userId, soon, (_, seen) => seen < soon ? seen : soon);
        }

        private static void RemoveConnection(int userId)
        {
            while (Connections.TryGetValue(userId, out var n))
            {
                if (n <= 1)
                {
                    if (Connections.TryRemove(new KeyValuePair<int, int>(userId, n))) return;
                }
                else if (Connections.TryUpdate(userId, n - 1, n))
                {
                    return;
                }
            }
        }

        /// <summary>Человек что-то делает в приложении (запрос страницы или пульс с видимой вкладки).</summary>
        public static void Touch(int userId, string mode)
        {
            LastActive[userId] = DateTime.UtcNow;
            Modes[userId] = NormalizeMode(mode);
        }

        public static void SetMode(int userId, string mode) => Modes[userId] = NormalizeMode(mode);

        public static string ModeOf(int userId) => Modes.TryGetValue(userId, out var m) ? m : "";

        public static string NormalizeMode(string? mode) => mode is Dnd or Invisible ? mode : "";

        private static bool IsActive(int userId) =>
            LastActive.TryGetValue(userId, out var seen) && DateTime.UtcNow - seen < ActiveWindow;

        private static bool IsConnected(int userId) => Connections.ContainsKey(userId);

        /// <summary>Реально присутствует (без учёта невидимки) — для панели платформы.</summary>
        public static bool IsOnline(int userId) => IsActive(userId) || IsConnected(userId);

        /// <summary>Что видят другие: online, idle, dnd или offline (невидимка выглядит как offline).</summary>
        public static string StatusFor(int userId)
        {
            var active = IsActive(userId);
            if (!active && !IsConnected(userId)) return Offline;
            return ModeOf(userId) switch
            {
                Invisible => Offline,
                Dnd => Dnd,
                _ => active ? Online : Idle
            };
        }

        /// <summary>Запомнить статус как сообщённый. true — он изменился и его надо разослать.</summary>
        public static bool MarkAnnounced(int userId, string status)
        {
            var changed = !Announced.TryGetValue(userId, out var prev) || prev != status;
            if (status == Offline) Announced.TryRemove(userId, out _); else Announced[userId] = status;
            return changed && !(prev == null && status == Offline);
        }

        /// <summary>Все, о ком есть сведения: их статус мог смениться сам (истекла активность).</summary>
        public static IEnumerable<int> KnownUsers() =>
            new HashSet<int>(Connections.Keys.Concat(LastActive.Keys).Concat(Announced.Keys));

        /// <summary>Чистка тех, кого давно нет: память не растёт.</summary>
        public static void Forget(int userId)
        {
            if (IsConnected(userId) || IsActive(userId)) return;
            LastActive.TryRemove(userId, out _);
        }

        /// <summary>Сколько пользователей сейчас в сети (для панели платформы).</summary>
        public static int OnlineCount => KnownUsers().Count(IsOnline);
    }

    /// <summary>
    /// Раз в 20 секунд проверяет, у кого статус сменился сам (закрыл приложение, выключил компьютер, отошёл),
    /// и сразу сообщает это его организациям — без этого «в сети» висело бы до обновления страницы.
    /// </summary>
    public sealed class PresenceSweeper : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<PresenceSweeper> _log;

        public PresenceSweeper(IServiceScopeFactory scopes, ILogger<PresenceSweeper> log)
        {
            _scopes = scopes;
            _log = log;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var changes = PresenceTracker.KnownUsers()
                        .Select(id => (Id: id, Status: PresenceTracker.StatusFor(id)))
                        .Where(x => PresenceTracker.MarkAnnounced(x.Id, x.Status))
                        .ToList();
                    foreach (var id in PresenceTracker.KnownUsers()) PresenceTracker.Forget(id);
                    if (changes.Count == 0) continue;

                    using var scope = _scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var hub = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<CipherTrack.Hubs.ChatHub>>();
                    foreach (var (id, _) in changes)
                        await PresenceController.BroadcastAsync(db, hub.Clients, id, stoppingToken);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Presence sweep failed");
                }
            }
        }
    }

    public class ChatService
    {
        public const int MaxMessageLength = 2000;
        public const string DmType = "dm";
        private static readonly string[] ChannelTypes = { "text", "announce", "locked" };

        private readonly AppDbContext _db;
        public AppDbContext Db => _db;

        public ChatService(AppDbContext db)
        {
            _db = db;
        }

        public static List<string> ParseJsonList(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<string>();
            try { return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>(); }
            catch (JsonException) { return new List<string>(); }
        }

        public static string DmKeyFor(int a, int b) => a < b ? $"{a}:{b}" : $"{b}:{a}";

        public static bool IsDmParticipant(Channel channel, int userId) =>
            channel.Type == DmType && channel.DmKey.Split(':').Contains(userId.ToString());

        public static int OtherDmUserId(Channel channel, int userId) =>
            channel.DmKey.Split(':').Select(int.Parse).FirstOrDefault(id => id != userId);

        /// <summary>Цвет роли для бейджа: у анимированных ролей цвет хранится как "gradient:..." — берём первый #hex.</summary>
        public static string RoleColor(IEnumerable<OrgRole> roles, string? roleName)
        {
            var raw = roles.FirstOrDefault(r => r.Name == roleName)?.Color ?? "";
            var match = Regex.Match(raw, "#[0-9a-fA-F]{6}");
            return match.Success ? match.Value : "#8b8b9a";
        }

        /// <summary>Доступ в открытой сейчас организации.</summary>
        public Task<ChatAccess?> GetAccessAsync(int userId, CancellationToken cancellationToken = default) =>
            AccessAsync(userId, (orgs, user) => orgs.Where(o => user.OrgCode != "" && o.InviteCode == user.OrgCode), cancellationToken);

        /// <summary>Доступ в организации, которой принадлежит канал: звонок или старая вкладка работают и после переключения.</summary>
        public Task<ChatAccess?> ChannelAccessAsync(int userId, int channelId, CancellationToken cancellationToken = default) =>
            AccessAsync(userId, (orgs, _) => orgs.Where(o => o.Channels.Any(c => c.Id == channelId)), cancellationToken);

        public Task<ChatAccess?> MessageAccessAsync(int userId, int messageId, CancellationToken cancellationToken = default) =>
            AccessAsync(userId, (orgs, _) => orgs.Where(o => o.Channels.Any(c => c.Messages.Any(m => m.Id == messageId))), cancellationToken);

        public Task<ChatAccess?> OrgAccessAsync(int userId, int orgId, CancellationToken cancellationToken = default) =>
            AccessAsync(userId, (orgs, _) => orgs.Where(o => o.Id == orgId), cancellationToken);

        private async Task<ChatAccess?> AccessAsync(int userId, Func<IQueryable<Organization>, User, IQueryable<Organization>> which, CancellationToken cancellationToken)
        {
            var user = await _db.Users.FindAsync(new object[] { userId }, cancellationToken);
            if (user == null || user.IsBanned) return null;

            var found = await which(_db.Organizations.AsNoTracking(), user)
                .Select(o => new { Org = o, Member = _db.OrgMembers.FirstOrDefault(m => m.OrganizationId == o.Id && m.UserId == userId) })
                .FirstOrDefaultAsync(cancellationToken);
            if (found == null) return null;
            var member = found.Member;
            // Администратор платформы смотрит организацию изнутри: он не участник, права лежат в профиле.
            if (!string.IsNullOrWhiteSpace(user.PlatformHomeJson) && user.OrgCode == found.Org.InviteCode)
                member = new OrgMember { UserId = userId, OrganizationId = found.Org.Id, IsAdmin = user.IsAdmin, Role = user.Role, RolesJson = user.RolesJson };
            if (member == null) return null;

            var roles = await _db.OrgRoles.AsNoTracking()
                .Where(r => r.OrganizationId == found.Org.Id)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .ToListAsync(cancellationToken);

            return new ChatAccess(user, member, found.Org, roles, OrgMembership.ForUser(roles, member.Role, member.RolesJson, member.ExtraPermsJson));
        }

        /// <summary>Доступ другого участника той же организации. person — из списка <see cref="Memberships.Members"/>.</summary>
        public static ChatAccess MemberAccess(ChatAccess viewer, User person) => new(person,
            new OrgMember
            {
                UserId = person.Id, OrganizationId = viewer.Org.Id, IsAdmin = person.IsAdmin,
                Role = person.Role, RolesJson = person.RolesJson, ExtraPermsJson = person.ExtraPermsJson,
            },
            viewer.Org, viewer.Roles, OrgMembership.ForUser(viewer.Roles, person));

        /// <summary>Основная роль авторов сообщений именно в этой организации.</summary>
        private async Task<Dictionary<int, string>> RoleNamesAsync(ChatAccess access, IEnumerable<ChatMessage> messages, CancellationToken cancellationToken = default)
        {
            var authors = messages.Select(m => m.UserId).Distinct().ToList();
            return authors.Count == 0 || access.Roles.Count == 0 ? new() : await _db.OrgMembers.AsNoTracking()
                .Where(m => m.OrganizationId == access.Org.Id && authors.Contains(m.UserId))
                .ToDictionaryAsync(m => m.UserId, m => m.Role, cancellationToken);
        }

        /// <summary>Кому показать уведомление о новом сообщении: все, кто видит канал, кроме автора.</summary>
        public async Task<List<int>> RecipientsAsync(ChatAccess sender, Channel channel)
        {
            if (channel.Type == DmType)
            {
                // Кто вышел из организации, её сообщений и звонков больше не получает. Администратор платформы
                // в режиме просмотра не участник, но организация у него открыта.
                var other = OtherDmUserId(channel, sender.User.Id);
                return await _db.Users.AnyAsync(u => u.Id == other && (u.OrgCode == sender.Org.InviteCode ||
                    _db.OrgMembers.Any(m => m.UserId == other && m.OrganizationId == sender.Org.Id))) ? new() { other } : new();
            }

            var members = await _db.OrgMembers.AsNoTracking()
                .Where(m => m.OrganizationId == sender.Org.Id && m.UserId != sender.User.Id && !m.User!.IsBanned)
                .ToListAsync();
            return members
                .Where(m => CanView(new ChatAccess(new User { Id = m.UserId }, m, sender.Org, sender.Roles,
                    OrgMembership.ForUser(sender.Roles, m.Role, m.RolesJson, m.ExtraPermsJson)), channel))
                .Select(m => m.UserId)
                .ToList();
        }

        public bool CanView(ChatAccess access, Channel channel)
        {
            if (channel.OrganizationId != access.Org.Id)
                return false;

            // Личную переписку видят только двое участников — даже админ организации её не читает.
            if (channel.Type == DmType)
                return IsDmParticipant(channel, access.User.Id);

            if (access.IsAdmin)
                return true;
            if (!access.CanReadChannels)
                return false;
            if (!channel.IsPrivate)
                return true;

            var allowed = ParseJsonList(channel.AllowedRolesJson);
            return access.UserRoles.Any(r => allowed.Contains(r, StringComparer.OrdinalIgnoreCase));
        }

        public bool CanWriteTo(ChatAccess access, Channel channel)
        {
            if (!CanView(access, channel))
                return false;
            if (channel.Type == DmType)
                return true;
            if (channel.Type == "announce")
                return access.CanManageChannels;
            return access.CanWrite;
        }

        public async Task<List<Channel>> GetVisibleChannelsAsync(ChatAccess access, CancellationToken cancellationToken = default)
        {
            var channels = await _db.Channels.AsNoTracking()
                .Where(c => c.OrganizationId == access.Org.Id && c.Type != DmType)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToListAsync(cancellationToken);
            return channels.Where(c => CanView(access, c)).ToList();
        }

        public async Task<List<Channel>> GetDirectChannelsAsync(ChatAccess access, CancellationToken cancellationToken = default)
        {
            var me = access.User.Id.ToString();
            var dms = await _db.Channels.AsNoTracking()
                .Where(c => c.OrganizationId == access.Org.Id && c.Type == DmType &&
                            (c.DmKey.StartsWith(me + ":") || c.DmKey.EndsWith(":" + me)))
                .ToListAsync(cancellationToken);
            return dms.Where(c => IsDmParticipant(c, access.User.Id)).ToList();
        }

        // Одна согласованная с правами пользователя выборка для SignalR и HTTP.
        public async Task<object?> SnapshotAsync(ChatAccess access, int channelId, int around, CancellationToken ct)
        {
            var channels = await GetVisibleChannelsAsync(access, ct);
            channels.AddRange(await GetDirectChannelsAsync(access, ct));
            var active = channels.Find(c => c.Id == channelId);
            if (active == null && channelId != 0) return null;
            var info = await ListInfoAsync(access, channels.Select(c => c.Id).ToList(), ct);
            var messages = active == null ? new List<MessageDto>() :
                await GetMessagesAsync(access, active.Id, around: around > 0 ? around : null, cancellationToken: ct);
            var rows = channels.Select(c =>
            {
                var row = info[c.Id];
                var prefix = row.LastAt == null ? "" : row.LastAuthorId == access.User.Id ? "Вы: " :
                    c.Type == DmType ? "" : row.LastAuthor + ": ";
                return new
                {
                    id = c.Id, name = c.Name, category = c.Category, isDm = c.Type == DmType,
                    preview = prefix + row.LastText[..Math.Min(240, row.LastText.Length)].Replace('\n', ' '),
                    at = row.LastAt is DateTime date ? UserTime.Iso(date) : "",
                    row.Unread, row.Mention, row.Muted, row.LastReadId
                };
            }).ToArray();
            return new { userId = access.User.Id, organizationId = access.Org.Id, channelId, rows, messages,
                canWrite = active != null && CanWriteTo(access, active) };
        }

        public async Task<Channel?> FindChannelAsync(int channelId) =>
            await _db.Channels.FirstOrDefaultAsync(c => c.Id == channelId);

        public async Task<int?> ChannelOfAsync(int messageId) =>
            await _db.ChatMessages.AsNoTracking().Where(m => m.Id == messageId).Select(m => (int?)m.ChannelId).FirstOrDefaultAsync();

        /// <summary>
        /// Сообщения канала без ответов в тредах (у них свой список), с числом ответов.
        /// around — показать окрестность этого сообщения, если оно старее последних <paramref name="limit"/>.
        /// </summary>
        public async Task<List<MessageDto>> GetMessagesAsync(ChatAccess access, int channelId, int limit = 200, int? around = null, CancellationToken cancellationToken = default)
        {
            var roots = _db.ChatMessages.AsNoTracking().Include(m => m.User).Where(m => m.ChannelId == channelId && m.ParentId == null);
            var messages = await roots.OrderByDescending(m => m.Id).Take(limit).ToListAsync(cancellationToken);
            if (around is int target && messages.Count == limit && messages.All(m => m.Id != target) && messages[^1].Id > target)
            {
                var before = await roots.Where(m => m.Id <= target).OrderByDescending(m => m.Id).Take(limit / 2).ToListAsync(cancellationToken);
                var after = await roots.Where(m => m.Id > target).OrderBy(m => m.Id).Take(limit / 2).ToListAsync(cancellationToken);
                after.Reverse();
                messages = after.Concat(before).ToList();
            }
            messages.Reverse();

            var ids = messages.Select(m => m.Id).ToList();
            var replies = ids.Count == 0 ? new() : await _db.ChatMessages.AsNoTracking()
                .Where(m => m.ParentId != null && ids.Contains(m.ParentId.Value))
                .GroupBy(m => m.ParentId!.Value)
                .Select(g => new { Parent = g.Key, Count = g.Count(), Last = g.Max(m => m.CreatedAt) })
                .ToListAsync(cancellationToken);
            var stats = replies.ToDictionary(r => r.Parent);

            var reactions = await ReactionsAsync(ids, cancellationToken);
            var roleOf = await RoleNamesAsync(access, messages, cancellationToken);
            return messages.Select(m =>
            {
                var dto = ToDto(m, access.Roles, roleOf.GetValueOrDefault(m.UserId)) with { Reactions = reactions.GetValueOrDefault(m.Id) };
                return stats.TryGetValue(m.Id, out var s) ? dto with { Replies = s.Count, LastReply = UserTime.Iso(s.Last) } : dto;
            }).ToList();
        }

        /// <summary>Тред: корневое сообщение и ответы. null — нет доступа или это не корневое сообщение.</summary>
        public async Task<(MessageDto Root, List<MessageDto> Replies)?> GetThreadAsync(ChatAccess access, int rootId)
        {
            var root = await _db.ChatMessages.AsNoTracking().Include(m => m.User).Include(m => m.Channel).FirstOrDefaultAsync(m => m.Id == rootId);
            if (root?.Channel == null || root.ParentId != null || !CanView(access, root.Channel))
                return null;
            var replies = await _db.ChatMessages.AsNoTracking().Include(m => m.User)
                .Where(m => m.ParentId == rootId)
                .OrderBy(m => m.Id)
                .Take(500)
                .ToListAsync();
            var reactions = await ReactionsAsync(replies.Select(r => r.Id).Append(root.Id).ToList());
            var roleOf = await RoleNamesAsync(access, replies.Append(root));
            var dto = ToDto(root, access.Roles, roleOf.GetValueOrDefault(root.UserId)) with
            {
                Reactions = reactions.GetValueOrDefault(root.Id),
                Replies = replies.Count,
                LastReply = replies.Count > 0 ? UserTime.Iso(replies[^1].CreatedAt) : ""
            };
            return (dto, replies.Select(r => ToDto(r, access.Roles, roleOf.GetValueOrDefault(r.UserId)) with { Reactions = reactions.GetValueOrDefault(r.Id) }).ToList());
        }

        /// <summary>Кто участвует в треде (автор корня и все, кто отвечал) — им приходит уведомление об ответе.</summary>
        public async Task<List<int>> ThreadPeopleAsync(int rootId)
        {
            var root = await _db.ChatMessages.AsNoTracking().Where(m => m.Id == rootId).Select(m => m.UserId).ToListAsync();
            var repliers = await _db.ChatMessages.AsNoTracking().Where(m => m.ParentId == rootId).Select(m => m.UserId).Distinct().ToListAsync();
            return root.Concat(repliers).Distinct().ToList();
        }

        // ---------- прочитанное и список чатов ----------

        /// <summary>
        /// Последнее сообщение, непрочитанные и упоминания для каждого канала из списка.
        /// Канал, который человек ещё ни разу не открывал, считается прочитанным до текущего сообщения —
        /// иначе после обновления у всех загорелась бы вся старая история.
        /// </summary>
        public async Task<Dictionary<int, ChatListInfo>> ListInfoAsync(ChatAccess access, List<int> channelIds, CancellationToken cancellationToken = default)
        {
            var result = channelIds.ToDictionary(id => id, id => new ChatListInfo { ChannelId = id });
            if (channelIds.Count == 0) return result;
            var me = access.User.Id;

            var lastIds = await _db.ChatMessages.AsNoTracking()
                .Where(m => channelIds.Contains(m.ChannelId) && m.ParentId == null)
                .GroupBy(m => m.ChannelId)
                .Select(g => new { ChannelId = g.Key, Id = g.Max(m => m.Id) })
                .ToListAsync(cancellationToken);
            var lastMap = lastIds.ToDictionary(x => x.ChannelId, x => x.Id);
            var lastIdList = lastIds.Select(x => x.Id).ToList();
            var lasts = lastIdList.Count == 0 ? new() : await _db.ChatMessages.AsNoTracking()
                .Where(m => lastIdList.Contains(m.Id))
                .Select(m => new { m.ChannelId, m.UserId, Name = m.User != null ? m.User.Name : "", m.Text, HasImage = m.ImageId != null, m.FileKind, m.FileName, m.CreatedAt })
                .ToListAsync(cancellationToken);
            foreach (var l in lasts)
            {
                var info = result[l.ChannelId];
                info.LastAuthor = l.Name;
                info.LastAuthorId = l.UserId;
                info.LastText = Preview(l.Text, l.HasImage, l.FileKind, l.FileName);
                info.LastAt = l.CreatedAt;
            }

            var reads = await _db.ChannelReads.Where(r => r.UserId == me && channelIds.Contains(r.ChannelId)).ToListAsync(cancellationToken);
            var readMap = reads.ToDictionary(r => r.ChannelId);
            var added = false;
            foreach (var id in channelIds)
            {
                if (readMap.ContainsKey(id)) continue;
                var row = new ChannelRead { UserId = me, ChannelId = id, LastReadId = lastMap.TryGetValue(id, out var last) ? last : 0 };
                _db.ChannelReads.Add(row);
                readMap[id] = row;
                added = true;
            }
            if (added)
            {
                try { await _db.SaveChangesAsync(cancellationToken); }
                catch (DbUpdateException) { _db.ChangeTracker.Clear(); } // вторая вкладка успела создать ту же строку
            }

            foreach (var (id, row) in readMap)
            {
                result[id].LastReadId = row.LastReadId;
                result[id].Muted = row.Muted;
            }

            // Пустой канал с LastReadId = 0 не должен заставлять нас перечитывать всю историю.
            var changed = new List<int>();
            foreach (var (id, last) in lastMap)
            {
                result[id].LastMessageId = last;
                if (last > result[id].LastReadId) changed.Add(id);
            }
            if (changed.Count == 0) return result;
            var minRead = changed.Min(id => result[id].LastReadId);
            // Без имени упоминание не найти: ключ, которого точно нет в тексте.
            var mentionKey = access.User.Name.Length > 0 ? "@" + access.User.Name : "\u0001\u0002";
            var unread = await _db.ChatMessages.AsNoTracking()
                .Where(m => changed.Contains(m.ChannelId) && m.ParentId == null && m.UserId != me && m.Id > minRead)
                .OrderByDescending(m => m.Id)
                .Take(3000)
                .Select(m => new { m.ChannelId, m.Id, Mention = m.Text.Contains(mentionKey) })
                .ToListAsync(cancellationToken);
            foreach (var u in unread)
            {
                var info = result[u.ChannelId];
                if (u.Id <= info.LastReadId) continue;
                info.Unread++;
                if (u.Mention) info.Mention = true;
            }
            return result;
        }

        /// <summary>Непрочитанные сообщения по организациям человека — для переключателя. Выключенные и недоступные каналы не считаются.</summary>
        public async Task<Dictionary<int, int>> UnreadByOrgAsync(int userId)
        {
            var counts = await (
                from r in _db.ChannelReads.AsNoTracking()
                where r.UserId == userId && !r.Muted
                join m in _db.ChatMessages on r.ChannelId equals m.ChannelId
                where m.Id > r.LastReadId && m.ParentId == null && m.UserId != userId
                group m by m.ChannelId into g
                select new { ChannelId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.ChannelId, x => x.Count);
            var result = new Dictionary<int, int>();
            if (counts.Count == 0) return result;
            var ids = counts.Keys.ToList();
            var channels = await _db.Channels.AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync();
            foreach (var org in channels.GroupBy(c => c.OrganizationId))
                if (await OrgAccessAsync(userId, org.Key) is ChatAccess access)
                    result[org.Key] = org.Where(c => CanView(access, c)).Sum(c => counts[c.Id]);
            return result;
        }

        public async Task<int> LatestRootIdAsync(int channelId, CancellationToken ct = default) =>
            await _db.ChatMessages.AsNoTracking()
                .Where(m => m.ChannelId == channelId && m.ParentId == null)
                .Select(m => (int?)m.Id).MaxAsync(ct) ?? 0;

        /// <summary>Отметить канал прочитанным до последнего сообщения. Возвращает Id, до которого прочитано.</summary>
        public async Task<int> MarkReadAsync(ChatAccess access, Channel channel)
        {
            if (!CanView(access, channel)) return 0;
            var last = await LatestRootIdAsync(channel.Id);
            var row = await _db.ChannelReads.FirstOrDefaultAsync(r => r.UserId == access.User.Id && r.ChannelId == channel.Id);
            if (row == null) _db.ChannelReads.Add(new ChannelRead { UserId = access.User.Id, ChannelId = channel.Id, LastReadId = last });
            else if (row.LastReadId >= last) return row.LastReadId;
            else row.LastReadId = last;
            try { await _db.SaveChangesAsync(); }
            catch (DbUpdateException) { _db.ChangeTracker.Clear(); }
            return last;
        }

        public async Task<bool> SetMutedAsync(ChatAccess access, Channel channel, bool muted)
        {
            if (!CanView(access, channel)) return false;
            var row = await _db.ChannelReads.FirstOrDefaultAsync(r => r.UserId == access.User.Id && r.ChannelId == channel.Id);
            if (row == null)
            {
                var last = await _db.ChatMessages.Where(m => m.ChannelId == channel.Id && m.ParentId == null).Select(m => (int?)m.Id).MaxAsync() ?? 0;
                _db.ChannelReads.Add(new ChannelRead { UserId = access.User.Id, ChannelId = channel.Id, LastReadId = last, Muted = muted });
            }
            else row.Muted = muted;
            await _db.SaveChangesAsync();
            return true;
        }

        /// <summary>Кто выключил уведомления канала — им не шлём всплывающие уведомления.</summary>
        public async Task<HashSet<int>> MutedUsersAsync(int channelId) =>
            (await _db.ChannelReads.AsNoTracking().Where(r => r.ChannelId == channelId && r.Muted).Select(r => r.UserId).ToListAsync()).ToHashSet();

        /// <summary>Последние файлы и фото канала — для панели «О канале».</summary>
        public async Task<List<MessageDto>> RecentFilesAsync(ChatAccess access, int channelId, int take = 6, CancellationToken cancellationToken = default)
        {
            var list = await _db.ChatMessages.AsNoTracking().Include(m => m.User)
                .Where(m => m.ChannelId == channelId && (m.ImageId != null || (m.FileId != null && m.FileKind == "file")))
                .OrderByDescending(m => m.Id)
                .Take(take)
                .ToListAsync(cancellationToken);
            return list.Select(m => ToDto(m, access.Roles, null)).ToList(); // роль в списке файлов не показывается
        }

        // ---------- поиск ----------

        public const int MaxSearchResults = 100;

        /// <summary>
        /// Поиск по всем каналам и личным перепискам, которые человек видит.
        /// period: all | day | week | month; sort: new | old; files — только сообщения с вложениями.
        /// </summary>
        public async Task<List<SearchHit>> SearchAsync(ChatAccess access, string? query, int? channelId, int? fromUserId, string period, bool files, string sort)
        {
            query = (query ?? "").Trim();
            if (query.Length > 100) query = query[..100];
            if (query.Length == 0 && fromUserId == null && !files) return new();

            var channels = (await GetVisibleChannelsAsync(access)).Concat(await GetDirectChannelsAsync(access)).ToList();
            if (channelId != null) channels = channels.Where(c => c.Id == channelId).ToList();
            var ids = channels.Select(c => c.Id).ToList();
            if (ids.Count == 0) return new();

            var q = _db.ChatMessages.AsNoTracking().Include(m => m.User).Where(m => ids.Contains(m.ChannelId));
            if (fromUserId is int from) q = q.Where(m => m.UserId == from);
            if (files) q = q.Where(m => m.ImageId != null || m.FileId != null);
            var since = period switch { "day" => DateTime.Now.AddDays(-1), "week" => DateTime.Now.AddDays(-7), "month" => DateTime.Now.AddMonths(-1), _ => (DateTime?)null };
            if (since is DateTime s) q = q.Where(m => m.CreatedAt >= s);

            List<ChatMessage> found;
            if (query.Length == 0)
            {
                found = await (sort == "old" ? q.OrderBy(m => m.Id) : q.OrderByDescending(m => m.Id)).Take(MaxSearchResults).ToListAsync();
            }
            else if (_db.Database.IsNpgsql())
            {
                var pattern = "%" + query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                q = q.Where(m => EF.Functions.ILike(m.Text, pattern) || EF.Functions.ILike(m.FileName, pattern));
                found = await (sort == "old" ? q.OrderBy(m => m.Id) : q.OrderByDescending(m => m.Id)).Take(MaxSearchResults).ToListAsync();
            }
            else
            {
                // SQLite сравнивает без учёта регистра только латиницу — для кириллицы фильтруем здесь.
                var recent = await q.OrderByDescending(m => m.Id).Take(5000).ToListAsync();
                found = recent.Where(m => m.Text.Contains(query, StringComparison.OrdinalIgnoreCase) || m.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
                if (sort == "old") found.Reverse();
                found = found.Take(MaxSearchResults).ToList();
            }

            var byId = channels.ToDictionary(c => c.Id);
            var names = new Dictionary<int, string>();
            var dmUsers = channels.Where(c => c.Type == DmType).Select(c => OtherDmUserId(c, access.User.Id)).Distinct().ToList();
            if (dmUsers.Count > 0)
                names = await _db.Users.AsNoTracking().Where(u => dmUsers.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name);

            var roleOf = await RoleNamesAsync(access, found);
            return found.Select(m =>
            {
                var ch = byId[m.ChannelId];
                var isDm = ch.Type == DmType;
                var title = isDm ? (names.TryGetValue(OtherDmUserId(ch, access.User.Id), out var n) ? n : "Личная переписка") : ch.Name;
                return new SearchHit(ToDto(m, access.Roles, roleOf.GetValueOrDefault(m.UserId)), ch.Id, title, isDm, m.ParentId ?? 0);
            }).ToList();
        }

        /// <param name="role">Основная роль автора в организации канала.</param>
        public static MessageDto ToDto(ChatMessage m, IEnumerable<OrgRole> roles, string? role) => new(
            m.Id, m.ChannelId, m.UserId,
            m.User?.Name ?? "Удалённый пользователь",
            m.User?.AvatarUrl ?? "",
            role ?? "",
            RoleColor(roles, role),
            m.Text,
            UserTime.Iso(m.CreatedAt),
            m.CreatedAt.L().ToString("dd.MM HH:mm"),
            m.IsPinned,
            BillingService.IsPro(m.User),
            BillingService.IsPro(m.User) ? BillingService.SafeNameStyle(m.User!.NameStyle) : "",
            m.ImageId is int img ? $"/Files/{img}" : "",
            m.FileId is int fid ? $"/Files/{fid}" : "",
            m.FileId != null ? m.FileKind : "",
            m.FileId != null ? m.FileName : "",
            m.FileId != null ? m.FileSize : 0,
            m.FileId != null ? m.Duration : 0,
            m.ParentId ?? 0,
            Edited: m.EditedAt != null);

        /// <summary>Короткое описание сообщения для уведомлений и закрепов: текст, иначе «Фото», «Голосовое», имя файла.</summary>
        public static string Preview(string? text, bool hasImage, string? fileKind, string? fileName)
        {
            if (!string.IsNullOrWhiteSpace(text)) return text;
            if (hasImage) return "Фото";
            if (fileKind == "voice") return "🎤 Голосовое сообщение";
            if (fileKind == "file") return "📎 " + fileName;
            return "";
        }

        /// <param name="parentId">Ответ в треде: Id корневого сообщения того же канала.</param>
        public async Task<MessageDto?> SendAsync(ChatAccess access, int channelId, string? text, int? parentId = null)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0)
                return null;
            if (text.Length > MaxMessageLength)
                text = text[..MaxMessageLength];

            var channel = await FindChannelAsync(channelId);
            if (channel == null || !CanWriteTo(access, channel))
                return null;
            if (parentId is int pid && !await _db.ChatMessages.AnyAsync(m => m.Id == pid && m.ChannelId == channelId && m.ParentId == null))
                return null;

            var message = new ChatMessage { ChannelId = channelId, UserId = access.User.Id, Text = text, CreatedAt = DateTime.Now, User = access.User, ParentId = parentId };
            _db.ChatMessages.Add(message);
            await _db.SaveChangesAsync();
            return ToDto(message, access.Roles, access.Member.Role);
        }


        public const int MaxImageBytes = 5 * 1024 * 1024;

        /// <summary>Тип картинки по первым байтам файла (а не по тому, что прислал браузер). null — это не фото.</summary>
        public static string? DetectImageType(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b.Length >= 6 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38) return "image/gif";
            if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 &&
                b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return "image/webp";
            return null;
        }

        /// <summary>Сообщение с фото (подпись необязательна). null — нельзя писать в канал или это не картинка.</summary>
        public async Task<MessageDto?> SendImageAsync(ChatAccess access, int channelId, string? text, byte[] data)
        {
            if (data.Length == 0 || data.Length > MaxImageBytes) return null;
            var contentType = DetectImageType(data);
            if (contentType == null) return null;

            text = (text ?? "").Trim();
            if (text.Length > MaxMessageLength) text = text[..MaxMessageLength];

            var channel = await FindChannelAsync(channelId);
            if (channel == null || !CanWriteTo(access, channel))
                return null;

            var file = new StoredFile { ContentType = contentType, Data = data, UserId = access.User.Id, ChannelId = channelId, CreatedAt = DateTime.Now };
            _db.StoredFiles.Add(file);
            await _db.SaveChangesAsync();

            var message = new ChatMessage { ChannelId = channelId, UserId = access.User.Id, Text = text, ImageId = file.Id, CreatedAt = DateTime.Now, User = access.User };
            _db.ChatMessages.Add(message);
            await _db.SaveChangesAsync();
            return ToDto(message, access.Roles, access.Member.Role);
        }
        public const int MaxFileBytes = 10 * 1024 * 1024;
        public const int MaxVoiceBytes = 3 * 1024 * 1024;
        public const int MaxVoiceSeconds = 300;

        /// <summary>Исполняемые файлы в чат не принимаем: их легко принять за документ и запустить.</summary>
        private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".msi", ".bat", ".cmd", ".com", ".scr", ".pif", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
            ".hta", ".lnk", ".reg", ".dll", ".cpl", ".jar", ".msc", ".gadget", ".inf",
        };

        /// <summary>Безопасное имя файла: без пути и управляющих символов, до 120 символов. null — файл запрещён.</summary>
        public static string? CleanFileName(string? name)
        {
            name = Path.GetFileName((name ?? "").Replace('\\', '/'));
            name = new string(name.Where(c => !char.IsControl(c) && c != '"' && c != '/' && c != ':' && c != '*' && c != '?' && c != '<' && c != '>' && c != '|').ToArray()).Trim(' ', '.');
            if (name.Length == 0) name = "файл";
            if (BlockedExtensions.Contains(Path.GetExtension(name))) return null;
            if (name.Length > 120)
            {
                var ext = Path.GetExtension(name);
                if (ext.Length > 12) ext = "";
                name = name[..(120 - ext.Length)] + ext;
            }
            return name;
        }

        /// <summary>Тип голосовой записи по первым байтам. null — это не звук, который мы принимаем.</summary>
        public static string? DetectAudioType(byte[] b)
        {
            if (b.Length >= 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return "audio/webm";
            if (b.Length >= 4 && b[0] == 0x4F && b[1] == 0x67 && b[2] == 0x67 && b[3] == 0x53) return "audio/ogg";
            if (b.Length >= 8 && b[4] == 0x66 && b[5] == 0x74 && b[6] == 0x79 && b[7] == 0x70) return "audio/mp4";
            if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 &&
                b[8] == 0x57 && b[9] == 0x41 && b[10] == 0x56 && b[11] == 0x45) return "audio/wav";
            if (b.Length >= 3 && b[0] == 0x49 && b[1] == 0x44 && b[2] == 0x33) return "audio/mpeg";
            return null;
        }

        /// <summary>
        /// Сообщение с файлом или голосовым. kind: "file" | "voice". Возвращает сообщение или текст ошибки.
        /// Файл хранится в базе и отдаётся только тем, кто видит канал.
        /// </summary>
        public async Task<(MessageDto? Message, string? Error)> SendFileAsync(ChatAccess access, int channelId, string? text, byte[] data, string? fileName, string kind, int duration)
        {
            if (data.Length == 0) return (null, "Файл пустой");
            string contentType, name;
            if (kind == "voice")
            {
                if (data.Length > MaxVoiceBytes) return (null, "Голосовое слишком длинное");
                contentType = DetectAudioType(data) ?? "";
                if (contentType.Length == 0) return (null, "Не удалось распознать запись");
                duration = Math.Clamp(duration, 1, MaxVoiceSeconds);
                name = "voice" + contentType switch { "audio/ogg" => ".ogg", "audio/mp4" => ".m4a", "audio/wav" => ".wav", "audio/mpeg" => ".mp3", _ => ".webm" };
            }
            else
            {
                kind = "file";
                if (data.Length > MaxFileBytes) return (null, "Файл больше 10 МБ");
                var clean = CleanFileName(fileName);
                if (clean == null) return (null, "Программы и скрипты (.exe, .bat, .js и т.п.) отправлять нельзя");
                name = clean;
                contentType = "application/octet-stream"; // всегда скачивается, браузер его не открывает и не исполняет
                duration = 0;
            }

            text = (text ?? "").Trim();
            if (text.Length > MaxMessageLength) text = text[..MaxMessageLength];

            var channel = await FindChannelAsync(channelId);
            if (channel == null || !CanWriteTo(access, channel)) return (null, "Нет права писать в этот канал");

            var file = new StoredFile { ContentType = contentType, Data = data, UserId = access.User.Id, ChannelId = channelId, CreatedAt = DateTime.Now };
            _db.StoredFiles.Add(file);
            await _db.SaveChangesAsync();

            var message = new ChatMessage
            {
                ChannelId = channelId, UserId = access.User.Id, Text = text, FileId = file.Id, FileKind = kind, FileName = name,
                FileSize = data.Length, Duration = duration, CreatedAt = DateTime.Now, User = access.User,
            };
            _db.ChatMessages.Add(message);
            await _db.SaveChangesAsync();
            return (ToDto(message, access.Roles, access.Member.Role), null);
        }

        /// <returns>Канал удалённого сообщения или null, если удалять нельзя.</returns>
        public async Task<(int ChannelId, int ParentId)?> DeleteMessageAsync(ChatAccess access, int messageId)
        {
            var message = await _db.ChatMessages.Include(m => m.Channel).FirstOrDefaultAsync(m => m.Id == messageId);
            if (message?.Channel == null || !CanView(access, message.Channel))
                return null;

            var isDm = message.Channel.Type == DmType;
            if (message.UserId != access.User.Id && (isDm || !access.CanDeleteMessages))
                return null;

            await _db.MessageReactions.Where(r => r.MessageId == messageId ||
                _db.ChatMessages.Any(m => m.Id == r.MessageId && m.ParentId == messageId)).ExecuteDeleteAsync();
            await _db.Notifications.Where(n => n.MessageId == messageId || n.ThreadId == messageId).ExecuteDeleteAsync();
            _db.ChatMessages.Remove(message);
            if (message.ParentId == null)
            {
                // Вместе с сообщением уходит и его тред (ответы и их вложения).
                var pairs = await _db.ChatMessages.Where(m => m.ParentId == messageId && (m.ImageId != null || m.FileId != null))
                    .Select(m => new { m.ImageId, m.FileId }).ToListAsync();
                var replyFiles = pairs.SelectMany(p => new[] { p.ImageId, p.FileId }).Where(id => id != null).Select(id => id!.Value).ToList();
                if (replyFiles.Count > 0) await _db.StoredFiles.Where(sf => replyFiles.Contains(sf.Id)).ExecuteDeleteAsync();
                await _db.ChatMessages.Where(m => m.ParentId == messageId).ExecuteDeleteAsync();
            }
            if (message.ImageId is int imageId)
                await _db.StoredFiles.Where(sf => sf.Id == imageId).ExecuteDeleteAsync(); // фото удаляется вместе с сообщением
            if (message.FileId is int fileId)
                await _db.StoredFiles.Where(sf => sf.Id == fileId).ExecuteDeleteAsync(); // и файл или голосовое тоже
            _db.Logs.Add(new Log { Action = "DELETE_MESSAGE", Details = $"message={messageId} channel={message.ChannelId}", UserId = access.User.Id, OrganizationId = access.Org.Id });
            await _db.SaveChangesAsync();
            return (message.ChannelId, message.ParentId ?? 0);
        }

        // ---------- правка и реакции ----------

        /// <summary>Отметка о звонке: её пишет сервер от имени звонившего, править её нельзя.</summary>
        public static bool IsCallLog(string text) => text.StartsWith("📞 ", StringComparison.Ordinal);

        /// <summary>Правка своего сообщения. Error — почему нельзя; иначе новое состояние для рассылки.</summary>
        public async Task<(string? Error, int ChannelId, int ParentId, string Text)> EditAsync(ChatAccess access, int messageId, string? text)
        {
            static (string?, int, int, string) No(string error) => (error, 0, 0, "");
            text = (text ?? "").Trim();
            var message = await _db.ChatMessages.Include(m => m.Channel).FirstOrDefaultAsync(m => m.Id == messageId);
            if (message?.Channel == null || !CanView(access, message.Channel)) return No("Сообщение удалено или недоступно");
            if (message.UserId != access.User.Id) return No("Изменить можно только своё сообщение");
            if (!CanWriteTo(access, message.Channel)) return No("Нет права писать в этот канал");
            if (message.FileKind == "voice" || IsCallLog(message.Text)) return No("Это сообщение нельзя изменить");
            if (text.Length == 0 && message.ImageId == null && message.FileId == null) return No("Сообщение не может быть пустым");
            if (text.Length > MaxMessageLength) return No($"Сообщение длиннее {MaxMessageLength} символов");
            if (text != message.Text)
            {
                message.Text = text;
                message.EditedAt = DateTime.Now;
                await _db.SaveChangesAsync();
                var note = NoteText(Preview(text, message.ImageId != null, message.FileKind, message.FileName));
                await _db.Notifications.Where(n => n.MessageId == messageId).ExecuteUpdateAsync(s => s.SetProperty(n => n.Text, note));
            }
            return (null, message.ChannelId, message.ParentId ?? 0, text);
        }

        /// <summary>Обычные эмодзи чата: ими можно писать и ставить реакции.</summary>
        public static readonly string[] Emojis =
        {
            "👍", "❤️", "😂", "🔥", "👏", "✅", "😀", "😊", "😍", "🤔", "😎", "😅", "😭", "😡", "👎", "🙏",
            "💪", "✨", "🎉", "💯", "❌", "⚡", "📌", "💬", "👀", "🤝", "🚀", "☕", "🎯", "📢", "🫡", "👋"
        };
        private const int MaxReactionKinds = 20;

        private async Task<Dictionary<int, List<ReactionDto>>> ReactionsAsync(List<int> messageIds, CancellationToken ct = default)
        {
            if (messageIds.Count == 0) return new();
            var rows = await _db.MessageReactions.AsNoTracking().Where(r => messageIds.Contains(r.MessageId)).OrderBy(r => r.Id).ToListAsync(ct);
            return rows.GroupBy(r => r.MessageId).ToDictionary(g => g.Key,
                g => g.GroupBy(r => r.Emoji).Select(e => new ReactionDto(e.Key, e.Select(r => r.UserId).ToList())).ToList());
        }

        /// <summary>Поставить или снять реакцию. null — нельзя.</summary>
        public async Task<(int ChannelId, int ParentId, List<ReactionDto>? Reactions)?> ToggleReactionAsync(ChatAccess access, int messageId, string? emoji)
        {
            var message = await _db.ChatMessages.AsNoTracking().Include(m => m.Channel).FirstOrDefaultAsync(m => m.Id == messageId);
            if (message?.Channel == null || string.IsNullOrEmpty(emoji) || !CanView(access, message.Channel)) return null;
            var me = access.User.Id;
            var removed = await _db.MessageReactions.Where(r => r.MessageId == messageId && r.UserId == me && r.Emoji == emoji).ExecuteDeleteAsync();
            if (removed == 0)
            {
                var name = emoji.Length > 2 && emoji[0] == ':' && emoji[^1] == ':' ? emoji[1..^1] : "";
                var known = name.Length > 0
                    ? await _db.OrgImages.AnyAsync(i => i.OrganizationId == access.Org.Id && i.Slot > 0 && i.Name == name)
                    : Emojis.Contains(emoji);
                var kinds = await _db.MessageReactions.Where(r => r.MessageId == messageId).Select(r => r.Emoji).Distinct().ToListAsync();
                if (!known || (kinds.Count >= MaxReactionKinds && !kinds.Contains(emoji))) return null;
                var row = new MessageReaction { MessageId = messageId, UserId = me, Emoji = emoji };
                _db.MessageReactions.Add(row);
                try { await _db.SaveChangesAsync(); }
                catch (DbUpdateException) { _db.Entry(row).State = EntityState.Detached; } // двойное нажатие: реакция уже стоит
            }
            return (message.ChannelId, message.ParentId ?? 0, (await ReactionsAsync([messageId])).GetValueOrDefault(messageId));
        }

        // ---------- колокольчик ----------

        private static string NoteText(string text) => text.Length > 240 ? text[..239] + "…" : text;

        /// <summary>Кого из видящих канал упомянули в тексте. Берём самое длинное имя: «@Иван Петров» — это не «Иван».</summary>
        public async Task<List<int>> MentionedAsync(ChatAccess sender, string text, List<int> recipients)
        {
            if (!text.Contains('@') || recipients.Count == 0) return new();
            var people = await _db.Members(sender.Org.Id).Where(u => u.Name != "")
                .Select(u => new { u.Id, u.Name }).ToListAsync();
            var names = people.Select(p => p.Name).Distinct().OrderByDescending(n => n.Length).Select(Regex.Escape).ToList();
            if (names.Count == 0) return new();
            var found = Regex.Matches(text, "@(" + string.Join('|', names) + ")(?![0-9A-Za-zА-Яа-яЁё_])", RegexOptions.CultureInvariant)
                .Select(m => m.Groups[1].Value).ToHashSet();
            return people.Where(p => found.Contains(p.Name) && recipients.Contains(p.Id)).Select(p => p.Id).ToList();
        }

        /// <summary>Записать в историю упоминания и ответы в треде.</summary>
        public async Task RecordAsync(ChatAccess sender, Channel channel, MessageDto message, string text, List<int> mentioned, List<int> repliedTo)
        {
            var thread = message.ParentId > 0 ? message.ParentId : (int?)null;
            var place = channel.Type == DmType ? "" : $" в #{channel.Name}";
            Notification Row(int userId, string kind, string title) => new()
            {
                UserId = userId, OrganizationId = sender.Org.Id, Kind = kind, Title = title, Text = NoteText(text),
                ChannelId = channel.Id, MessageId = message.Id, ThreadId = thread,
                Url = $"/Chats/Index?channelId={channel.Id}" + (thread != null ? $"&thread={thread}" : $"&m={message.Id}"),
            };
            var rows = mentioned.Select(id => Row(id, "mention", $"{message.Name}: упоминание{place}"))
                .Concat(repliedTo.Except(mentioned).Select(id => Row(id, "reply", $"{message.Name}: ответ в треде{place}"))).ToList();
            if (rows.Count == 0) return;
            _db.Notifications.AddRange(rows);
            await _db.SaveChangesAsync();
        }

        /// <summary>Открыл канал или тред — его уведомления прочитаны. true — счётчик изменился.</summary>
        public async Task<bool> ReadNotesAsync(int userId, int? channelId = null, int? threadId = null, int? taskId = null)
        {
            var q = _db.Notifications.Where(n => n.UserId == userId && !n.IsRead);
            q = channelId != null ? q.Where(n => n.ChannelId == channelId && n.ThreadId == null)
                : threadId != null ? q.Where(n => n.ThreadId == threadId)
                : q.Where(n => n.TaskId == taskId);
            return await q.ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true)) > 0;
        }

        public async Task<(int ChannelId, bool Pinned)?> TogglePinAsync(ChatAccess access, int messageId)
        {
            var message = await _db.ChatMessages.Include(m => m.Channel).FirstOrDefaultAsync(m => m.Id == messageId);
            if (message?.Channel == null || !CanView(access, message.Channel))
                return null;

            var isDm = message.Channel.Type == DmType;
            if (!isDm && message.UserId != access.User.Id && !access.CanPinMessages)
                return null;

            message.IsPinned = !message.IsPinned;
            _db.Logs.Add(new Log { Action = message.IsPinned ? "PIN_MESSAGE" : "UNPIN_MESSAGE", Details = $"message={messageId} channel={message.ChannelId}", UserId = access.User.Id, OrganizationId = access.Org.Id });
            await _db.SaveChangesAsync();
            return (message.ChannelId, message.IsPinned);
        }

        public async Task<Channel?> GetOrCreateDmAsync(ChatAccess access, int otherUserId)
        {
            if (otherUserId == access.User.Id)
                return null;

            if (!await _db.OrgMembers.AnyAsync(m => m.UserId == otherUserId && m.OrganizationId == access.Org.Id))
                return null;

            var key = DmKeyFor(access.User.Id, otherUserId);
            var channel = await _db.Channels.FirstOrDefaultAsync(c => c.OrganizationId == access.Org.Id && c.Type == DmType && c.DmKey == key);
            if (channel != null)
                return channel;

            channel = new Channel { Name = "dm", Category = "Личные", Type = DmType, DmKey = key, OrganizationId = access.Org.Id, CreatedAt = DateTime.Now };
            _db.Channels.Add(channel);
            await _db.SaveChangesAsync();
            return channel;
        }

        public static string NormalizeChannelName(string? name)
        {
            var normalized = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), @"\s+", "-");
            return normalized.Length > 64 ? normalized[..64] : normalized;
        }

        public static string NormalizeChannelType(string? type, string fallback = "text") =>
            ChannelTypes.Contains(type) ? type! : fallback;
    }
}
