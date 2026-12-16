using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Controllers;
using CipherTrack.Models;

namespace CipherTrack.Services
{
    /// <summary>Пользователь, его организация и права в ней. IsAdmin берётся из базы, а не из cookie.</summary>
    public sealed record ChatAccess(User User, Organization Org, List<OrgRole> Roles, List<string> Permissions)
    {
        public bool IsAdmin => User.IsAdmin;
        public List<string> UserRoles { get; } = BuildUserRoles(User);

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

        private static List<string> BuildUserRoles(User user)
        {
            var roles = ChatService.ParseJsonList(user.RolesJson);
            if (!string.IsNullOrWhiteSpace(user.Role) && !roles.Contains(user.Role))
                roles.Insert(0, user.Role);
            return roles;
        }
    }

    public sealed record MessageDto(
        int Id, int ChannelId, int UserId, string Name, string Avatar, string Role, string RoleColor,
        string Text, string CreatedAt, string Time, bool Pinned, bool Pro = false, string NameStyle = "", string Image = "");

    /// <summary>
    /// Кто сейчас в сети. Человек «в сети», пока у него открыт чат (SignalR) или он заходил на любую страницу
    /// за последние <see cref="ActiveWindow"/>. Режимы: "" — в сети, "dnd" — не беспокоить, "invisible" — для других не в сети.
    /// </summary>
    public static class PresenceTracker
    {
        public const string Online = "online", Dnd = "dnd", Invisible = "invisible", Offline = "offline";
        public static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(3);

        private static readonly ConcurrentDictionary<int, int> Connections = new();
        private static readonly ConcurrentDictionary<int, DateTime> LastSeen = new();
        private static readonly ConcurrentDictionary<int, string> Modes = new();

        /// <returns>true, если пользователь только что появился в сети.</returns>
        public static bool Connected(int userId)
        {
            LastSeen[userId] = DateTime.UtcNow;
            return Connections.AddOrUpdate(userId, 1, (_, n) => n + 1) == 1;
        }

        /// <returns>true, если у пользователя не осталось открытых подключений.</returns>
        public static bool Disconnected(int userId)
        {
            LastSeen[userId] = DateTime.UtcNow;
            while (Connections.TryGetValue(userId, out var n))
            {
                if (n <= 1)
                {
                    if (Connections.TryRemove(new KeyValuePair<int, int>(userId, n)))
                        return true;
                }
                else if (Connections.TryUpdate(userId, n - 1, n))
                {
                    return false;
                }
            }
            return false;
        }

        /// <summary>Отметка «был только что» — вызывается на каждом запросе вошедшего пользователя.</summary>
        /// <returns>true, если до этого человек считался не в сети (стоит сообщить остальным).</returns>
        public static bool Touch(int userId, string mode)
        {
            var wasOnline = IsOnline(userId);
            LastSeen[userId] = DateTime.UtcNow;
            Modes[userId] = NormalizeMode(mode);
            return !wasOnline;
        }

        public static void SetMode(int userId, string mode) => Modes[userId] = NormalizeMode(mode);

        public static string ModeOf(int userId) => Modes.TryGetValue(userId, out var m) ? m : "";

        public static string NormalizeMode(string? mode) => mode is Dnd or Invisible ? mode : "";

        /// <summary>Реально в сети (без учёта невидимки) — для панели платформы.</summary>
        public static bool IsOnline(int userId) =>
            Connections.ContainsKey(userId) ||
            (LastSeen.TryGetValue(userId, out var seen) && DateTime.UtcNow - seen < ActiveWindow);

        /// <summary>Что видят другие: online, dnd или offline (невидимка выглядит как offline).</summary>
        public static string StatusFor(int userId)
        {
            if (!IsOnline(userId)) return Offline;
            return ModeOf(userId) switch
            {
                Invisible => Offline,
                Dnd => Dnd,
                _ => Online
            };
        }

        /// <summary>Сколько пользователей сейчас в сети (для панели платформы).</summary>
        public static int OnlineCount
        {
            get
            {
                var cutoff = DateTime.UtcNow - ActiveWindow;
                var ids = new HashSet<int>(Connections.Keys);
                foreach (var pair in LastSeen)
                {
                    if (pair.Value >= cutoff) ids.Add(pair.Key);
                    else if (!Connections.ContainsKey(pair.Key)) LastSeen.TryRemove(pair); // давно ушёл — убираем
                }
                return ids.Count;
            }
        }
    }

    public class ChatService
    {
        public const int MaxMessageLength = 2000;
        public const string DmType = "dm";
        private static readonly string[] ChannelTypes = { "text", "announce", "locked" };

        private readonly AppDbContext _db;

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

        public async Task<ChatAccess?> GetAccessAsync(int userId)
        {
            var user = await _db.Users.FindAsync(userId);
            if (user == null || string.IsNullOrWhiteSpace(user.OrgCode))
                return null;

            var org = await _db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.InviteCode == user.OrgCode);
            if (org == null)
                return null;

            var roles = await _db.OrgRoles.AsNoTracking()
                .Where(r => r.OrganizationId == org.Id)
                .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                .ToListAsync();

            return new ChatAccess(user, org, roles, OrgMembership.PermissionsFor(roles, user.Role));
        }

        /// <summary>Кому показать уведомление о новом сообщении: все, кто видит канал, кроме автора.</summary>
        public async Task<List<int>> RecipientsAsync(ChatAccess sender, Channel channel)
        {
            if (channel.Type == DmType)
                return new List<int> { OtherDmUserId(channel, sender.User.Id) };

            var orgCode = sender.Org.InviteCode;
            var members = await _db.Users.AsNoTracking()
                .Where(u => u.OrgCode == orgCode && u.Id != sender.User.Id && !u.IsBanned)
                .Select(u => new User { Id = u.Id, Role = u.Role, RolesJson = u.RolesJson, IsAdmin = u.IsAdmin, OrgCode = u.OrgCode })
                .ToListAsync();
            return members
                .Where(u => CanView(new ChatAccess(u, sender.Org, sender.Roles, OrgMembership.PermissionsFor(sender.Roles, u.Role)), channel))
                .Select(u => u.Id)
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

        public async Task<List<Channel>> GetVisibleChannelsAsync(ChatAccess access)
        {
            var channels = await _db.Channels.AsNoTracking()
                .Where(c => c.OrganizationId == access.Org.Id && c.Type != DmType)
                .OrderBy(c => c.SortOrder).ThenBy(c => c.Id)
                .ToListAsync();
            return channels.Where(c => CanView(access, c)).ToList();
        }

        public async Task<List<Channel>> GetDirectChannelsAsync(ChatAccess access)
        {
            var me = access.User.Id.ToString();
            var dms = await _db.Channels.AsNoTracking()
                .Where(c => c.OrganizationId == access.Org.Id && c.Type == DmType &&
                            (c.DmKey.StartsWith(me + ":") || c.DmKey.EndsWith(":" + me)))
                .ToListAsync();
            return dms.Where(c => IsDmParticipant(c, access.User.Id)).ToList();
        }

        public async Task<Channel?> FindChannelAsync(int channelId) =>
            await _db.Channels.FirstOrDefaultAsync(c => c.Id == channelId);

        public async Task<List<MessageDto>> GetMessagesAsync(ChatAccess access, int channelId, int limit = 200)
        {
            var messages = await _db.ChatMessages.AsNoTracking()
                .Include(m => m.User)
                .Where(m => m.ChannelId == channelId)
                .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id)
                .Take(limit)
                .ToListAsync();
            messages.Reverse();
            return messages.Select(m => ToDto(m, access.Roles)).ToList();
        }

        public static MessageDto ToDto(ChatMessage m, IEnumerable<OrgRole> roles) => new(
            m.Id, m.ChannelId, m.UserId,
            m.User?.Name ?? "Удалённый пользователь",
            m.User?.AvatarUrl ?? "",
            m.User?.Role ?? "",
            RoleColor(roles, m.User?.Role),
            m.Text,
            UserTime.Iso(m.CreatedAt),
            m.CreatedAt.L().ToString("dd.MM HH:mm"),
            m.IsPinned,
            BillingService.IsPro(m.User),
            BillingService.IsPro(m.User) ? BillingService.SafeNameStyle(m.User!.NameStyle) : "",
            m.ImageId is int img ? $"/Files/{img}" : "");

        public async Task<MessageDto?> SendAsync(ChatAccess access, int channelId, string? text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0)
                return null;
            if (text.Length > MaxMessageLength)
                text = text[..MaxMessageLength];

            var channel = await FindChannelAsync(channelId);
            if (channel == null || !CanWriteTo(access, channel))
                return null;

            var message = new ChatMessage { ChannelId = channelId, UserId = access.User.Id, Text = text, CreatedAt = DateTime.Now, User = access.User };
            _db.ChatMessages.Add(message);
            await _db.SaveChangesAsync();
            return ToDto(message, access.Roles);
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
            return ToDto(message, access.Roles);
        }
        /// <returns>Канал удалённого сообщения или null, если удалять нельзя.</returns>
        public async Task<int?> DeleteMessageAsync(ChatAccess access, int messageId)
        {
            var message = await _db.ChatMessages.Include(m => m.Channel).FirstOrDefaultAsync(m => m.Id == messageId);
            if (message?.Channel == null || !CanView(access, message.Channel))
                return null;

            var isDm = message.Channel.Type == DmType;
            if (message.UserId != access.User.Id && (isDm || !access.CanDeleteMessages))
                return null;

            _db.ChatMessages.Remove(message);
            if (message.ImageId is int imageId)
                await _db.StoredFiles.Where(sf => sf.Id == imageId).ExecuteDeleteAsync(); // фото удаляется вместе с сообщением
            _db.Logs.Add(new Log { Action = "DELETE_MESSAGE", Details = $"message={messageId} channel={message.ChannelId}", UserId = access.User.Id });
            await _db.SaveChangesAsync();
            return message.ChannelId;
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
            _db.Logs.Add(new Log { Action = message.IsPinned ? "PIN_MESSAGE" : "UNPIN_MESSAGE", Details = $"message={messageId} channel={message.ChannelId}", UserId = access.User.Id });
            await _db.SaveChangesAsync();
            return (message.ChannelId, message.IsPinned);
        }

        public async Task<Channel?> GetOrCreateDmAsync(ChatAccess access, int otherUserId)
        {
            if (otherUserId == access.User.Id)
                return null;

            var other = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == otherUserId && u.OrgCode == access.Org.InviteCode);
            if (other == null)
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
