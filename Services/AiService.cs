using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CipherTrack.Services
{
    public sealed record AiMsg(string Role, string Content);
    public sealed record AiResult(bool Ok, string Text, string Error = "");

    /// <summary>Тип запроса: короткий (нужна скорость) или длинный текст (нужны качество и большой контекст).</summary>
    public enum AiSpeed { Fast, Long }

    /// <summary>
    /// Запросы к ИИ. Ключи — только из настроек сервера (переменные окружения), в коде и базе их нет:
    ///  • Groq — GROQ_API_KEY (или Groq__ApiKey); модель Groq__Model, запасная Groq__FallbackModel. Самый быстрый.
    ///  • Google Gemini — GEMINI_API_KEY (или Gemini__ApiKey / GOOGLE_API_KEY); Gemini__Model, Gemini__FallbackModel.
    ///  • Ollama Cloud — Ollama__ApiKey; Ollama__Model, Ollama__FallbackModel.
    /// Короткие запросы идут сначала в Groq, длинные (сводки, отчёты) — сначала в Gemini.
    /// Если провайдер не ответил (лимит, сбой), запрос уходит следующему. Тексты запросов в логи не пишутся.
    /// </summary>
    public sealed class AiService
    {
        public const int PerHour = 40, PerMinute = 8;

        private readonly IHttpClientFactory _http;
        private readonly IConfiguration _config;
        private readonly ILogger<AiService> _log;
        private readonly SemaphoreSlim _gate = new(4);
        private readonly ConcurrentDictionary<int, Queue<DateTime>> _usage = new();
        // Модели, которые не принимают доп. параметры (рассуждения, JSON-режим): сразу шлём им упрощённый запрос.
        private readonly ConcurrentDictionary<string, bool> _leanModels = new();

        public AiService(IHttpClientFactory http, IConfiguration config, ILogger<AiService> log)
        {
            _http = http; _config = config; _log = log;
        }

        private enum Kind { Groq, Gemini, Ollama }

        private sealed record Provider(Kind Kind, string Name, string Key, string BaseUrl, string Model, string Fallback, string KeyVar, string ModelVar);

        private string Cfg(params string[] keys)
        {
            foreach (var k in keys)
            {
                var v = _config[k];
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            return "";
        }

        private static string Or(string v, string d) => v.Length > 0 ? v : d;

        private Provider? Groq()
        {
            var key = Cfg("Groq:ApiKey", "GROQ_API_KEY");
            var url = Cfg("Groq:BaseUrl");
            if (key.Length == 0 && url.Length == 0) return null;
            return new Provider(Kind.Groq, "Groq", key, Or(url, "https://api.groq.com/openai/v1"),
                Or(Cfg("Groq:Model"), "openai/gpt-oss-120b"), Or(Cfg("Groq:FallbackModel"), "openai/gpt-oss-20b"), "GROQ_API_KEY", "Groq__Model");
        }

        private Provider? Gemini()
        {
            var key = Cfg("Gemini:ApiKey", "GEMINI_API_KEY", "GOOGLE_API_KEY");
            var url = Cfg("Gemini:BaseUrl");
            if (key.Length == 0 && url.Length == 0) return null;
            return new Provider(Kind.Gemini, "Google Gemini", key, Or(url, "https://generativelanguage.googleapis.com"),
                Or(Cfg("Gemini:Model"), "gemini-flash-latest"), Or(Cfg("Gemini:FallbackModel"), "gemini-2.5-flash"), "GEMINI_API_KEY", "Gemini__Model");
        }

        private Provider? Ollama()
        {
            var key = Cfg("Ollama:ApiKey");
            var url = Cfg("Ollama:BaseUrl");
            if (key.Length == 0 && url.Length == 0) return null;
            return new Provider(Kind.Ollama, "Ollama Cloud", key, Or(url, "https://ollama.com"),
                Or(Cfg("Ollama:Model"), "deepseek-v4.1-flash"), Or(Cfg("Ollama:FallbackModel"), "gpt-oss:20b"), "Ollama__ApiKey", "Ollama__Model");
        }

        private List<Provider> Providers(AiSpeed speed)
        {
            var order = speed == AiSpeed.Fast
                ? new[] { Groq(), Gemini(), Ollama() }
                : new[] { Gemini(), Groq(), Ollama() };
            return order.Where(p => p != null).Select(p => p!).ToList();
        }

        /// <summary>Названия подключённых провайдеров для подписей в интерфейсе.</summary>
        public string ProviderName
        {
            get
            {
                var names = Providers(AiSpeed.Fast).Select(p => p.Name).ToList();
                return names.Count == 0 ? "ИИ" : names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " и " + names[^1];
            }
        }

        /// <summary>ИИ подключён: на сервере задан хотя бы один ключ.</summary>
        public bool IsConfigured => Providers(AiSpeed.Fast).Count > 0;

        public const string NotConfigured = "ИИ не настроен: администратор сервера должен добавить ключ (GROQ_API_KEY, GEMINI_API_KEY или Ollama__ApiKey).";

        /// <summary>Лимит запросов на человека, чтобы бесплатные ключи не закончились за час. Возвращает текст ошибки или null.</summary>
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

        public async Task<AiResult> ChatAsync(IEnumerable<AiMsg> messages, int maxTokens = 900, double temperature = 0.3, bool json = false,
            CancellationToken ct = default, AiSpeed speed = AiSpeed.Fast)
        {
            var providers = Providers(speed);
            if (providers.Count == 0) return new AiResult(false, "", NotConfigured);
            var list = messages.ToList();
            if (!await _gate.WaitAsync(TimeSpan.FromSeconds(20), ct))
                return new AiResult(false, "", "ИИ сейчас занят другими запросами — попробуйте через минуту.");
            try
            {
                var clock = Stopwatch.StartNew();
                AiResult? firstError = null;
                foreach (var p in providers)
                {
                    if (clock.Elapsed > TimeSpan.FromSeconds(80)) break; // не держим человека дольше полутора минут
                    var a = await SendAsync(p, p.Model, list, maxTokens, temperature, json, ct);
                    if (!a.Ok && p.Fallback != p.Model && a.Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.GatewayTimeout) && !a.KeyError)
                    {
                        _log.LogWarning("{Provider}: модель {Model} не ответила ({Status}), пробую {Fallback}", p.Name, p.Model, (int?)a.Status, p.Fallback);
                        var b = await SendAsync(p, p.Fallback, list, maxTokens, temperature, json, ct);
                        if (b.Ok || b.Status != HttpStatusCode.NotFound) a = b;
                    }
                    if (a.Ok) return a.Result;
                    firstError ??= a.Result;
                    _log.LogWarning("{Provider} не ответил ({Status}), пробую следующий провайдер", p.Name, (int?)a.Status);
                }
                return firstError ?? new AiResult(false, "", "ИИ временно недоступен — попробуйте ещё раз.");
            }
            finally { _gate.Release(); }
        }

        private sealed record Attempt(bool Ok, HttpStatusCode? Status, AiResult Result, bool KeyError = false);

        /// <summary>lean — повтор без необязательных параметров (рассуждения, JSON-режим), если модель их не поддерживает (400).</summary>
        private async Task<Attempt> SendAsync(Provider p, string model, List<AiMsg> messages, int maxTokens, double temperature, bool json, CancellationToken ct, bool lean = false)
        {
            if (!lean && _leanModels.ContainsKey(p.Kind + "/" + model)) lean = true;
            using var req = p.Kind switch
            {
                Kind.Groq => GroqRequest(p, model, messages, maxTokens, temperature, json, lean),
                Kind.Gemini => GeminiRequest(p, model, messages, maxTokens, temperature, json, lean),
                _ => OllamaRequest(p, model, messages, maxTokens, temperature, json, lean),
            };
            var client = _http.CreateClient("ollama");
            client.Timeout = TimeSpan.FromSeconds(p.Kind == Kind.Groq ? 30 : 60);

            try
            {
                using var res = await client.SendAsync(req, ct);
                var text = await res.Content.ReadAsStringAsync(ct);
                if (!res.IsSuccessStatusCode)
                {
                    var apiError = ErrorText(text);
                    var keyError = res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || IsKeyError(apiError);
                    _log.LogWarning("{Provider} ответил {Status} для модели {Model}: {Error}", p.Name, (int)res.StatusCode, model, apiError);
                    if (res.StatusCode == HttpStatusCode.BadRequest && !lean && !keyError)
                    {
                        _leanModels[p.Kind + "/" + model] = true;
                        return await SendAsync(p, model, messages, maxTokens, temperature, json, ct, lean: true);
                    }
                    var msg = keyError
                        ? $"Ключ {p.Name} не принят — проверьте {p.KeyVar} в настройках сервера."
                        : res.StatusCode switch
                        {
                            HttpStatusCode.TooManyRequests or HttpStatusCode.RequestEntityTooLarge => $"Лимит бесплатного тарифа {p.Name} на сейчас исчерпан — подождите минуту и попробуйте снова.",
                            HttpStatusCode.PaymentRequired => $"{p.Name}: закончился бесплатный лимит для модели {model}. Подождите сброса лимита или выберите другую модель ({p.ModelVar}).",
                            HttpStatusCode.NotFound => $"Модель {model} недоступна в {p.Name} — укажите другую в {p.ModelVar}.",
                            _ => $"ИИ временно недоступен ({p.Name} {(int)res.StatusCode}: {apiError}) — попробуйте ещё раз.",
                        };
                    return new Attempt(false, res.StatusCode, new AiResult(false, "", msg), keyError);
                }

                using var doc = JsonDocument.Parse(text);
                var content = p.Kind switch
                {
                    Kind.Groq => GroqText(doc.RootElement),
                    Kind.Gemini => GeminiText(doc.RootElement),
                    _ => OllamaText(doc.RootElement),
                };
                content = Regex.Replace(content, @"<think>[\s\S]*?</think>", "").Trim();
                if (content.Length == 0)
                    return new Attempt(false, res.StatusCode, new AiResult(false, "", "ИИ вернул пустой ответ — попробуйте переформулировать."));
                return new Attempt(true, res.StatusCode, new AiResult(true, content));
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                _log.LogWarning("{Provider}: модель {Model} не ответила вовремя", p.Name, model);
                return new Attempt(false, HttpStatusCode.GatewayTimeout, new AiResult(false, "", "ИИ думает слишком долго — попробуйте ещё раз или сократите запрос."));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException)
            {
                _log.LogWarning(ex, "Ошибка запроса к {Provider} ({Model})", p.Name, model);
                return new Attempt(false, HttpStatusCode.BadGateway, new AiResult(false, "", "Не удалось связаться с ИИ — попробуйте ещё раз."));
            }
        }

        private static bool IsKeyError(string apiError) =>
            apiError.Contains("API key", StringComparison.OrdinalIgnoreCase) || apiError.Contains("API_KEY", StringComparison.Ordinal);

        private static StringContent JsonBody(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        // ---------- Groq (совместим с OpenAI) ----------

        private static HttpRequestMessage GroqRequest(Provider p, string model, List<AiMsg> messages, int maxTokens, double temperature, bool json, bool lean)
        {
            var reasoning = model.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase);
            var body = new Dictionary<string, object?>
            {
                ["model"] = model,
                ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }),
                ["temperature"] = temperature,
                // Рассуждения gpt-oss тоже входят в лимит ответа — оставляем запас.
                ["max_tokens"] = maxTokens + (reasoning ? 1024 : 0),
                ["stream"] = false,
            };
            if (!lean)
            {
                if (reasoning) body["reasoning_effort"] = "low";
                if (json) body["response_format"] = new { type = "json_object" };
            }
            var req = new HttpRequestMessage(HttpMethod.Post, p.BaseUrl.TrimEnd('/') + "/chat/completions") { Content = JsonBody(body) };
            if (p.Key.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.Key);
            return req;
        }

        private static string GroqText(JsonElement root)
        {
            if (!root.TryGetProperty("choices", out var ch) || ch.ValueKind != JsonValueKind.Array || ch.GetArrayLength() == 0) return "";
            return ch[0].TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
        }

        // ---------- Ollama ----------

        private static HttpRequestMessage OllamaRequest(Provider p, string model, List<AiMsg> messages, int maxTokens, double temperature, bool json, bool lean)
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
            var req = new HttpRequestMessage(HttpMethod.Post, p.BaseUrl.TrimEnd('/') + "/api/chat") { Content = JsonBody(body) };
            if (p.Key.Length > 0) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.Key);
            return req;
        }

        private static string OllamaText(JsonElement root) =>
            root.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c) ? c.GetString() ?? "" : "";

        // ---------- Google Gemini ----------

        private static HttpRequestMessage GeminiRequest(Provider p, string model, List<AiMsg> messages, int maxTokens, double temperature, bool json, bool lean)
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

            var url = p.BaseUrl.TrimEnd('/') + "/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent";
            var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonBody(body) };
            if (p.Key.Length > 0) req.Headers.Add("x-goog-api-key", p.Key);
            return req;
        }

        private static string GeminiText(JsonElement root)
        {
            if (!root.TryGetProperty("candidates", out var cands) || cands.ValueKind != JsonValueKind.Array || cands.GetArrayLength() == 0) return "";
            var cand = cands[0];
            if (!cand.TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array) return "";
            var sb = new StringBuilder();
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True) continue; // скрытые рассуждения
                if (part.TryGetProperty("text", out var t)) sb.Append(t.GetString());
            }
            return sb.ToString();
        }

        // ---------- общее ----------

        /// <summary>Текст ошибки из ответа ИИ ({"error":"..."} или {"error":{"message":"..."}}) — коротко, без данных пользователя.</summary>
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
