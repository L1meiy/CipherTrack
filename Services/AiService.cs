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
    /// Запросы к ИИ. Два провайдера, ключи — только из настроек сервера (переменные окружения), в коде и базе их нет:
    ///  • Google Gemini — Gemini__ApiKey (или GEMINI_API_KEY / GOOGLE_API_KEY); модель Gemini__Model, запасная Gemini__FallbackModel.
    ///  • Ollama Cloud — Ollama__ApiKey; модель Ollama__Model, запасная Ollama__FallbackModel.
    /// Если задан ключ Gemini — используется он. Тексты запросов в логи не пишутся.
    /// </summary>
    public sealed class AiService
    {
        private const string OllamaBase = "https://ollama.com";
        private const string GeminiBase = "https://generativelanguage.googleapis.com";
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

        private string Cfg(params string[] keys)
        {
            foreach (var k in keys)
            {
                var v = _config[k];
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            return "";
        }

        private string GeminiKey => Cfg("Gemini:ApiKey", "GEMINI_API_KEY", "GOOGLE_API_KEY");
        private string OllamaKey => Cfg("Ollama:ApiKey");
        private bool UseGemini => GeminiKey.Length > 0 || Cfg("Gemini:BaseUrl").Length > 0;

        private string Model => UseGemini ? Or(Cfg("Gemini:Model"), "gemini-flash-latest") : Or(Cfg("Ollama:Model"), "deepseek-v4.1-flash");
        private string Fallback => UseGemini ? Or(Cfg("Gemini:FallbackModel"), "gemini-2.5-flash") : Or(Cfg("Ollama:FallbackModel"), "gpt-oss:20b");
        private static string Or(string v, string d) => v.Length > 0 ? v : d;

        /// <summary>Название провайдера для подписей в интерфейсе.</summary>
        public string ProviderName => UseGemini ? "Google Gemini" : "Ollama Cloud";

        /// <summary>ИИ подключён: на сервере задан ключ (или локальный адрес без ключа).</summary>
        public bool IsConfigured => UseGemini || OllamaKey.Length > 0 || Cfg("Ollama:BaseUrl").Length > 0;

        public const string NotConfigured = "ИИ не настроен: администратор сервера должен добавить ключ (переменная Gemini__ApiKey или Ollama__ApiKey).";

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
                var model = Model; var fallback = Fallback;
                var first = await SendAsync(model, list, maxTokens, temperature, json, ct);
                if (first.Ok || fallback == model || first.Status is not (HttpStatusCode.PaymentRequired or HttpStatusCode.NotFound or HttpStatusCode.BadRequest
                        or HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.InternalServerError))
                    return first.Result;
                _log.LogWarning("Модель {Model} недоступна ({Status}), пробую {Fallback}", model, (int?)first.Status, fallback);
                var second = await SendAsync(fallback, list, maxTokens, temperature, json, ct);
                return second.Ok || second.Status == HttpStatusCode.NotFound ? (second.Ok ? second.Result : first.Result) : second.Result;
            }
            finally { _gate.Release(); }
        }

        private sealed record Attempt(bool Ok, HttpStatusCode? Status, AiResult Result);

        /// <summary>lean — повтор без необязательных параметров (рассуждения, JSON-режим), если модель их не поддерживает (400).</summary>
        private async Task<Attempt> SendAsync(string model, List<AiMsg> messages, int maxTokens, double temperature, bool json, CancellationToken ct, bool lean = false)
        {
            var gemini = UseGemini;
            var provider = gemini ? "Gemini" : "Ollama";
            using var req = gemini ? GeminiRequest(model, messages, maxTokens, temperature, json, lean) : OllamaRequest(model, messages, maxTokens, temperature, json, lean);
            var client = _http.CreateClient("ollama");
            client.Timeout = TimeSpan.FromSeconds(100);

            try
            {
                using var res = await client.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode)
                {
                    var apiError = ErrorText(text);
                    _log.LogWarning("{Provider} ответил {Status} для модели {Model}: {Error}", provider, (int)res.StatusCode, model, apiError);
                    if (res.StatusCode == HttpStatusCode.BadRequest && !lean && !IsKeyError(apiError))
                        return await SendAsync(model, messages, maxTokens, temperature, json, ct, lean: true);
                    var keyVar = gemini ? "Gemini__ApiKey" : "Ollama__ApiKey";
                    var modelVar = gemini ? "Gemini__Model" : "Ollama__Model";
                    var msg = res.StatusCode switch
                    {
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"Ключ {provider} не принят — проверьте {keyVar} в настройках сервера.",
                        HttpStatusCode.BadRequest when IsKeyError(apiError) => $"Ключ {provider} не принят — проверьте {keyVar} в настройках сервера.",
                        HttpStatusCode.TooManyRequests => $"Лимит бесплатного тарифа {provider} на сейчас исчерпан — подождите минуту и попробуйте снова.",
                        HttpStatusCode.PaymentRequired => $"{provider}: закончился бесплатный лимит для модели {model}. Подождите сброса лимита или выберите другую модель ({modelVar}).",
                        HttpStatusCode.NotFound => $"Модель {model} недоступна в {provider} — укажите другую в {modelVar}.",
                        _ => $"ИИ временно недоступен ({provider} {(int)res.StatusCode}: {apiError}) — попробуйте ещё раз.",
                    };
                    return new Attempt(false, res.StatusCode, new AiResult(false, "", msg));
                }

                using var doc = JsonDocument.Parse(text);
                var content = gemini ? GeminiText(doc.RootElement) : OllamaText(doc.RootElement);
                content = Regex.Replace(content, @"<think>[\s\S]*?</think>", "").Trim();
                if (content.Length == 0)
                    return new Attempt(false, res.StatusCode, new AiResult(false, "", "ИИ вернул пустой ответ — попробуйте переформулировать."));
                return new Attempt(true, res.StatusCode, new AiResult(true, content));
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return new Attempt(false, HttpStatusCode.GatewayTimeout, new AiResult(false, "", "ИИ думает слишком долго — попробуйте ещё раз или сократите запрос."));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException)
            {
                _log.LogWarning(ex, "Ошибка запроса к {Provider} ({Model})", provider, model);
                return new Attempt(false, HttpStatusCode.BadGateway, new AiResult(false, "", "Не удалось связаться с ИИ — попробуйте ещё раз."));
            }
        }

        private static bool IsKeyError(string apiError) =>
            apiError.Contains("API key", StringComparison.OrdinalIgnoreCase) || apiError.Contains("API_KEY", StringComparison.Ordinal);

        // ---------- Ollama ----------

        private HttpRequestMessage OllamaRequest(string model, List<AiMsg> messages, int maxTokens, double temperature, bool json, bool lean)
        {
            var body = new Dictionary<string, object?>
            {
                ["model"] = model,
                ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }),
                ["stream"] = false,
                ["options"] = new { temperature, num_predict = maxTokens },
            };
            if (!lean)
            {
                // Рассуждения не нужны — быстрее и дешевле. У gpt-oss их нельзя выключить, только уменьшить.
                body["think"] = model.StartsWith("gpt-oss", StringComparison.OrdinalIgnoreCase) ? "low" : false;
                if (json) body["format"] = "json";
            }
            var req = new HttpRequestMessage(HttpMethod.Post, Or(Cfg("Ollama:BaseUrl"), OllamaBase).TrimEnd('/') + "/api/chat")
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            if (OllamaKey.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OllamaKey);
            return req;
        }

        private static string OllamaText(JsonElement root) =>
            root.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";

        // ---------- Google Gemini ----------

        private HttpRequestMessage GeminiRequest(string model, List<AiMsg> messages, int maxTokens, double temperature, bool json, bool lean)
        {
            var system = string.Join("\n\n", messages.Where(m => m.Role == "system").Select(m => m.Content));
            var contents = new List<object>();
            foreach (var m in messages.Where(m => m.Role != "system"))
            {
                var role = m.Role == "assistant" ? "model" : "user";
                if (contents.Count == 0 && role == "model") continue; // разговор должен начинаться с человека
                contents.Add(new { role, parts = new[] { new { text = m.Content } } });
            }

            var gen = new Dictionary<string, object?>
            {
                ["temperature"] = temperature,
                // У «думающих» моделей рассуждения тоже тратят лимит ответа — оставляем запас.
                ["maxOutputTokens"] = maxTokens + 2048,
            };
            if (!lean)
            {
                if (json) gen["responseMimeType"] = "application/json";
                gen["thinkingConfig"] = new { thinkingBudget = 0 };
            }
            var body = new Dictionary<string, object?> { ["contents"] = contents, ["generationConfig"] = gen };
            if (system.Length > 0) body["systemInstruction"] = new { parts = new[] { new { text = system } } };

            var url = Or(Cfg("Gemini:BaseUrl"), GeminiBase).TrimEnd('/') + "/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent";
            var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            if (GeminiKey.Length > 0) req.Headers.Add("x-goog-api-key", GeminiKey);
            return req;
        }

        private static string GeminiText(JsonElement root)
        {
            if (!root.TryGetProperty("candidates", out var cands) || cands.ValueKind != JsonValueKind.Array || cands.GetArrayLength() == 0) return "";
            var cand = cands[0];
            if (!cand.TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array) return "";
            var sb = new StringBuilder();
            foreach (var p in parts.EnumerateArray())
            {
                if (p.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True) continue; // скрытые рассуждения
                if (p.TryGetProperty("text", out var t)) sb.Append(t.GetString());
            }
            return sb.ToString();
        }

        // ---------- общее ----------

        /// <summary>Текст ошибки из ответа ИИ ({"error":"..."} у Ollama, {"error":{"message":"..."}} у Gemini) — коротко, без данных пользователя.</summary>
        private static string ErrorText(string body)
        {
            try
            {
                using var d = JsonDocument.Parse(body);
                var root = d.RootElement.ValueKind == JsonValueKind.Array && d.RootElement.GetArrayLength() > 0 ? d.RootElement[0] : d.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var e))
                {
                    if (e.ValueKind == JsonValueKind.String) return Clip(e.GetString(), 160);
                    if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m)) return Clip(m.GetString(), 160);
                    return Clip(e.ToString(), 160);
                }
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
