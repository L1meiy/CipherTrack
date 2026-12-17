using System.Globalization;
using System.Text.RegularExpressions;

namespace CipherTrack.Services
{
    /// <summary>Результат разбора быстрой записи («кофе 250», «+50к зарплата», «такси 300 руб»).</summary>
    public sealed class QuickEntry
    {
        public bool Ok { get; set; }
        public string Error { get; set; } = "";
        public decimal Amount { get; set; }
        public bool IsIncome { get; set; }
        public string Currency { get; set; } = "USD";
        public string Category { get; set; } = "другое";
        public string Comment { get; set; } = "";
        /// <summary>Откуда взята категория: history (по прошлым записям) | keyword | default.</summary>
        public string CategorySource { get; set; } = "default";
    }

    /// <summary>
    /// Разбор строки свободного текста в операцию. Понимает знак (+ доход, − расход), множители (к, тыс, млн),
    /// валюты ($, руб, €, грн…), слова-подсказки дохода (зарплата, премия…) и угадывает категорию —
    /// сначала по прошлым операциям человека, затем по словарю.
    /// </summary>
    public static class FinanceQuick
    {
        private static readonly Regex Number = new(
            @"(?<sign>[+\-−])?\s*(?<num>\d{1,3}(?:[  ]\d{3})+(?:[.,]\d{1,2})?|\d+(?:[.,]\d{1,2})?)\s*(?<mul>млн|тыс|к|k)?(?![\p{L}\d])",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly (string Code, string[] Tokens)[] CurrencyWords =
        {
            ("USD", new[] { "$", "usd", "долл", "бакс" }),
            ("EUR", new[] { "€", "eur", "евро" }),
            ("RUB", new[] { "₽", "rub", "руб", "р" }),
            ("UAH", new[] { "₴", "uah", "грн", "гривн" }),
            ("KZT", new[] { "₸", "kzt", "тг", "тенге" }),
            ("GBP", new[] { "£", "gbp", "фунт" }),
            ("BTC", new[] { "₿", "btc", "биткоин" }),
        };

        private static readonly string[] IncomeWords =
            { "зарплат", "зп", "аванс", "премия", "премию", "доход", "получил", "получила", "кэшбек", "кешбэк", "кэшбэк", "возврат", "продал", "продажа", "фриланс", "гонорар", "проценты", "дивиденд", "взнос", "взносы", "пополнение" };

        private static readonly (string Category, string[] Stems)[] PersonalKeywords =
        {
            ("питание", new[] { "кофе", "обед", "ужин", "завтрак", "еда", "продукт", "магазин", "пятерочк", "пятёрочк", "магнит", "ашан", "лента", "перекрест", "вкусвилл", "ресторан", "кафе", "пицц", "бургер", "шаурм", "суши", "роллы", "доставк", "самокат", "чай", "хлеб", "молоко" }),
            ("транспорт", new[] { "такси", "метро", "бензин", "топливо", "заправк", "автобус", "проезд", "электричк", "парковк", "uber", "убер", "каршеринг", "самолет", "самолёт", "билет", "поезд" }),
            ("жильё", new[] { "аренд", "квартир", "коммунал", "жкх", "свет", "электричеств", "интернет", "ипотек", "газ", "вода" }),
            ("развлечения", new[] { "кино", "игр", "steam", "стим", "подписк", "netflix", "spotify", "концерт", "бар", "клуб", "боулинг", "театр", "музей" }),
            ("здоровье", new[] { "аптек", "врач", "лекарств", "стоматолог", "зуб", "спортзал", "фитнес", "анализ", "клиник", "массаж" }),
            ("покупки", new[] { "одежд", "обувь", "кроссовк", "wildberries", "вайлдберриз", "озон", "ozon", "техник", "телефон", "наушник", "подарок", "косметик" }),
            ("зарплата", new[] { "зарплат", "зп", "аванс", "премия", "премию" }),
        };

        private static readonly (string Category, string[] Stems)[] OrgKeywords =
        {
            ("взносы", new[] { "взнос", "членск" }),
            ("продажи", new[] { "продаж", "продал", "оплата от", "клиент" }),
            ("зарплата", new[] { "зарплат", "зп", "аванс", "премия", "оклад" }),
            ("закупки", new[] { "закуп", "товар", "материал", "оборудован", "канцеляр" }),
            ("аренда", new[] { "аренд", "офис", "помещен" }),
            ("транспорт", new[] { "такси", "бензин", "доставк", "логистик", "транспорт" }),
            ("налоги", new[] { "налог", "ндс", "ндфл", "пошлин", "взнос в фонд" }),
            ("маркетинг", new[] { "реклам", "маркетинг", "продвижен", "таргет", "smm", "баннер" }),
        };

        /// <param name="history">Первое слово комментария → самая частая категория в прошлых операциях человека.</param>
        public static QuickEntry Parse(string? text, string defaultCurrency, bool forOrg,
                                       IReadOnlyDictionary<string, string>? history, IReadOnlyCollection<string> allowedCurrencies)
        {
            var r = new QuickEntry { Currency = defaultCurrency };
            var s = (text ?? "").Trim();
            if (s.Length == 0) { r.Error = "Напиши, например: кофе 250"; return r; }
            if (s.Length > 200) s = s[..200];

            var m = Number.Match(s);
            if (!m.Success) { r.Error = "Не вижу суммы — добавь число, например: такси 300"; return r; }

            var numText = m.Groups["num"].Value.Replace(" ", "").Replace(" ", "").Replace(',', '.');
            if (!decimal.TryParse(numText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            { r.Error = "Не получилось прочитать сумму"; return r; }
            var mul = m.Groups["mul"].Value.ToLowerInvariant();
            if (mul is "к" or "k" or "тыс") amount *= 1000m;
            else if (mul == "млн") amount *= 1_000_000m;
            amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
            if (amount <= 0) { r.Error = "Сумма должна быть больше нуля"; return r; }
            if (amount > 1_000_000_000_000m) { r.Error = "Слишком большая сумма"; return r; }
            r.Amount = amount;

            // Всё, кроме суммы, — описание. Валюта вырезается из него отдельно.
            var rest = (s[..m.Index] + " " + s[(m.Index + m.Length)..]).Trim();
            var words = Regex.Split(rest.ToLowerInvariant(), @"[\s,.;:!?()]+").Where(w => w.Length > 0).ToList();

            foreach (var (code, tokens) in CurrencyWords)
            {
                var hit = words.FirstOrDefault(w => tokens.Any(t => t.Length <= 1 ? w == t : w.StartsWith(t)));
                if (hit == null && tokens.Any(t => t.Length == 1 && !char.IsLetterOrDigit(t[0]) && rest.Contains(t))) hit = tokens.First(t => t.Length == 1 && rest.Contains(t));
                if (hit != null && !allowedCurrencies.Contains(code))
                {
                    r.Error = $"Валюта {code} здесь недоступна. Можно: {string.Join(", ", allowedCurrencies)}";
                    return r;
                }
                if (hit != null)
                {
                    r.Currency = code;
                    rest = Regex.Replace(rest, @"(?<![\p{L}])" + Regex.Escape(hit) + @"\p{L}*", "", RegexOptions.IgnoreCase).Trim();
                    words.Remove(hit);
                    break;
                }
            }
            if (!allowedCurrencies.Contains(r.Currency)) r.Currency = allowedCurrencies.First();

            var sign = m.Groups["sign"].Value;
            r.IsIncome = sign == "+" || (sign.Length == 0 && words.Any(w => IncomeWords.Any(k => w.StartsWith(k))));

            r.Comment = Regex.Replace(rest, @"\s{2,}", " ").Trim(' ', ',', '-', '—', '+');
            if (r.Comment.Length > 0) r.Comment = char.ToUpper(r.Comment[0]) + r.Comment[1..];
            if (r.Comment.Length > 300) r.Comment = r.Comment[..300];

            // Категория: сначала как раньше записывал сам человек, потом словарь.
            var first = words.FirstOrDefault(w => w.Any(char.IsLetter));
            if (first != null && history != null && history.TryGetValue(first, out var learned))
            {
                r.Category = learned;
                r.CategorySource = "history";
            }
            else
            {
                foreach (var (cat, stems) in forOrg ? OrgKeywords : PersonalKeywords)
                {
                    if (words.Any(w => stems.Any(st => w.StartsWith(st))) || stems.Any(st => st.Contains(' ') && rest.Contains(st, StringComparison.OrdinalIgnoreCase)))
                    {
                        r.Category = cat;
                        r.CategorySource = "keyword";
                        break;
                    }
                }
            }
            if (r.Category == "зарплата" && sign.Length == 0 && !forOrg) r.IsIncome = true;

            r.Ok = true;
            return r;
        }

        /// <summary>Словарь «первое слово комментария → категория» по прошлым операциям (берётся самая частая).</summary>
        public static Dictionary<string, string> BuildHistory(IEnumerable<(string Comment, string Category)> past)
        {
            return past
                .Select(p => (Word: Regex.Split((p.Comment ?? "").ToLowerInvariant(), @"[\s,.;:!?()]+").FirstOrDefault(w => w.Length > 1 && w.Any(char.IsLetter)), p.Category))
                .Where(p => p.Word != null && !string.IsNullOrWhiteSpace(p.Category) && p.Category != "другое")
                .GroupBy(p => p.Word!)
                .ToDictionary(g => g.Key, g => g.GroupBy(x => x.Category).OrderByDescending(c => c.Count()).First().Key);
        }
    }
}
