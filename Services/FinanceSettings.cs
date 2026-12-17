using System.Text.Json;

namespace CipherTrack.Services
{
    /// <summary>Личные настройки финансов: валюта, уведомления, бюджеты и копилки. Хранятся JSON-ом в Users.FinanceJson.</summary>
    public sealed class FinanceSettings
    {
        public const int MaxBudgets = 20;
        public const int MaxGoals = 12;

        public string Currency { get; set; } = "USD";
        /// <summary>Уведомлять об операциях в кассе организации.</summary>
        public bool NotifyOrg { get; set; } = true;
        /// <summary>Предупреждать, когда бюджет категории почти или полностью израсходован.</summary>
        public bool NotifyBudget { get; set; } = true;
        /// <summary>Операции в кассе от этой суммы помечаются как крупные (0 — не выделять).</summary>
        public decimal BigThreshold { get; set; }
        public List<FinBudget> Budgets { get; set; } = new();
        public List<FinGoal> Goals { get; set; } = new();

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public static FinanceSettings Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new FinanceSettings();
            try
            {
                var s = JsonSerializer.Deserialize<FinanceSettings>(json, Json) ?? new FinanceSettings();
                s.Budgets ??= new();
                s.Goals ??= new();
                return s;
            }
            catch (JsonException)
            {
                return new FinanceSettings();
            }
        }

        public string ToJson() => JsonSerializer.Serialize(this, Json);
    }

    public sealed class FinBudget
    {
        public string Category { get; set; } = "";
        public decimal Limit { get; set; }
        public string Currency { get; set; } = "USD";
    }

    public sealed class FinGoal
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public decimal Target { get; set; }
        public decimal Saved { get; set; }
        public string Currency { get; set; } = "USD";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }
}
