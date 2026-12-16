namespace CipherTrack.Services
{
    /// <summary>
    /// Хеширование паролей (BCrypt). Стоимость 10 — рекомендуемый минимум OWASP: на бесплатном сервере
    /// с маленьким процессором проверка занимает ~0,3–0,6 с вместо ~1,5 с при стоимости 11.
    /// Пароли со старой стоимостью пересчитываются при следующем успешном входе.
    /// </summary>
    public static class Passwords
    {
        public const int WorkFactor = 10;

        public static string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, WorkFactor);

        public static bool Verify(string password, string hash)
        {
            try { return BCrypt.Net.BCrypt.Verify(password, hash); }
            catch (BCrypt.Net.SaltParseException) { return false; }
        }

        /// <summary>true — хеш сделан с другой стоимостью и его стоит пересчитать.</summary>
        public static bool NeedsRehash(string hash) =>
            hash.Length < 7 || !int.TryParse(hash.AsSpan(4, 2), out var cost) || cost != WorkFactor;
    }
}
