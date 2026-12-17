using CipherTrack.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.RegularExpressions;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    [Authorize]
    public class SettingsController : Controller
    {
        private const int MinPasswordLength = 6;
        private readonly AppDbContext _db;

        public SettingsController(AppDbContext db)
        {
            _db = db;
        }

        public async Task<IActionResult> Index()
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return await SignOutAndRedirect();

            var org = await GetOrgAsync(user);

            ViewBag.User = user;
            ViewBag.Org = org;
            ViewBag.HasOrg = org != null;
            ViewBag.OrgName = org?.Name ?? "";
            ViewBag.IsAdmin = user.IsAdmin;
            ViewBag.CanManageOrg = org != null && (user.IsAdmin || org.OwnerId == user.Id);
            ViewBag.IsOwner = org != null && org.OwnerId == user.Id;
            ViewBag.MembersCount = org == null ? 0 : await _db.Users.CountAsync(u => u.OrgCode == org.InviteCode);
            ViewBag.OrgHeirs = org != null && org.OwnerId == user.Id
                ? await _db.Users.AsNoTracking().Where(u => u.OrgCode == org.InviteCode && u.Id != user.Id)
                    .OrderByDescending(u => u.IsAdmin).ThenBy(u => u.Name)
                    .Select(u => new KeyValuePair<int, string>(u.Id, u.Name + " (@" + u.Login + ")" + (u.IsAdmin ? " — админ" : "")))
                    .ToListAsync()
                : new List<KeyValuePair<int, string>>();
            ViewBag.UserName = user.Name;
            ViewBag.UserRole = user.Role;

            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateAccount(string name, string email)
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return await SignOutAndRedirect();

            name = (name ?? "").Trim();
            email = (email ?? "").Trim();

            if (name.Length == 0)
                return Fail("Имя не может быть пустым", "account");

            if (email.Length > 0 && !Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                return Fail("Некорректный email", "account");

            if (email.Length > 0 && await _db.Users.AnyAsync(u => u.Id != user.Id && u.Email == email))
                return Fail("Этот email уже используется другим аккаунтом", "account");

            user.Name = name;
            user.Email = email;
            _db.Logs.Add(new Log { Action = "UPDATE_ACCOUNT", Details = $"user={user.Id}", UserId = user.Id });
            await _db.SaveChangesAsync();
            await AuthCookie.RefreshAsync(HttpContext, user);

            return Done("Данные аккаунта сохранены", "account");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(string oldPassword, string newPassword, string newPassword2)
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return await SignOutAndRedirect();

            if (string.IsNullOrEmpty(oldPassword) || !BCrypt.Net.BCrypt.Verify(oldPassword, user.PasswordHash))
                return Fail("Неверный текущий пароль", "security");

            if (string.IsNullOrEmpty(newPassword) || newPassword.Length < MinPasswordLength)
                return Fail($"Новый пароль должен быть не короче {MinPasswordLength} символов", "security");

            if (newPassword != newPassword2)
                return Fail("Новые пароли не совпадают", "security");

            user.PasswordHash = CipherTrack.Services.Passwords.Hash(newPassword);
            _db.Logs.Add(new Log { Action = "CHANGE_PASSWORD", Details = $"user={user.Id}", UserId = user.Id });
            await _db.SaveChangesAsync();

            return Done("Пароль изменён", "security");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateOrg(string orgName, string orgColor)
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return await SignOutAndRedirect();

            var org = await GetOrgAsync(user);
            if (org == null)
                return Fail("Ты не состоишь в организации", "org");

            if (!user.IsAdmin && org.OwnerId != user.Id)
                return Fail("Менять организацию может только администратор", "org");

            orgName = (orgName ?? "").Trim();
            if (orgName.Length == 0)
                return Fail("Название организации не может быть пустым", "org");

            orgColor = (orgColor ?? "").Trim();
            if (!Regex.IsMatch(orgColor, "^#[0-9a-fA-F]{6}$"))
                orgColor = org.Color;

            org.Name = orgName;
            org.Color = orgColor;
            _db.Logs.Add(new Log { Action = "UPDATE_ORG", Details = $"org={org.Id} name=\"{orgName}\"", UserId = user.Id });
            await _db.SaveChangesAsync();

            return Done("Организация обновлена", "org");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JoinOrg(string inviteCode)
        {
            var user = await GetCurrentUserAsync();
            if (user == null)
                return await SignOutAndRedirect();

            if (user.IsBanned)
                return Fail("Аккаунт заблокирован", "org");

            if (!string.IsNullOrWhiteSpace(user.PlatformHomeJson))
                return Fail("Сначала выйди из режима просмотра организации", "org");

            if (!string.IsNullOrWhiteSpace(user.OrgCode))
                return Fail("Сначала выйди из текущей организации", "org");

            inviteCode = (inviteCode ?? "").Trim().ToUpperInvariant();
            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode.ToUpper() == inviteCode);
            if (org == null)
                return Fail("Организация с таким кодом не найдена", "org");

            // В организации с вступлением по токену код приглашения не действует.
            var codeError = OrgJoinRules.InviteCodeError(org);
            if (codeError != null)
                return Fail(codeError, "org");

            await using var tx = await _db.Database.BeginTransactionAsync();
            if (!await OrgJoinRules.TryJoinAsync(_db, user, org))
            {
                await tx.RollbackAsync();
                return Fail("Не удалось вступить: членство изменилось. Обнови страницу", "org");
            }
            await tx.CommitAsync();
            await AuthCookie.RefreshAsync(HttpContext, user);

            return Redirect("/Chats/Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> LeaveOrg(string? back = null, int? newOwnerId = null, string? confirmName = null)
        {
            var toOrgs = back == "orgs";
            IActionResult Bad(string msg)
            {
                if (!toOrgs) return Fail(msg, "org");
                TempData["OrgsErr"] = msg;
                return Redirect("/Orgs/Index");
            }

            var user = await GetCurrentUserAsync();
            if (user == null)
                return await SignOutAndRedirect();

            var org = await GetOrgAsync(user);
            if (org == null)
                return Bad("Ты не состоишь в организации");

            if (!string.IsNullOrWhiteSpace(user.PlatformHomeJson))
                return Bad("Сейчас включён режим просмотра — сначала нажми «Вернуться»");

            if (org.OwnerId == user.Id)
            {
                var others = await _db.Users.Where(u => u.OrgCode == org.InviteCode && u.Id != user.Id).ToListAsync();
                if (others.Count > 0)
                {
                    // Владелец уходит — организацию забирает выбранный участник.
                    var heir = newOwnerId.HasValue ? others.FirstOrDefault(u => u.Id == newOwnerId.Value) : null;
                    if (heir == null)
                        return toOrgs ? Redirect("/Settings/Index#leave-org") : Bad("Выбери, кому передать организацию");
                    org.OwnerId = heir.Id;
                    heir.IsAdmin = true;
                    _db.Logs.Add(new Log { Action = "ORG_TRANSFER", Details = $"org={org.Id} to={heir.Id}", UserId = user.Id });
                }
                else
                {
                    // Владелец один — выход означает удаление организации. Название нужно ввести для подтверждения.
                    if ((confirmName ?? "").Trim() != org.Name.Trim())
                        return toOrgs ? Redirect("/Settings/Index#leave-org") : Bad("Название не совпало — организация не удалена");
                    var orgName = org.Name;
                    await using (var tx = await _db.Database.BeginTransactionAsync())
                    {
                        await OrgDeletion.DeleteAsync(_db, org);
                        _db.Logs.Add(new Log { Action = "ORG_DELETE_BY_OWNER", Details = $"org={org.Id} name=\"{orgName}\"", UserId = user.Id });
                        await _db.SaveChangesAsync();
                        await tx.CommitAsync();
                    }
                    await AuthCookie.RefreshAsync(HttpContext, user);
                    TempData["OrgsOk"] = $"Организация «{orgName}» удалена, ты из неё вышел";
                    return Redirect("/Orgs/Index");
                }
            }

            user.OrgCode = "";
            user.Role = "";
            user.IsAdmin = false;
            user.RolesJson = "[]";
            _db.Logs.Add(new Log { Action = "LEAVE_ORG", Details = $"org={org.Id}", UserId = user.Id });
            await _db.SaveChangesAsync();
            await AuthCookie.RefreshAsync(HttpContext, user);

            if (toOrgs)
            {
                TempData["OrgsOk"] = $"Ты вышел из «{org.Name}»";
                return Redirect("/Orgs/Index");
            }
            return Done($"Ты вышел из «{org.Name}»", "org");
        }

        private IActionResult Done(string message, string section)
        {
            TempData["Success"] = message;
            return Redirect($"/Settings/Index#{section}");
        }

        private IActionResult Fail(string message, string section)
        {
            TempData["Error"] = message;
            return Redirect($"/Settings/Index#{section}");
        }

        private async Task<IActionResult> SignOutAndRedirect()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Login", "Auth");
        }

        private async Task<User?> GetCurrentUserAsync()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return int.TryParse(claim?.Value, out var id) ? await _db.Users.FindAsync(id) : null;
        }

        private async Task<Organization?> GetOrgAsync(User user)
        {
            return string.IsNullOrWhiteSpace(user.OrgCode)
                ? null
                : await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == user.OrgCode);
        }
    }
}
