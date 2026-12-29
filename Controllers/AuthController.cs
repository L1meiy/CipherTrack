using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.RateLimiting;

namespace CipherTrack.Controllers
{
    public class AuthController : Controller
    {
        private readonly AppDbContext _db;
        private readonly CipherTrack.Services.TwoFactor _tf;

        private readonly EmailVerification _mail;
        public AuthController(AppDbContext db, CipherTrack.Services.TwoFactor tf, EmailVerification mail)
        {
            _db = db;
            _tf = tf;
            _mail = mail;
        }

        public IActionResult Login()
        {
            if (User.Identity?.IsAuthenticated == true)
                return RedirectToAction("Index", "Dashboard");

            ViewBag.Error = TempData["LoginErr"] as string;
            ViewBag.Ok = TempData["LoginOk"] as string ?? (Request.Query["changed"] == "1" ? "Пароль аккаунта изменён. Войдите с новым паролем." : null);
            return View();
        }

        // ===================== Забыли пароль =====================

        [HttpGet]
        public IActionResult Forgot()
        {
            if (User.Identity?.IsAuthenticated == true) return Redirect("/Settings/Index");
            ViewBag.MailOn = _mail.Enabled;
            return View();
        }

        [HttpPost, EnableRateLimiting("registration")]
        public async Task<IActionResult> Forgot(string? email)
        {
            if (User.Identity?.IsAuthenticated == true) return Redirect("/Settings/Index");
            ViewBag.MailOn = _mail.Enabled;
            var address = EmailVerification.Normalize(email);
            ViewBag.Email = address;
            if (!_mail.Enabled) return View();
            if (!EmailVerification.Valid(address)) return FormError("Forgot", "Укажите адрес электронной почты, на который зарегистрирован аккаунт");
            // Есть ли такой аккаунт, не сообщаем: страница с кодом открывается в любом случае.
            var user = await _mail.OwnerAsync(address);
            var draft = new Signup(address, PasswordHash: user?.PasswordHash ?? "", ResetUserId: user?.Id ?? -1);
            var error = await _mail.SendAsync(HttpContext, draft);
            return error != null ? FormError("Forgot", error) : RedirectToAction(nameof(VerifyEmail));
        }

        private async Task<IActionResult> CompleteReset(Signup draft, string ticket, string password)
        {
            await using var tx = await _db.Database.BeginTransactionAsync();
            var claimed = await _db.EmailChallenges.Where(c => c.Ticket == ticket &&
                c.Attempts < EmailVerification.MaxAttempts && c.ExpiresAt > DateTime.UtcNow).ExecuteDeleteAsync();
            var user = claimed != 1 ? null : await _db.Users.FirstOrDefaultAsync(u => u.Id == draft.ResetUserId);
            // Пока шло письмо, пароль или почту могли сменить — тогда код уже не действует.
            if (user == null || user.IsBanned || user.PasswordHash != draft.PasswordHash ||
                EmailVerification.Normalize(user.Email) != draft.Email) return Expired();
            Response.Cookies.Delete(EmailVerification.Cookie, new CookieOptions { Path = "/Auth" });
            Response.Cookies.Delete(CipherTrack.Services.TwoFactor.PendingCookie, new CookieOptions { Path = "/Auth" });
            AccountSecurity.SetPassword(user, password);
            user.EmailConfirmedAt ??= DateTime.UtcNow;
            _db.Logs.Add(new Log { Action = "RESET_PASSWORD", Details = $"user={user.Id} via=email", UserId = user.Id });
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            FailedLogins.TryRemove(FailKey(user.Login), out _);
            FailedLogins.TryRemove(FailKey(user.Email), out _);
            AccountSecurity.DropConnectionsAfterResponse(HttpContext, user.Id);
            TempData["LoginOk"] = "Пароль изменён, на всех устройствах выполнен выход. Войдите с новым паролем.";
            return RedirectToAction("Login");
        }

        // Защита от перебора паролей: не больше 8 неверных попыток на пару «IP + логин» за 10 минут.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Count, DateTime Since)> FailedLogins = new();
        private const int MaxFailedLogins = 8;
        private static readonly string DummyHash = CipherTrack.Services.Passwords.Hash("not-a-real-password");
        private static readonly TimeSpan FailWindow = TimeSpan.FromMinutes(10);

        private string FailKey(string login) => $"{HttpContext.Connection.RemoteIpAddress}|{login.Trim().ToLowerInvariant()}";

        private static bool IsLockedOut(string key, out int minutesLeft)
        {
            minutesLeft = 0;
            if (!FailedLogins.TryGetValue(key, out var entry)) return false;
            var left = entry.Since + FailWindow - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) { FailedLogins.TryRemove(key, out _); return false; }
            minutesLeft = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
            return entry.Count >= MaxFailedLogins;
        }

        private static void RegisterFailure(string key)
        {
            FailedLogins.AddOrUpdate(key, _ => (1, DateTime.UtcNow), (_, e) =>
                DateTime.UtcNow - e.Since > FailWindow ? (1, DateTime.UtcNow) : (e.Count + 1, e.Since));
            if (FailedLogins.Count > 10_000)
                foreach (var k in FailedLogins.Where(p => DateTime.UtcNow - p.Value.Since > FailWindow).Select(p => p.Key).ToList())
                    FailedLogins.TryRemove(k, out _);
        }

        [HttpPost]
        public async Task<IActionResult> Login(string login, string password, bool remember = false)
        {
            login = (login ?? "").Trim();
            ViewBag.LastLogin = login;
            if (login.Length == 0 || string.IsNullOrEmpty(password))
            {
                ViewBag.Error = "Заполни все поля";
                return View();
            }

            if (login.Length > 120 || password.Length > 128) return FormError("Login", "Неверный логин или пароль");
            var key = FailKey(login);
            if (IsLockedOut(key, out var wait))
            {
                ViewBag.Error = $"Слишком много неверных попыток. Попробуй через {wait} мин.";
                return View();
            }

            var lower = login.ToLowerInvariant();
            var user = await _db.Users.FirstOrDefaultAsync(u => u.LoginKey == lower || u.EmailKey == lower || u.Login == login || u.Email == login)
                ?? await _db.Users.FirstOrDefaultAsync(u => u.Login.ToLower() == lower || u.Email.ToLower() == lower);
            // Для несуществующего логина тоже проверяем «пустой» хеш: по времени ответа нельзя узнать, есть ли такой аккаунт.
            var passwordOk = CipherTrack.Services.Passwords.Verify(password, user?.PasswordHash ?? DummyHash);
            if (user == null || !passwordOk)
            {
                RegisterFailure(key);
                if (user != null)
                {
                    _db.Logs.Add(new Log { Action = "LOGIN_FAILED", Details = $"user=\"{user.Login}\" ip={HttpContext.Connection.RemoteIpAddress}", UserId = user.Id });
                    await _db.SaveChangesAsync();
                }
                ViewBag.Error = "Неверный логин или пароль";
                return View();
            }

            if (user.IsBanned)
            {
                ViewBag.Error = string.IsNullOrWhiteSpace(user.BanReason)
                    ? "Аккаунт заблокирован"
                    : $"Аккаунт заблокирован: {user.BanReason}";
                return View();
            }

            FailedLogins.TryRemove(key, out _);
            if (CipherTrack.Services.Passwords.NeedsRehash(user.PasswordHash))
                user.PasswordHash = CipherTrack.Services.Passwords.Hash(password);

            // Включена двухфакторная защита: пароль верный, но войти можно только после кода из приложения.
            if (user.TwoFactorEnabled && !string.IsNullOrEmpty(user.TotpSecret))
            {
                _db.Logs.Add(new Log { Action = "LOGIN_2FA_STEP", Details = $"user=\"{user.Login}\"", UserId = user.Id });
                await _db.SaveChangesAsync();
                Response.Cookies.Append(CipherTrack.Services.TwoFactor.PendingCookie, _tf.ProtectPending(user.Id, remember), PendingCookieOptions());
                return RedirectToAction("TwoFactor");
            }

            await SignInUser(user, remember);
            _db.Logs.Add(new Log { Action = "LOGIN", Details = $"user=\"{user.Login}\"", UserId = user.Id });
            await _db.SaveChangesAsync();

            return RedirectToAction("Index", "Dashboard");
        }

        // ===================== Второй шаг: код из приложения =====================

        private CookieOptions PendingCookieOptions() => new()
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromMinutes(5),
            Path = "/Auth",
            IsEssential = true,
        };

        private async Task<(User user, bool remember)?> PendingUserAsync()
        {
            var p = _tf.UnprotectPending(Request.Cookies[CipherTrack.Services.TwoFactor.PendingCookie]);
            if (p == null) return null;
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == p.Value.UserId);
            if (user == null || user.IsBanned || !user.TwoFactorEnabled) return null;
            return (user, p.Value.Remember);
        }

        [HttpGet]
        public async Task<IActionResult> TwoFactor()
        {
            var p = await PendingUserAsync();
            if (p == null) return RedirectToAction("Login");
            ViewBag.Name = p.Value.user.Name;
            ViewBag.RecoveryLeft = CipherTrack.Services.TwoFactor.ParseRecovery(p.Value.user.RecoveryCodesJson).Count;
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> TwoFactor(string? code, string? recovery)
        {
            var p = await PendingUserAsync();
            if (p == null)
            {
                TempData["LoginErr"] = "Время на ввод кода вышло — войди ещё раз";
                return RedirectToAction("Login");
            }
            var (user, remember) = p.Value;
            ViewBag.Name = user.Name;
            var hashes = CipherTrack.Services.TwoFactor.ParseRecovery(user.RecoveryCodesJson);
            ViewBag.RecoveryLeft = hashes.Count;
            bool useRecovery = !string.IsNullOrWhiteSpace(recovery);
            ViewBag.UseRecovery = useRecovery;

            var key = "2fa|" + user.Id;
            if (IsLockedOut(key, out var wait))
            {
                ViewBag.Error = $"Слишком много неверных кодов. Попробуй через {wait} мин.";
                return View();
            }

            bool ok;
            if (useRecovery)
            {
                ok = CipherTrack.Services.TwoFactor.UseRecovery(hashes, recovery);
                if (ok) user.RecoveryCodesJson = System.Text.Json.JsonSerializer.Serialize(hashes);
            }
            else
            {
                var secret = _tf.UnprotectSecret(user.TotpSecret);
                long step = 0;
                ok = secret != null && CipherTrack.Services.TwoFactor.VerifyCode(secret, code, user.TotpLastStep, out step);
                if (ok) user.TotpLastStep = step;
            }

            if (!ok)
            {
                RegisterFailure(key);
                _db.Logs.Add(new Log { Action = "LOGIN_2FA_FAILED", Details = $"user=\"{user.Login}\" recovery={useRecovery}", UserId = user.Id });
                await _db.SaveChangesAsync();
                ViewBag.Error = useRecovery ? "Неверный или уже использованный резервный код" : "Неверный код. Проверь, что время на телефоне точное";
                return View();
            }

            FailedLogins.TryRemove(key, out _);
            Response.Cookies.Delete(CipherTrack.Services.TwoFactor.PendingCookie, new CookieOptions { Path = "/Auth" });
            await SignInUser(user, remember);
            _db.Logs.Add(new Log { Action = "LOGIN", Details = $"user=\"{user.Login}\" 2fa={(useRecovery ? "recovery" : "totp")}", UserId = user.Id });
            await _db.SaveChangesAsync();
            if (useRecovery)
                TempData["DashFlash"] = hashes.Count <= 3
                    ? $"Вход по резервному коду. Осталось кодов: {hashes.Count} — создай новые в настройках."
                    : $"Вход по резервному коду. Осталось кодов: {hashes.Count}.";
            return RedirectToAction("Index", "Dashboard");
        }

        [HttpGet]
        public IActionResult Register() => User.Identity?.IsAuthenticated == true
            ? RedirectToAction("Index", "Dashboard") : View();

        [HttpPost, EnableRateLimiting("registration")]
        public async Task<IActionResult> Register(string? name, string? login, string? email, string? password, string? password2, string? orgCode)
        {
            if (User.Identity?.IsAuthenticated == true) return RedirectToAction("Index", "Dashboard");
            if (password != password2) return FormError("Register", "Пароли не совпадают");
            return await StartSignup(new Signup(EmailVerification.Normalize(email), name?.Trim() ?? "", login?.Trim() ?? "",
                Invite: orgCode?.Trim() ?? ""), password ?? "");
        }

        [HttpGet]
        public async Task<IActionResult> CreateOrg()
        {
            var current = await GetSignedInUserAsync();
            ViewBag.SignedIn = current != null;
            return current != null && await CreateBlockReason(current) is string blocked ? OrgsError(blocked) : View();
        }

        [HttpPost, EnableRateLimiting("registration")]
        public async Task<IActionResult> CreateOrg(string? orgName, string? adminName, string? login, string? email, string? password, string? color)
        {
            orgName = orgName?.Trim() ?? "";
            var user = await GetSignedInUserAsync();
            ViewBag.SignedIn = user != null;
            if (user != null && await CreateBlockReason(user) is string blocked) return OrgsError(blocked);
            if (orgName.Length is 0 or > 60) return FormError("CreateOrg", "Название организации — от 1 до 60 символов");
            color = System.Text.RegularExpressions.Regex.IsMatch(color ?? "", @"\A#[0-9a-fA-F]{6}\z") ? color! : "#0078d4";
            if (user == null)
                return await StartSignup(new Signup(EmailVerification.Normalize(email), adminName?.Trim() ?? "",
                    login?.Trim() ?? "", Organization: orgName, Color: color), password ?? "");

            await using var tx = await _db.Database.BeginTransactionAsync();
            await MakeOrganization(user, orgName, color);
            await tx.CommitAsync();
            await AuthCookie.RefreshAsync(HttpContext, user);
            OrgSwitch.AnnounceAfterResponse(HttpContext, user.Id, await _db.Organizations.Where(o => o.InviteCode == user.OrgCode).Select(o => o.Id).FirstAsync());
            return RedirectToAction("Index", "Dashboard");
        }

        /// <summary>Почему вошедший человек не может создать ещё одну организацию; null — может.</summary>
        private async Task<string?> CreateBlockReason(User user) =>
            string.IsNullOrWhiteSpace(user.PlatformHomeJson)
                ? await Memberships.CreateBlockReasonAsync(_db, user)
                : "Сначала выйдите из режима просмотра организации";

        private IActionResult OrgsError(string message)
        {
            TempData["OrgsErr"] = message;
            return Redirect("/Orgs/Index");
        }

        private IActionResult FormError(string view, string message)
        {
            ViewBag.Error = message;
            return View(view);
        }

        private async Task<string?> CheckAvailable(Signup draft)
        {
            if (await _mail.Taken(draft.Email, draft.ChangeUserId)) return "Эта почта уже используется. Попробуйте войти.";
            if (draft.ChangeUserId != 0) return null;
            var loginKey = draft.Login.ToLowerInvariant();
            if (await _db.Users.AnyAsync(u => u.LoginKey == loginKey || u.Login.ToLower() == loginKey)) return "Логин уже занят";
            if (draft.Invite.Length == 0) return null;
            var org = await _db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.InviteCode == draft.Invite);
            return org == null ? "Неверный код организации" : OrgJoinRules.InviteCodeError(org);
        }

        private async Task<IActionResult> StartSignup(Signup draft, string password)
        {
            var view = draft.Organization.Length == 0 ? "Register" : "CreateOrg";
            var error = ValidateCredentials(draft.Name, draft.Login, password);
            if (error != null) return FormError(view, error);
            if (!EmailVerification.Valid(draft.Email)) return FormError(view, "Укажите действующий адрес электронной почты");
            if (draft.Invite.Length > 80) return FormError(view, "Неверный код организации");
            if (await CheckAvailable(draft) is string reason) return FormError(view, reason);
            draft = draft with { PasswordHash = Passwords.Hash(password) };
            if (!_mail.Enabled) return await CompleteSignup(draft, null);
            var failure = await _mail.SendAsync(HttpContext, draft);
            return failure != null ? FormError(view, failure) : RedirectToAction(nameof(VerifyEmail));
        }

        private IActionResult CodePage(EmailChallenge? row, Signup? draft, string? error = null)
        {
            ViewBag.Error = error;
            ViewBag.Email = draft?.Email;
            ViewBag.Reset = draft?.IsReset == true;
            ViewBag.Back = draft?.Back ?? "/Auth/Register";
            ViewBag.Change = draft?.ChangeUserId > 0;
            ViewBag.Wait = row == null ? 0 : Math.Max(0, (int)Math.Ceiling((row.SentAt.AddMinutes(1) - DateTime.UtcNow).TotalSeconds));
            ViewBag.Left = row == null ? 0 : EmailVerification.MaxAttempts - row.Attempts;
            return View("VerifyEmail");
        }

        private IActionResult Expired() => CodePage(null, null, "Код уже использован или срок истёк. Начните заново в этом же окне.");

        [HttpGet]
        public async Task<IActionResult> VerifyEmail()
        {
            var p = await _mail.PendingAsync(HttpContext);
            return p == null ? Expired() : CodePage(p.Value.Row, p.Value.Draft);
        }

        [HttpPost, EnableRateLimiting("registration")]
        public async Task<IActionResult> ResendEmail()
        {
            var p = await _mail.PendingAsync(HttpContext);
            if (p == null) return Expired();
            var error = await _mail.SendAsync(HttpContext, p.Value.Draft);
            if (error != null) return CodePage((await _mail.PendingAsync(HttpContext))?.Row, p.Value.Draft, error);
            TempData["CodeSent"] = "Новый код отправлен. Предыдущий код больше не действует.";
            return RedirectToAction(nameof(VerifyEmail));
        }

        [HttpPost]
        public async Task<IActionResult> VerifyEmail(string? code, string? password, string? password2)
        {
            var pending = await _mail.PendingAsync(HttpContext);
            if (pending == null) return Expired();
            var (row, draft, expected) = pending.Value;
            ViewBag.Code = draft.IsReset ? code : null;
            if (row.Attempts >= EmailVerification.MaxAttempts) return CodePage(row, draft);
            if (draft.IsReset)
            {
                // Пароль проверяем до кода: опечатка в нём не тратит попытку.
                if (Passwords.Problem(password) is string problem) return CodePage(row, draft, problem);
                if (password != password2) return CodePage(row, draft, "Пароли не совпадают");
            }
            if (code?.Trim() != expected)
            {
                var changed = await _db.EmailChallenges.Where(c => c.Ticket == row.Ticket &&
                        c.Attempts < EmailVerification.MaxAttempts && c.ExpiresAt > DateTime.UtcNow)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1));
                if (changed == 0) return Expired();
                row.Attempts++;
                return CodePage(row, draft, "Код неверный. Проверьте последнее письмо.");
            }
            return draft.IsReset ? await CompleteReset(draft, row.Ticket, password!) : await CompleteSignup(draft, row.Ticket);
        }

        private async Task<IActionResult> CompleteSignup(Signup draft, string? ticket)
        {
            await using var tx = await _db.Database.BeginTransactionAsync();
            if (ticket != null)
            {
                var claimed = await _db.EmailChallenges.Where(c => c.Ticket == ticket &&
                    c.Attempts < EmailVerification.MaxAttempts && c.ExpiresAt > DateTime.UtcNow).ExecuteDeleteAsync();
                if (claimed != 1) return Expired();
                Response.Cookies.Delete(EmailVerification.Cookie, new CookieOptions { Path = "/Auth" });
                if (await CheckAvailable(draft) is string problem)
                    return CodePage(null, draft, problem);
            }

            var changing = draft.ChangeUserId > 0;
            var user = changing ? await GetSignedInUserAsync() : new User
            {
                Login = draft.Login, LoginKey = draft.Login.ToLowerInvariant(), Name = draft.Name,
                PasswordHash = draft.PasswordHash
            };
            if (user == null || (changing && (user.Id != draft.ChangeUserId || user.Email != draft.PreviousEmail))) return Expired();
            user.Email = user.EmailKey = draft.Email;
            user.EmailConfirmedAt = ticket == null ? null : DateTime.UtcNow;
            Organization? invited = null;
            if (!changing)
            {
                if (draft.Invite.Length > 0)
                {
                    invited = await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == draft.Invite);
                    if (invited == null || OrgJoinRules.InviteCodeError(invited) != null) return CodePage(null, draft, "Код организации недействителен");
                }
                _db.Users.Add(user);
            }
            try
            {
                if (draft.Organization.Length > 0) await MakeOrganization(user, draft.Organization, draft.Color);
                else await _db.SaveChangesAsync();
                if (invited != null && await Memberships.JoinAsync(_db, user, invited, open: true) is string refused)
                    return CodePage(null, draft, refused);
                _db.Logs.Add(new Log { Action = changing ? "EMAIL_CONFIRMED" : "REGISTER", Details = $"user={user.Id}", UserId = user.Id });
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch (DbUpdateException)
            {
                return CodePage(null, draft, "Не удалось сохранить аккаунт. Проверьте доступность логина и адреса.");
            }
            if (changing)
            {
                TempData["Success"] = "Адрес электронной почты подтверждён";
                return Redirect(draft.Back);
            }
            await SignInUser(user, false);
            return RedirectToAction("Index", "Dashboard");
        }

        private async Task MakeOrganization(User user, string orgName, string color)
        {
            // Код всегда генерирует сервер и проверяет, что он не занят другой организацией.
            string finalCode;
            do
            {
                finalCode = "CT-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4));
            }
            while (await _db.Organizations.AnyAsync(o => o.InviteCode == finalCode));

            await _db.SaveChangesAsync(); // новому аккаунту нужен Id

            var org = new Organization
            {
                Name = orgName,
                InviteCode = finalCode,
                Color = color,
                OwnerId = user.Id
            };
            _db.Organizations.Add(org);
            await _db.SaveChangesAsync();

            var owner = new OrgMember { UserId = user.Id, OrganizationId = org.Id, IsAdmin = true };
            _db.OrgMembers.Add(owner);
            Memberships.Open(user, org, owner);

            // Ролей по умолчанию нет: владелец создаёт их сам. Участники без роли могут читать и писать.
            _db.Channels.AddRange(
                new Channel { Name = "общий", Category = "Общее", Type = "text", Description = "Общий чат команды", SortOrder = 1, OrganizationId = org.Id },
                new Channel { Name = "объявления", Category = "Общее", Type = "announce", Description = "Важные новости", SortOrder = 2, OrganizationId = org.Id }
            );

            await _db.SaveChangesAsync();

            _db.Logs.Add(new Log { Action = "CREATE_ORG", Details = $"org=\"{orgName}\" code=\"{finalCode}\"", UserId = user.Id, OrganizationId = org.Id });
            await _db.SaveChangesAsync();

        }

        [HttpPost]
        public async Task<IActionResult> Logout()
        {
            Response.Cookies.Delete(EmailVerification.Cookie, new CookieOptions { Path = "/Auth" });
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["LoggedOut"] = true;
            return RedirectToAction("Login");
        }

        private static readonly System.Text.RegularExpressions.Regex LoginPattern = new("^[A-Za-zА-Яа-яЁё0-9_.-]{3,32}$");

        /// <summary>Общие правила для регистрации: логин латиницей 3–32 символа, имя до 40, пароль от 8 символов.</summary>
        private static string? ValidateCredentials(string name, string login, string password)
        {
            if (!LoginPattern.IsMatch(login))
                return "Логин: 3–32 символа — буквы, цифры, точка, дефис или _ (без пробелов)";
            if (name.Length == 0 || name.Length > 40)
                return "Имя — от 1 до 40 символов";
            return Passwords.Problem(password);
        }

        private async Task<User?> GetSignedInUserAsync()
        {
            if (User.Identity?.IsAuthenticated != true) return null;
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return int.TryParse(claim?.Value, out var id) ? await _db.Users.FindAsync(id) : null;
        }

        private Task SignInUser(User user, bool remember) =>
            AuthCookie.SignInAsync(HttpContext, user, remember);
    }
}
