using System.Net.Http.Headers;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using CipherTrack.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services;

public sealed record Signup(string Email, string Name = "", string Login = "", string PasswordHash = "",
    string Invite = "", string Organization = "", string Color = "", int ChangeUserId = 0,
    string PreviousEmail = "", bool Profile = false, int ResetUserId = 0)
{
    /// <summary>Сброс пароля. ResetUserId = -1 — аккаунта нет: письмо не уходит, но ответ страницы такой же.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsReset => ResetUserId != 0;
    // Сброс и регистрация с одним адресом не должны затирать коды друг друга.
    [System.Text.Json.Serialization.JsonIgnore] public string Key => IsReset ? "reset:" + Email : Email;
    [System.Text.Json.Serialization.JsonIgnore] public string Back => IsReset ? "/Auth/Forgot" : ChangeUserId != 0 ? (Profile ? "/Profile/Index" : "/Settings/Index") :
        Organization.Length > 0 ? "/Auth/CreateOrg" : "/Auth/Register";
}

public sealed class EmailVerification(AppDbContext db, IConfiguration config, IDataProtectionProvider protection,
    IHttpClientFactory clients, ILogger<EmailVerification> logger)
{
    private sealed record Contents(Signup Draft, string Code);
    public const string Cookie = "CipherTrack.EmailChallenge";
    public const int MaxAttempts = 5;
    private readonly IDataProtector _protector = protection.CreateProtector("CipherTrack.EmailChallenge.v1");
    private string Key => config["RESEND_API_KEY"]?.Trim() ?? "";
    private string Sender => config["EMAIL_FROM"]?.Trim() ?? "";
    // После задания обоих параметров ошибки доставки никогда не отключают проверку.
    public bool Enabled => Key.Length != 0 && Sender.Length != 0;
    public static string Normalize(string? value) => (value ?? "").Trim().ToLowerInvariant();
    public static bool Valid(string email) =>
        email.Length is > 3 and <= 120 && !email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) &&
        !email.Contains("..") && MailAddress.TryCreate(email, out var a) && a.Address == email &&
        a.User.Length <= 64 && !a.User.StartsWith('.') && !a.User.EndsWith('.') &&
        a.Host.Contains('.') && Uri.CheckHostName(a.Host) == UriHostNameType.Dns &&
        !a.Host.EndsWith('.') && !a.Host.Contains('_');

    public Task<bool> Taken(string email, int exceptId = 0) =>
        db.Users.AnyAsync(u => u.Id != exceptId && (u.EmailKey == email || u.Email.ToLower() == email));

    public async Task<(bool Pending, string? Error)> ChangeAsync(HttpContext http, User user, string? input, bool profile)
    {
        var email = Normalize(input);
        // Пустое поле в профиле и у старых аккаунтов без почты означает «не менять».
        if (email == Normalize(user.Email) || (email.Length == 0 && (profile || user.Email.Length == 0))) return (false, null);
        if (!Valid(email)) return (false, "Укажите действующий адрес электронной почты");
        if (await Taken(email, user.Id)) return (false, "Этот адрес уже используется");
        if (Enabled || user.EmailConfirmedAt != null)
        {
            var draft = new Signup(email, ChangeUserId: user.Id, PreviousEmail: user.Email, Profile: profile);
            var error = await SendAsync(http, draft);
            return (error == null, error);
        }
        user.Email = user.EmailKey = email;
        return (false, null);
    }

    public async Task<string?> SendAsync(HttpContext http, Signup draft)
    {
        if (!Enabled || !Valid(Sender)) return "Не настроен адрес отправителя. Обратитесь к администратору.";
        if (draft.IsReset && ResetLimited(draft.Email)) return "Слишком много запросов на этот адрес. Попробуйте через час.";
        var now = DateTime.UtcNow;
        var cutoff = now.AddMinutes(-1);
        const string delay = "Код уже запрошен. Повторите через минуту.";
        await db.EmailChallenges.Where(c => c.ExpiresAt <= now).ExecuteDeleteAsync();
        var existing = await db.EmailChallenges.AsNoTracking().FirstOrDefaultAsync(c => c.Email == draft.Key);
        if (existing?.SentAt > cutoff) return delay;
        // Код сброса открывает чужой аккаунт, поэтому он длиннее.
        var code = draft.IsReset
            ? RandomNumberGenerator.GetInt32(100000000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture)
            : RandomNumberGenerator.GetInt32(1000000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var entry = new EmailChallenge
        {
            Email = draft.Key, Ticket = ticket, SentAt = now, ExpiresAt = now.AddMinutes(10),
            Payload = _protector.Protect(JsonSerializer.Serialize(new Contents(draft, code)))
        };
        if (existing == null)
        {
            db.EmailChallenges.Add(entry);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException) { db.Entry(entry).State = EntityState.Detached; return delay; }
        }
        else
        {
            var updated = await db.EmailChallenges.Where(c => c.Email == draft.Key && c.Ticket == existing.Ticket && c.SentAt <= cutoff)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Ticket, ticket).SetProperty(c => c.SentAt, now)
                    .SetProperty(c => c.ExpiresAt, entry.ExpiresAt).SetProperty(c => c.Payload, entry.Payload).SetProperty(c => c.Attempts, 0));
            if (updated == 0) return delay;
        }

        if (draft.IsReset) CountReset(draft.Email);
        if (draft.ResetUserId < 0)
        {
            SetCookie(http, ticket);
            return null;
        }

        string purpose = draft.IsReset ? "сброс пароля в CipherTrack" : draft.ChangeUserId == 0 ? "создание аккаунта в CipherTrack" : "смену почты в CipherTrack";
        string text = $"Подтвердите {purpose}.\n\nВаш код: {code}\n\nВведите его в том же окне в течение 10 минут. Никому не сообщайте код. Если вы не отправляли запрос, проигнорируйте это письмо.";
        using var req = new HttpRequestMessage(HttpMethod.Post, "emails");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        req.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        req.Content = JsonContent.Create(new
        {
            from = $"CipherTrack <{Sender}>", to = new[] { draft.Email },
            subject = "Подтвердите " + purpose, text,
            html = $"""
                <div lang="ru" style="max-width:480px;margin:auto;font:16px/1.5 Arial;color:#19212e">
                <b style="color:#1364b1">CipherTrack</b><h2>Подтвердите {purpose}</h2>
                <p>Введите код в окне, где начали подтверждение.</p>
                <div style="padding:18px;background:#edf5ff;text-align:center;font-size:32px;letter-spacing:6px"><strong>{code}</strong></div>
                <p>Код действует 10 минут. Никому его не сообщайте.</p>
                <p>Если вы не отправляли запрос, просто проигнорируйте письмо.</p></div>
                """
        });
        try
        {
            using var response = await clients.CreateClient("registration").SendAsync(req);
            if (response.IsSuccessStatusCode)
            {
                SetCookie(http, ticket);
                return null;
            }
            logger.LogWarning("Email verification provider returned HTTP {Status}", (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Email verification delivery failed ({Type})", ex.GetType().Name);
        }
        // Не оставляем рабочим код, доставку которого провайдер не подтвердил.
        await db.EmailChallenges.Where(c => c.Ticket == ticket).ExecuteDeleteAsync();
        return "Не удалось отправить письмо. Проверьте адрес и попробуйте ещё раз позже.";
    }

    private static void SetCookie(HttpContext http, string ticket) =>
        http.Response.Cookies.Append(Cookie, ticket, new CookieOptions
        {
            HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Lax,
            Path = "/Auth", MaxAge = TimeSpan.FromMinutes(10), IsEssential = true
        });

    // Не больше 10 писем о сбросе в час на адрес: защита и от перебора кодов, и от засыпания письмами.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Count, DateTime Since)> Resets = new();
    private static bool ResetLimited(string email) =>
        Resets.TryGetValue(email, out var r) && r.Count >= 10 && DateTime.UtcNow - r.Since < TimeSpan.FromHours(1);
    private static void CountReset(string email)
    {
        var now = DateTime.UtcNow;
        Resets.AddOrUpdate(email, _ => (1, now), (_, r) => now - r.Since >= TimeSpan.FromHours(1) ? (1, now) : (r.Count + 1, r.Since));
        if (Resets.Count > 5000)
            foreach (var key in Resets.Where(r => now - r.Value.Since >= TimeSpan.FromHours(1)).Select(r => r.Key).ToList())
                Resets.TryRemove(key, out _);
    }

    /// <summary>Чей пароль сбрасывать по этому адресу: сначала подтверждённая почта.</summary>
    public Task<User?> OwnerAsync(string email) =>
        db.Users.Where(u => !u.IsBanned && (u.EmailKey == email || u.Email.ToLower() == email))
            .OrderBy(u => u.EmailConfirmedAt == null).ThenBy(u => u.Id).FirstOrDefaultAsync();

    public async Task<(EmailChallenge Row, Signup Draft, string Code)?> PendingAsync(HttpContext http)
    {
        var ticket = http.Request.Cookies[Cookie];
        if (ticket?.Length != 64) return null;
        var row = await db.EmailChallenges.AsNoTracking().SingleOrDefaultAsync(c => c.Ticket == ticket && c.ExpiresAt > DateTime.UtcNow);
        if (row == null) return null;
        try
        {
            var payload = JsonSerializer.Deserialize<Contents>(_protector.Unprotect(row.Payload));
            if (payload == null || payload.Draft.Key != row.Email) return null;
            var signedIn = int.TryParse(http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id);
            if (payload.Draft.ChangeUserId != (signedIn ? id : 0)) return null;
            return (row, payload.Draft, payload.Code);
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { return null; }
    }
}
