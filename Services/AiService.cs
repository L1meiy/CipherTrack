using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CipherTrack.Services
{
    public sealed record AiMsg(string Role, string Content);
    public sealed record AiResult(bool Ok, string Text, string Error = "");

    /// <summary>
    /// Запросы к ИИ через Ollama Cloud (https://ollama.com/api/chat).
    /// Ключ берётся только из настройки Ollama:ApiKey (переменная окружения Ollama__ApiKey) — в коде и базе его нет.
    /// Модель — Ollama:Model, запасная — Ollama:FallbackModel. Тексты запросов в логи не пишутся.
    /// </summary>
    public sealed class AiService
    {
        private const string DefaultBase = "https://ollama.com";
        private const string DefaultModel = "deepseek-v4.1-flash";
        private const string DefaultFallback = "gpt-oss:20b";
        public const int PerHour = 40, PerMinute = 8;

        private readonly IHttpClientFactory _http;
        private readonly IConfiguration _config;
        private readonly ILogger<AiService> _log;
        private readonly SemaphoreSlim _gate = new(4);
        private readonly ConcurrentDictionary<int, Queue<DateTime>> _usage = new();

        public AiService(IHttpClientFactory http, IConfiguration config, ILogger<AiService> log)
        {
            _http = http; _config = config; _log = log;
        }

        private string Key => (_config["Ollama:ApiKey"] ?? "").Trim();
        private string BaseUrl => (_config["Ollama:BaseUrl"] ?? DefaultBase).TrimEnd('/');
        private string Model => string.IsNullOrWhiteSpace(_config["Ollama:Model"]) ? DefaultModel : _config["Ollama:Model"]!.Trim();
        private string Fallback => string.IsNullOrWhiteSpace(_config["Ollama:FallbackModel"]) ? DefaultFallback : _config["Ollama:FallbackModel"]!.Trim();

        /// <summary>ИИ подключён: на сервере задан ключ (или локальный адрес Ollama без ключа).</summary>
        public bool IsConfigured => Key.Length > 0 || !string.IsNullOrWhiteSpace(_config["Ollama:BaseUrl"]);

        public const string NotConfigured = "ИИ не настроен: администратор сервера должен добавить ключ Ollama (переменная Ollama__ApiKey).";

        /// <summary>Лимит запросов на человека, чтобы бесплатный ключ не закончился за час. Возвращает текст ошибки или null.</summary>
        public string? TryTake(int userId)
        {
            var now = DateTime.UtcNow;
            var q = _usage.GetOrAdd(userId, _ => new Queue<DateTime>());
            lock (q)
            {
                while (q.Count > 0 && now - q.Peek() > TimeSpan.FromHours(1)) q.Dequeue();
                if (q.Count >= PerHour) return $"Лимит ИИ — {PerHour} запросов в час. Попробуйте позже.";
                if (q.Count(t => now - t < TimeSpan.FromMinutes(1)) >= PerMinute) return "Слишком часто — подождите минуту.";
                q.Enqueue(now);
                return null;
            }
        }

        public async Task<AiResult> ChatAsync(IEnumerable<AiMsg> messages, int maxTokens = 900, double temperature = 0.3, bool json = false, CancellationToken ct = default)
        {
            if (!IsConfigured) return new AiResult(false, "", NotConfigured);
            var list = messages.ToList();
            if (!await _gate.WaitAsync(TimeSpan.FromSeconds(20), ct))
                return new AiResult(false, "", "ИИ сейчас занят другими запросами — попробуйте через минуту.");
            try
            {
                var first = await SendAsync(Model, list, maxTokens, temperature, json, ct);
                if (first.Ok || first.Status is not (HttpStatusCode.PaymentRequired or HttpStatusCode.NotFound or HttpStatusCode.BadRequest or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError) || Fallback == Model)
                    return first.Result;
                _log.LogWarning("Модель {Model} недоступна ({Status}), пробую {Fallback}", Model, (int?)first.Status, Fallback);
                return (await SendAsync(Fallback, list, maxTokens, temperature, json, ct)).Result;
            }
            finally { _gate.Release(); }
        }

        private sealed record Attempt(bool Ok, HttpStatusCode? Status, AiResult Result);

        private async Task<Attempt> SendAsync(string model, List<AiMsg> messages, int maxTokens, double temperature, bool json, CancellationToken ct, bool lean = false)
        {
            var body = new Dictionary<string, object?>
            {
                ["model"] = model,
                ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }),
                ["stream"] = false,
                ["options"] = new { temperature, num_predict = maxTokens },
            };
            // Рассуждения не нужны — быстрее и дешевле. У gpt-oss их нельзя выключить, только уменьшить.
            // lean — повтор без необязательных параметров, если модель их не поддерживает (400).
            if (!lean)
            {
                body["think"] = model.StartsWith("gpt-oss", StringComparison.OrdinalIgnoreCase) ? "low" : false;
                if (json) body["format"] = "json";
            }

            var client = _http.CreateClient("ollama");
            client.Timeout = TimeSpan.FromSeconds(100);
            using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/api/chat")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            if (Key.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);

            try
            {
                using var res = await client.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode)
                {
                    var apiError = ErrorText(text);
                    _log.LogWarning("Ollama ответил {Status} для модели {Model}: {Error}", (int)res.StatusCode, model, apiError);
                    if (res.StatusCode == HttpStatusCode.BadRequest && !lean)
                        return await SendAsync(model, messages, maxTokens, temperature, json, ct, lean: true);
                    var msg = res.StatusCode switch
                    {
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Ключ Ollama не принят — проверьте Ollama__ApiKey в настройках сервера.",
                        HttpStatusCode.TooManyRequests => "Лимит бесплатного тарифа Ollama исчерпан — попробуйте позже.",
                        HttpStatusCode.PaymentRequired => $"Ollama Cloud: закончился бесплатный лимит для модели {model}. Подождите сброса лимита, пополните счёт на ollama.com или выберите другую модель (переменная Ollama__Model).",
                        HttpStatusCode.NotFound => $"Модель {model} недоступна в Ollama Cloud.",
                        _ => $"ИИ временно недоступен (Ollama {(int)res.StatusCode}: {apiError}) — попробуйте ещё раз.",
                    };
                    return new Attempt(false, res.StatusCode, new AiResult(false, "", msg));
                }
                using var doc = JsonDocument.Parse(text);
                var content = doc.RootElement.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";
                content = Regex.Replace(content, @"<think>[\s\S]*?</think>", "").Trim();
                if (content.Length == 0) return new Attempt(false, res.StatusCode, new AiResult(false, "", "ИИ вернул пустой ответ — попробуйте переформулировать."));
                return new Attempt(true, res.StatusCode, new AiResult(true, content));
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return new Attempt(false, HttpStatusCode.GatewayTimeout, new AiResult(false, "", "ИИ думает слишком долго — попробуйте ещё раз или сократите запрос."));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException)
            {
                _log.LogWarning(ex, "Ошибка запроса к Ollama ({Model})", model);
                return new Attempt(false, HttpStatusCode.BadGateway, new AiResult(false, "", "Не удалось связаться с ИИ — попробуйте ещё раз."));
            }
        }

        /// <summary>Текст ошибки из ответа Ollama ({"error":"..."}), коротко — без данных пользователя.</summary>
        private static string ErrorText(string body)
        {
            try
            {
                using var d = JsonDocument.Parse(body);
                if (d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("error", out var e))
                    return Clip(e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString(), 160);
            }
            catch (JsonException) { }
            return Clip(Regex.Replace(body ?? "", @"<[^>]+>", " ").Trim(), 120);
        }

        /// <summary>Достаёт JSON-объект из ответа модели (на случай, если вокруг него есть текст).</summary>
        public static JsonElement? ParseJson(string text)
        {
            var start = text.IndexOf('{');
            var end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            try { return JsonDocument.Parse(text[start..(end + 1)]).RootElement.Clone(); }
            catch (JsonException) { return null; }
        }

        /// <summary>Обрезает текст для отправки в ИИ.</summary>
        public static string Clip(string? s, int max) =>
            string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..max] + "…";
    }
}
