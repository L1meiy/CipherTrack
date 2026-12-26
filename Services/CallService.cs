using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace CipherTrack.Services
{
    /// <summary>Участник звонка: одно окно (соединение SignalR) одного человека.</summary>
    public sealed class CallPeer
    {
        public required string ConnId { get; init; }
        public required int UserId { get; init; }
        public required string Name { get; init; }
        public string Avatar { get; init; } = "";
        public bool Mic { get; set; }
        public bool Cam { get; set; }
        public bool Screen { get; set; }
        public DateTime JoinedAt { get; init; } = DateTime.UtcNow;

        public object Dto() => new { conn = ConnId, userId = UserId, name = Name, avatar = Avatar, mic = Mic, cam = Cam, screen = Screen };
    }

    public sealed class CallRoom
    {
        public required int ChannelId { get; init; }
        public required int OrgId { get; init; }
        public DateTime StartedAt { get; init; } = DateTime.UtcNow;
        internal MinuteDraft Minutes { get; set; } = new();
        public List<CallPeer> Peers { get; } = new();
        /// <summary>Кто начал звонок.</summary>
        public int StartedBy { get; init; }
        /// <summary>Когда к звонку подключился кто-то кроме начавшего (для личных звонков — «ответил»).</summary>
        public DateTime? AnsweredAt { get; set; }
        /// <summary>Собеседник отклонил личный звонок.</summary>
        public bool Declined { get; set; }
    }

    /// <summary>
    /// Звонки в каналах организации: кто сейчас в какой комнате. Хранится в памяти сервера —
    /// после перезапуска окна звонков сами переподключаются. Медиа идёт напрямую между участниками (WebRTC),
    /// сервер только передаёт служебные сообщения о соединении.
    /// </summary>
    public sealed partial class CallService
    {
        public const int MaxPeers = 8;
        public const int MaxSignalLength = 60_000;

        private readonly object _lock = new();
        private readonly Dictionary<int, CallRoom> _rooms = new();
        private readonly Dictionary<string, int> _connRoom = new();

        public sealed record JoinResult(CallRoom? Room, List<object> Others, string? Error, bool Started, List<(string conn, int channelId)> Replaced);
        public sealed record LeaveResult(int ChannelId, bool Ended, int StartedBy, DateTime StartedAt, DateTime? AnsweredAt, bool Declined);

        public JoinResult Join(int orgId, int channelId, CallPeer peer)
        {
            lock (_lock)
            {
                // Один человек — в одном звонке: старое окно (или комнату) он покидает.
                var replaced = new List<(string, int)>();
                foreach (var (conn, chId) in _connRoom.ToList())
                {
                    if (conn == peer.ConnId || !_rooms.TryGetValue(chId, out var r)) continue;
                    if (r.Peers.Any(p => p.ConnId == conn && p.UserId == peer.UserId)) replaced.Add((conn, chId));
                }
                if (_connRoom.ContainsKey(peer.ConnId)) replaced.Add((peer.ConnId, _connRoom[peer.ConnId]));

                _rooms.TryGetValue(channelId, out var room);
                var freeSlots = room == null ? MaxPeers : MaxPeers - room.Peers.Count(p => !replaced.Any(x => x.Item1 == p.ConnId));
                if (freeSlots <= 0)
                    return new JoinResult(null, new(), $"В звонке уже {MaxPeers} человек — это максимум", false, new());

                foreach (var (conn, _) in replaced) RemoveLocked(conn);

                var started = false;
                if (!_rooms.TryGetValue(channelId, out room))
                {
                    room = new CallRoom { ChannelId = channelId, OrgId = orgId, StartedBy = peer.UserId };
                    _rooms[channelId] = room;
                    started = true;
                }
                else if (room.AnsweredAt == null && peer.UserId != room.StartedBy)
                    room.AnsweredAt = DateTime.UtcNow;
                var others = room.Peers.Select(p => p.Dto()).ToList();
                room.Minutes = new();
                room.Peers.Add(peer);
                _connRoom[peer.ConnId] = channelId;
                return new JoinResult(room, others, null, started, replaced.Where(x => x.Item1 != peer.ConnId).ToList());
            }
        }

        public LeaveResult? Leave(string connId)
        {
            lock (_lock) return RemoveLocked(connId);
        }

        private LeaveResult? RemoveLocked(string connId)
        {
            if (!_connRoom.Remove(connId, out var channelId) || !_rooms.TryGetValue(channelId, out var room))
                return null;
            room.Minutes = new();
            room.Peers.RemoveAll(p => p.ConnId == connId);
            var ended = room.Peers.Count == 0;
            if (ended) _rooms.Remove(channelId);
            return new LeaveResult(channelId, ended, room.StartedBy, room.StartedAt, room.AnsweredAt, room.Declined);
        }

        public int? RoomOf(string connId)
        {
            lock (_lock) return _connRoom.TryGetValue(connId, out var id) ? id : null;
        }

        public bool SameRoom(string a, string b)
        {
            lock (_lock) return _connRoom.TryGetValue(a, out var x) && _connRoom.TryGetValue(b, out var y) && x == y;
        }

        public object? SetState(string connId, bool mic, bool cam, bool screen)
        {
            lock (_lock)
            {
                if (!_connRoom.TryGetValue(connId, out var channelId) || !_rooms.TryGetValue(channelId, out var room)) return null;
                var p = room.Peers.FirstOrDefault(x => x.ConnId == connId);
                if (p == null) return null;
                p.Mic = mic; p.Cam = cam; p.Screen = screen;
                return p.Dto();
            }
        }

        /// <summary>Сводка для списка каналов: кто в звонке (по одному разу на человека).</summary>
        public object? Summary(int channelId)
        {
            lock (_lock)
            {
                if (!_rooms.TryGetValue(channelId, out var room)) return new { channelId, count = 0, startedAt = "", users = Array.Empty<object>() };
                var users = room.Peers.GroupBy(p => p.UserId).Select(g => g.First())
                    .Select(p => (object)new { id = p.UserId, name = p.Name, avatar = p.Avatar }).ToList();
                return new { channelId, count = users.Count, startedAt = DateTime.SpecifyKind(room.StartedAt, DateTimeKind.Utc).ToString("o"), users };
            }
        }

        public Dictionary<int, object> Summaries(IEnumerable<int> channelIds)
        {
            var res = new Dictionary<int, object>();
            lock (_lock)
                foreach (var id in channelIds)
                    if (_rooms.ContainsKey(id)) res[id] = Summary(id)!;
            return res;
        }

        public List<object> Peers(int channelId)
        {
            lock (_lock) return _rooms.TryGetValue(channelId, out var r) ? r.Peers.Select(p => p.Dto()).ToList() : new();
        }

        /// <summary>Личный звонок ещё ждёт ответа: в комнате только начавший. Отмечает отказ и возвращает true.</summary>
        public bool Decline(int channelId, int userId)
        {
            lock (_lock)
            {
                if (!_rooms.TryGetValue(channelId, out var room) || room.AnsweredAt != null || room.StartedBy == userId) return false;
                room.Declined = true;
                return true;
            }
        }

        /// <summary>Человек уже в каком-нибудь звонке (занят).</summary>
        public bool IsBusy(int userId)
        {
            lock (_lock) return _rooms.Values.Any(r => r.Peers.Any(p => p.UserId == userId));
        }
    }

    /// <summary>
    /// Серверы для соединения участников звонка (ICE). STUN бесплатный всегда; TURN-ретранслятор — если в настройках
    /// сервера есть ключ Cloudflare (Turn__CloudflareKeyId + Turn__CloudflareApiToken) или свой TURN (Turn__Urls, Turn__Username, Turn__Credential).
    /// Ключи живут только в переменных окружения сервера, в браузер уходят временные логины.
    /// </summary>
    public sealed class IceService
    {
        private readonly IHttpClientFactory _http;
        private readonly IConfiguration _cfg;
        private readonly ILogger<IceService> _log;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private JsonElement? _cached;
        private DateTime _cachedUntil;

        public IceService(IHttpClientFactory http, IConfiguration cfg, ILogger<IceService> log)
        {
            _http = http; _cfg = cfg; _log = log;
        }

        private string? Cfg(string key, string env) =>
            (_cfg[$"Turn:{key}"] is string v && v.Trim().Length > 0) ? v.Trim()
            : (Environment.GetEnvironmentVariable(env) is string e && e.Trim().Length > 0 ? e.Trim() : null);

        public bool HasTurn =>
            (Cfg("CloudflareKeyId", "CLOUDFLARE_TURN_KEY_ID") != null && Cfg("CloudflareApiToken", "CLOUDFLARE_TURN_API_TOKEN") != null)
            || Cfg("Urls", "TURN_URLS") != null;

        public async Task<object> GetAsync()
        {
            var list = new List<object>
            {
                new { urls = new[] { "stun:stun.cloudflare.com:3478", "stun:stun.l.google.com:19302" } }
            };

            var urls = Cfg("Urls", "TURN_URLS");
            if (urls != null)
                list.Add(new
                {
                    urls = urls.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    username = Cfg("Username", "TURN_USERNAME") ?? "",
                    credential = Cfg("Credential", "TURN_CREDENTIAL") ?? ""
                });

            var cf = await CloudflareAsync();
            if (cf is JsonElement servers && servers.ValueKind == JsonValueKind.Array)
                foreach (var s in servers.EnumerateArray()) list.Add(s);

            return new { iceServers = list, relay = cf != null || urls != null };
        }

        private async Task<JsonElement?> CloudflareAsync()
        {
            var keyId = Cfg("CloudflareKeyId", "CLOUDFLARE_TURN_KEY_ID");
            var token = Cfg("CloudflareApiToken", "CLOUDFLARE_TURN_API_TOKEN");
            if (keyId == null || token == null) return null;
            if (DateTime.UtcNow < _cachedUntil) return _cached;

            await _gate.WaitAsync();
            try
            {
                if (DateTime.UtcNow < _cachedUntil) return _cached;
                var client = _http.CreateClient("turn");
                client.Timeout = TimeSpan.FromSeconds(8);
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"https://rtc.live.cloudflare.com/v1/turn/keys/{Uri.EscapeDataString(keyId)}/credentials/generate-ice-servers");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                // Логины живут сутки, раздаём их не дольше 12 часов — звонок не оборвётся посередине.
                req.Content = new StringContent("{\"ttl\":86400}", Encoding.UTF8, "application/json");
                using var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode)
                {
                    _log.LogWarning("Cloudflare TURN: HTTP {Status}", (int)resp.StatusCode);
                    _cachedUntil = DateTime.UtcNow.AddMinutes(2); // не долбим API при ошибке ключа
                    return _cached;
                }
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (!doc.RootElement.TryGetProperty("iceServers", out var ice)) return _cached;
                var arr = ice.ValueKind == JsonValueKind.Array ? ice : JsonDocument.Parse("[" + ice.GetRawText() + "]").RootElement;
                _cached = arr.Clone();
                _cachedUntil = DateTime.UtcNow.AddHours(12);
                return _cached;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _log.LogWarning("Cloudflare TURN недоступен: {Message}", ex.Message);
                _cachedUntil = DateTime.UtcNow.AddMinutes(2);
                return _cached;
            }
            finally { _gate.Release(); }
        }
    }
}
