using System.Security.Cryptography;
using System.Text;

namespace CipherTrack.Services
{
    /// <summary>Одноразовые токены доступа в официальные организации.</summary>
    public static class OrgTokens
    {
        // Crockford base32: без I, L, O, U — их легко спутать при вводе.
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        /// <summary>Новый код вида CT-XXXX-XXXX-XXXX (12 символов base32 = 60 бит случайности).</summary>
        public static string NewCode()
        {
            var sb = new StringBuilder("CT");
            for (var group = 0; group < 3; group++)
            {
                sb.Append('-');
                for (var i = 0; i < 4; i++)
                    sb.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
            }
            return sb.ToString();
        }

        /// <summary>Приводит введённый код к виду из базы: без пробелов по краям и внутри, заглавными буквами.</summary>
        public static string Normalize(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            var sb = new StringBuilder(input.Length);
            foreach (var ch in input.Trim())
                if (!char.IsWhiteSpace(ch)) sb.Append(char.ToUpperInvariant(ch));
            return sb.ToString();
        }
    }
}
