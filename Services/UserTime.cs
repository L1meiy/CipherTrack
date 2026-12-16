using System.Collections.Concurrent;

namespace CipherTrack.Services
{
    /// <summary>
    /// Время в часовом поясе того, кто смотрит страницу. Сервер (например, на хостинге в UTC) хранит своё местное время,
    /// а браузер сообщает пояс человека в cookie «ct-tz» (IANA, например Europe/Moscow) и «ct-tzo» (смещение в минутах).
    /// </summary>
    public static class UserTime
    {
        private static IHttpContextAccessor? _accessor;
        private static readonly ConcurrentDictionary<string, TimeZoneInfo?> Zones = new();

        public static void Configure(IHttpContextAccessor accessor) => _accessor = accessor;

        /// <summary>Переводит время сервера во время пользователя текущего запроса.</summary>
        public static DateTime L(this DateTime serverTime)
        {
            var utc = serverTime.Kind == DateTimeKind.Utc ? serverTime : TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(serverTime, DateTimeKind.Unspecified), TimeZoneInfo.Local);
            var request = _accessor?.HttpContext?.Request;
            if (request == null) return serverTime;

            var zone = FindZone(request.Cookies["ct-tz"]);
            if (zone != null) return TimeZoneInfo.ConvertTimeFromUtc(utc, zone);

            // Пояс не распознан — берём смещение, которое прислал браузер (минуты к UTC).
            if (int.TryParse(request.Cookies["ct-tzo"], out var offset) && offset >= -14 * 60 && offset <= 14 * 60)
                return DateTime.SpecifyKind(utc.AddMinutes(offset), DateTimeKind.Unspecified);

            return serverTime;
        }

        /// <summary>«Сейчас» по часам пользователя.</summary>
        public static DateTime Now => DateTime.Now.L();

        /// <summary>ISO-время со смещением: браузер сам покажет его в своём поясе.</summary>
        public static string Iso(DateTime serverTime) =>
            new DateTimeOffset(DateTime.SpecifyKind(serverTime, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(serverTime)).ToString("yyyy-MM-ddTHH:mm:sszzz");

        private static TimeZoneInfo? FindZone(string? id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 64) return null;
            if (Zones.TryGetValue(id, out var cached)) return cached;
            TimeZoneInfo? zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (Exception) { zone = null; }
            if (Zones.Count < 1000) Zones[id] = zone; // кэш не растёт бесконечно от мусорных значений
            return zone;
        }
    }
}
