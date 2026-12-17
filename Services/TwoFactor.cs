using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using QRCoder;

namespace CipherTrack.Services
{
    /// <summary>
    /// Двухфакторный вход: одноразовые коды из приложения-аутентификатора (TOTP, RFC 6238: SHA-1, 6 цифр, 30 секунд)
    /// и резервные коды. Секрет хранится в базе зашифрованным (Data Protection), резервные коды — только хешами.
    /// </summary>
    public sealed class TwoFactor
    {
        public const string PendingCookie = "CipherTrack.2fa";
        public const int RecoveryCount = 10;
        private const int Step = 30;
        private const int Digits = 6;
        private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan SetupLifetime = TimeSpan.FromMinutes(20);

        private readonly IDataProtector _secrets;
        private readonly ITimeLimitedDataProtector _pending;
        private readonly ITimeLimitedDataProtector _setup;

        public TwoFactor(IDataProtectionProvider dp)
        {
            _secrets = dp.CreateProtector("CipherTrack.TwoFactor.Secret.v1");
            _pending = dp.CreateProtector("CipherTrack.TwoFactor.Pending.v1").ToTimeLimitedDataProtector();
            _setup = dp.CreateProtector("CipherTrack.TwoFactor.Setup.v1").ToTimeLimitedDataProtector();
        }

        // ---------- Секрет ----------

        public static string NewSecret() => Base32Encode(RandomNumberGenerator.GetBytes(20));

        public string ProtectSecret(string base32) => _secrets.Protect(base32);

        public string? UnprotectSecret(string? stored)
        {
            if (string.IsNullOrEmpty(stored)) return null;
            try { return _secrets.Unprotect(stored); } catch (CryptographicException) { return null; }
        }

        /// <summary>Секрет на время настройки: живёт в скрытом поле формы, привязан к пользователю, 20 минут.</summary>
        public string ProtectSetup(int userId, string base32) => _setup.Protect(userId + "|" + base32, SetupLifetime);

        public string? UnprotectSetup(int userId, string? token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            try
            {
                var parts = _setup.Unprotect(token).Split('|');
                return parts.Length == 2 && parts[0] == userId.ToString() ? parts[1] : null;
            }
            catch (CryptographicException) { return null; }
        }

        // ---------- Вход в два шага ----------

        public string ProtectPending(int userId, bool remember) => _pending.Protect($"{userId}|{(remember ? 1 : 0)}", PendingLifetime);

        public (int UserId, bool Remember)? UnprotectPending(string? token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            try
            {
                var parts = _pending.Unprotect(token).Split('|');
                if (parts.Length == 2 && int.TryParse(parts[0], out var id)) return (id, parts[1] == "1");
            }
            catch (CryptographicException) { }
            return null;
        }

        // ---------- Коды ----------

        /// <summary>Проверяет код с допуском ±1 шаг (часы телефона могут спешить). Повтор уже использованного шага отклоняется.</summary>
        public static bool VerifyCode(string base32, string? code, long lastUsedStep, out long usedStep)
        {
            usedStep = 0;
            var digits = new string((code ?? "").Where(char.IsDigit).ToArray());
            if (digits.Length != Digits) return false;
            byte[] key;
            try { key = Base32Decode(base32); } catch (FormatException) { return false; }
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / Step;
            for (long s = now - 1; s <= now + 1; s++)
            {
                if (s <= lastUsedStep) continue;
                if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Compute(key, s)), Encoding.ASCII.GetBytes(digits)))
                {
                    usedStep = s;
                    return true;
                }
            }
            return false;
        }

        private static string Compute(byte[] key, long step)
        {
            var counter = BitConverter.GetBytes(step);
            if (BitConverter.IsLittleEndian) Array.Reverse(counter);
            using var hmac = new HMACSHA1(key);
            var hash = hmac.ComputeHash(counter);
            int offset = hash[^1] & 0x0F;
            int bin = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
            return (bin % 1_000_000).ToString("D6");
        }

        /// <summary>Только для тестов и отладки: текущий код по секрету.</summary>
        public static string CurrentCode(string base32) => Compute(Base32Decode(base32), DateTimeOffset.UtcNow.ToUnixTimeSeconds() / Step);

        // ---------- Резервные коды ----------

        private const string CodeAlphabet = "abcdefghjkmnpqrstuvwxyz23456789"; // без похожих символов

        public static List<string> NewRecoveryCodes()
        {
            var list = new List<string>();
            for (int i = 0; i < RecoveryCount; i++)
            {
                var chars = new char[8];
                for (int j = 0; j < 8; j++) chars[j] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
                list.Add(new string(chars, 0, 4) + "-" + new string(chars, 4, 4));
            }
            return list;
        }

        public static string HashRecovery(string code) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeRecovery(code))));

        private static string NormalizeRecovery(string code) =>
            new string((code ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

        public static string RecoveryJson(IEnumerable<string> codes) => JsonSerializer.Serialize(codes.Select(HashRecovery).ToList());

        public static List<string> ParseRecovery(string? json)
        {
            try { return JsonSerializer.Deserialize<List<string>>(string.IsNullOrWhiteSpace(json) ? "[]" : json) ?? new(); }
            catch (JsonException) { return new(); }
        }

        /// <summary>Если код подходит — убирает его из списка (каждый код одноразовый) и возвращает true.</summary>
        public static bool UseRecovery(List<string> hashes, string? code)
        {
            if (NormalizeRecovery(code ?? "").Length != 8) return false;
            var h = HashRecovery(code!);
            var hit = hashes.FirstOrDefault(x => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(x), Encoding.ASCII.GetBytes(h)));
            if (hit == null) return false;
            hashes.Remove(hit);
            return true;
        }

        // ---------- QR ----------

        public static string OtpUri(string account, string base32) =>
            $"otpauth://totp/{Uri.EscapeDataString("CipherTrack:" + account)}?secret={base32}&issuer=CipherTrack&algorithm=SHA1&digits=6&period=30";

        public static string QrSvg(string text)
        {
            using var gen = new QRCodeGenerator();
            using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
            var svg = new SvgQRCode(data);
            return svg.GetGraphic(6, "#0b1220", "#ffffff", true, SvgQRCode.SizingMode.ViewBoxAttribute);
        }

        /// <summary>Секрет группами по 4 — удобно вводить вручную.</summary>
        public static string Pretty(string base32) =>
            string.Join(" ", Enumerable.Range(0, (base32.Length + 3) / 4).Select(i => base32.Substring(i * 4, Math.Min(4, base32.Length - i * 4))));

        // ---------- Base32 (RFC 4648, без «=») ----------

        private const string B32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        public static string Base32Encode(byte[] data)
        {
            var sb = new StringBuilder();
            int buffer = 0, bits = 0;
            foreach (var b in data)
            {
                buffer = (buffer << 8) | b; bits += 8;
                while (bits >= 5) { sb.Append(B32[(buffer >> (bits - 5)) & 31]); bits -= 5; }
            }
            if (bits > 0) sb.Append(B32[(buffer << (5 - bits)) & 31]);
            return sb.ToString();
        }

        public static byte[] Base32Decode(string s)
        {
            s = s.Replace(" ", "").TrimEnd('=').ToUpperInvariant();
            var bytes = new List<byte>();
            int buffer = 0, bits = 0;
            foreach (var c in s)
            {
                int v = B32.IndexOf(c);
                if (v < 0) throw new FormatException("bad base32");
                buffer = (buffer << 5) | v; bits += 5;
                if (bits >= 8) { bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF)); bits -= 8; }
            }
            return bytes.ToArray();
        }
    }
}
