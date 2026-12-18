using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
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
        string Text, string CreatedAt, string Time, bool Pinned, bool Pro = false, string NameStyle = "", string Image = "",
        string File = "", string FileKind = "", string FileName = "", int FileSize = 0, int Duration = 0);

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
        private static readonly ConcurrentDictionary<int, string> OrgCodes = new();
        /// <summary>Последний статус, который мы сообщили организации, — чтобы рассылать только изменения.</summary>
        private static readonly ConcurrentDictionary<int, string> Announced = new();

        public static void Connected(int userId, string? orgCode)
        {
            LastActive[userId] = DateTime.UtcNow; // открыл страницу — значит, активен
            if (orgCode != null) OrgCodes[userId] = orgCode;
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
        public static void Touch(int userId, string mode, string? orgCode)
        {
            LastActive[userId] = DateTime.UtcNow;
            Modes[userId] = NormalizeMode(mode);
            if (orgCode != null) OrgCodes[userId] = orgCode;
        }

        public static void SetMode(int userId, string mode) => Modes[userId] = NormalizeMode(mode);

        public static string ModeOf(int userId) => Modes.TryGetValue(userId, out var m) ? m : "";

        public static string? OrgCodeOf(int userId) => OrgCodes.TryGetValue(userId, out var c) ? c : null;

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
    /// и сразу сообщает это его организации — без этого «в сети» висело бы до обновления страницы.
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
                    foreach (var (id, status) in changes)
                    {
                        var orgCode = PresenceTracker.OrgCodeOf(id);
                        if (string.IsNullOrWhiteSpace(orgCode)) continue;
                        var orgId = await db.Organizations.AsNoTracking().Where(o => o.InviteCode == orgCode).Select(o => (int?)o.Id).FirstOrDefaultAsync(stoppingToken);
                        if (orgId != null)
                            await hub.Clients.Group(CipherTrack.Hubs.ChatHub.OrgGroup(orgId.Value)).SendAsync("presence", id, status, stoppingToken);
                    }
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

            return new ChatAccess(user, org, roles, OrgMembership.ForUser(roles, user));
        }

        /// <summary>Кому показать уведомление о новом сообщении: все, кто видит канал, кроме автора.</summary>
        public async Task<List<int>> RecipientsAsync(ChatAccess sender, Channel channel)
        {
            if (channel.Type == DmType)
                return new List<int> { OtherDmUserId(channel, sender.User.Id) };

            var orgCode = sender.Org.InviteCode;
            var members = await _db.Users.AsNoTracking()
                .Where(u => u.OrgCode == orgCode && u.Id != sender.User.Id && !u.IsBanned)
                .Select(u => new User { Id = u.Id, Role = u.Role, RolesJson = u.RolesJson, ExtraPermsJson = u.ExtraPermsJson, IsAdmin = u.IsAdmin, OrgCode = u.OrgCode })
                .ToListAsync();
            return members
                .Where(u => CanView(new ChatAccess(u, sender.Org, sender.Roles, OrgMembership.ForUser(sender.Roles, u)), channel))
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
            m.ImageId is int img ? $"/Files/{img}" : "",
            m.FileId is int fid ? $"/Files/{fid}" : "",
            m.FileId != null ? m.FileKind : "",
            m.FileId != null ? m.FileName : "",
            m.FileId != null ? m.FileSize : 0,
            m.FileId != null ? m.Duration : 0);

        /// <summary>Короткое описание сообщения для уведомлений и закрепов: текст, иначе «Фото», «Голосовое», имя файла.</summary>
        public static string Preview(string? text, bool hasImage, string? fileKind, string? fileName)
        {
            if (!string.IsNullOrWhiteSpace(text)) return text;
            if (hasImage) return "Фото";
            if (fileKind == "voice") return "🎤 Голосовое сообщение";
            if (fileKind == "file") return "📎 " + fileName;
            return "";
        }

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
            return (ToDto(message, access.Roles), null);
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
            if (message.FileId is int fileId)
                await _db.StoredFiles.Where(sf => sf.Id == fileId).ExecuteDeleteAsync(); // и файл или голосовое тоже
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
