using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    public class AuthController : Controller
    {
        private readonly AppDbContext _db;

        public AuthController(AppDbContext db)
        {
            _db = db;
        }

        public IActionResult Login()
        {
            if (User.Identity?.IsAuthenticated == true)
                return RedirectToAction("Index", "Dashboard");

            return View();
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

            var key = FailKey(login);
            if (IsLockedOut(key, out var wait))
            {
                ViewBag.Error = $"Слишком много неверных попыток. Попробуй через {wait} мин.";
                return View();
            }

            var lower = login.ToLower();
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Login == login || u.Email == login)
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
            await SignInUser(user, remember);
            _db.Logs.Add(new Log { Action = "LOGIN", Details = $"user=\"{user.Login}\"", UserId = user.Id });
            await _db.SaveChangesAsync();

            return RedirectToAction("Index", "Dashboard");
        }

        public IActionResult Register() => View();

        [HttpPost]
        public async Task<IActionResult> Register(string name, string login, string email, string password, string password2, string? orgCode)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(login) ||
                string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            {
                ViewBag.Error = "Заполни все поля";
                return View();
            }

            name = name.Trim();
            login = login.Trim();
            email = email.Trim();
            var credError = ValidateCredentials(name, login, password);
            if (credError != null)
            {
                ViewBag.Error = credError;
                return View();
            }

            if (password != password2)
            {
                ViewBag.Error = "Пароли не совпадают";
                return View();
            }

            if (await LoginTakenAsync(login))
            {
                ViewBag.Error = "Логин уже занят";
                return View();
            }

            var role = "";
            var assignedOrgCode = "";
            int? joinedOrgId = null;
            if (!string.IsNullOrWhiteSpace(orgCode))
            {
                var org = await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == orgCode);
                if (org == null)
                {
                    ViewBag.Error = "Неверный код организации";
                    return View();
                }

                // В организации с вступлением по токену код приглашения не действует.
                var codeError = OrgJoinRules.InviteCodeError(org);
                if (codeError != null)
                {
                    ViewBag.Error = codeError + " Зарегистрируйся без кода и введи токен в разделе «Организации».";
                    return View();
                }

                assignedOrgCode = org.InviteCode;
                joinedOrgId = org.Id;

            }

            var user = new User
            {
                Name = name,
                Login = login,
                Email = email,
                PasswordHash = CipherTrack.Services.Passwords.Hash(password),
                Role = role,
                RolesJson = "[]",
                OrgCode = assignedOrgCode,
                IsAdmin = false
            };
            _db.Users.Add(user);
            await _db.SaveChangesAsync();

            _db.Logs.Add(new Log { Action = "REGISTER", Details = $"user=\"{login}\"", UserId = user.Id });
            if (joinedOrgId.HasValue)
                _db.Logs.Add(new Log { Action = "JOIN_ORG", Details = $"org={joinedOrgId} via=register", UserId = user.Id });
            await _db.SaveChangesAsync();

            await SignInUser(user, false);
            return RedirectToAction("Index", "Dashboard");
        }

        public async Task<IActionResult> CreateOrg()
        {
            var current = await GetSignedInUserAsync();
            if (current != null && !string.IsNullOrWhiteSpace(current.OrgCode))
                return RedirectToAction("Index", "Dashboard");

            ViewBag.SignedIn = current != null;
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> CreateOrg(string orgName, string? adminName, string? login, string? email, string? password, string? color)
        {
            orgName = (orgName ?? "").Trim();
            var user = await GetSignedInUserAsync();
            ViewBag.SignedIn = user != null;

            if (user != null && !string.IsNullOrWhiteSpace(user.OrgCode))
                return RedirectToAction("Index", "Dashboard");

            if (orgName.Length == 0 || (user == null && (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(password))))
            {
                ViewBag.Error = "Заполни все поля";
                return View();
            }

            if (orgName.Length > 60)
            {
                ViewBag.Error = "Название организации — не длиннее 60 символов";
                return View();
            }

            if (user == null)
            {
                var credError = ValidateCredentials(string.IsNullOrWhiteSpace(adminName) ? login!.Trim() : adminName.Trim(), login!.Trim(), password!);
                if (credError != null)
                {
                    ViewBag.Error = credError;
                    return View();
                }

                if (await LoginTakenAsync(login!.Trim()))
                {
                    ViewBag.Error = "Логин уже занят";
                    return View();
                }

                user = new User
                {
                    Name = string.IsNullOrWhiteSpace(adminName) ? login!.Trim() : adminName.Trim(),
                    Login = login!.Trim(),
                    Email = email?.Trim() ?? "",
                    PasswordHash = CipherTrack.Services.Passwords.Hash(password)
                };
                _db.Users.Add(user);
            }

            // Код всегда генерирует сервер и проверяет, что он не занят другой организацией.
            string finalCode;
            do
            {
                finalCode = "CT-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4));
            }
            while (await _db.Organizations.AnyAsync(o => o.InviteCode == finalCode));

            user.Role = "";
            user.RolesJson = "[]";
            user.OrgCode = finalCode;
            user.IsAdmin = true;
            await _db.SaveChangesAsync();

            var org = new Organization
            {
                Name = orgName,
                InviteCode = finalCode,
                Color = System.Text.RegularExpressions.Regex.IsMatch(color ?? "", "^#[0-9a-fA-F]{6}$") ? color! : "#0078d4",
                OwnerId = user.Id
            };
            _db.Organizations.Add(org);
            await _db.SaveChangesAsync();

            // Ролей по умолчанию нет: владелец создаёт их сам. Участники без роли могут читать и писать.
            _db.Channels.AddRange(
                new Channel { Name = "общий", Category = "Общее", Type = "text", Description = "Общий чат команды", SortOrder = 1, OrganizationId = org.Id },
                new Channel { Name = "объявления", Category = "Общее", Type = "announce", Description = "Важные новости", SortOrder = 2, OrganizationId = org.Id }
            );

            await _db.SaveChangesAsync();

            _db.Logs.Add(new Log { Action = "CREATE_ORG", Details = $"org=\"{orgName}\" code=\"{finalCode}\"", UserId = user.Id });
            await _db.SaveChangesAsync();

            await AuthCookie.RefreshAsync(HttpContext, user);
            return RedirectToAction("Index", "Dashboard");
        }

        [HttpPost]
        public async Task<IActionResult> Logout()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Login");
        }

        private static readonly System.Text.RegularExpressions.Regex LoginPattern = new("^[A-Za-zА-Яа-яЁё0-9_.-]{3,32}$");

        /// <summary>Общие правила для регистрации: логин латиницей 3–32 символа, имя до 40, пароль от 6 символов.</summary>
        private static string? ValidateCredentials(string name, string login, string password)
        {
            if (!LoginPattern.IsMatch(login))
                return "Логин: 3–32 символа — буквы, цифры, точка, дефис или _ (без пробелов)";
            if (name.Length == 0 || name.Length > 40)
                return "Имя — от 1 до 40 символов";
            if (string.IsNullOrEmpty(password) || password.Length < 6)
                return "Пароль должен быть не короче 6 символов";
            if (password.Length > 128)
                return "Пароль слишком длинный";
            return null;
        }

        private Task<bool> LoginTakenAsync(string login)
        {
            var lower = login.ToLower();
            return _db.Users.AnyAsync(u => u.Login.ToLower() == lower);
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
