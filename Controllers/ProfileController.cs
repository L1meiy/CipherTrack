using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    [Authorize]
    public class ProfileController : Controller
    {
        private readonly AppDbContext _db;
        private readonly IWebHostEnvironment _environment;

        public ProfileController(AppDbContext db, IWebHostEnvironment environment)
        {
            _db = db;
            _environment = environment;
        }

        public async Task<IActionResult> Index()
        {
            var userId = GetUserId();
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null)
                return RedirectToAction("Login", "Auth");

            var org = string.IsNullOrWhiteSpace(user.OrgCode)
                ? null
                : await _db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.InviteCode == user.OrgCode);

            var model = new ProfilePageModel
            {
                User = user,
                Org = org,
                IsAdmin = User.FindFirst("IsAdmin")?.Value == "True",
                IsPro = CipherTrack.Services.BillingService.IsPro(user),
                Messages = await _db.ChatMessages.CountAsync(m => m.UserId == userId),
            };

            if (org != null)
            {
                model.IsOwner = org.OwnerId == userId;
                model.Roles = await _db.OrgRoles.AsNoTracking()
                    .Where(r => r.OrganizationId == org.Id)
                    .OrderBy(r => r.SortOrder).ThenBy(r => r.Id)
                    .Select(r => new ProfileRole(r.Name, r.Color))
                    .ToListAsync();
                model.Members = await _db.OrgMembers.CountAsync(m => m.OrganizationId == org.Id);
                if (user.DepartmentId is int depId)
                    model.Department = await _db.OrgDepartments.AsNoTracking()
                        .Where(d => d.Id == depId && d.OrganizationId == org.Id)
                        .Select(d => d.Name).FirstOrDefaultAsync() ?? "";
                // Одним запросом: сколько задач на человеке в работе и сколько закрыто.
                var tasks = await _db.OrgTasks
                    .Where(t => t.OrganizationId == org.Id && t.AssigneeId == userId)
                    .GroupBy(t => t.Status == "done")
                    .Select(g => new { Done = g.Key, Count = g.Count() })
                    .ToListAsync();
                model.TasksDone = tasks.Where(t => t.Done).Sum(t => t.Count);
                model.TasksOpen = tasks.Where(t => !t.Done).Sum(t => t.Count);
            }

            try { model.UserRoles = System.Text.Json.JsonSerializer.Deserialize<List<string>>(user.RolesJson ?? "[]") ?? new(); } catch { }
            if (!string.IsNullOrWhiteSpace(user.Role) && !model.UserRoles.Contains(user.Role)) model.UserRoles.Insert(0, user.Role);
            model.UserRoles = model.UserRoles.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct().ToList();

            return View(model);
        }

        [HttpPost]
        [RequestSizeLimit(15_000_000)]
        [RequestFormLimits(ValueLengthLimit = 10_000_000, MultipartBodyLengthLimit = 15_000_000)]
        [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("registration")]
        public async Task<IActionResult> Update(
            [FromServices] CipherTrack.Services.EmailVerification mail,
            string name,
            string email,
            string? status, int? statusMinutes,
            string? avatarUrl,
            string? bannerColor,
            string? avatarCropData,
            string? bannerCropData)
        {
            var userId = GetUserId();
            var user = await _db.Users.FindAsync(userId);
            if (user == null)
                return RedirectToAction("Index");

            var isPro = CipherTrack.Services.BillingService.IsPro(user);
            if (!string.IsNullOrWhiteSpace(name)) user.Name = Clip(name.Trim(), 40);
            var change = await mail.ChangeAsync(HttpContext, user, email, true);
            if (change.Error != null)
            {
                TempData["Error"] = change.Error;
                return RedirectToAction("Index");
            }
            user.Status = Clip((status ?? "").Trim(), isPro ? CipherTrack.Services.BillingService.ProStatusLength : CipherTrack.Services.BillingService.FreeStatusLength);

            user.StatusUntil = user.Status.Length == 0 ? null : statusMinutes switch
            {
                30 or 60 or 240 or 1440 or 10080 => DateTime.UtcNow.AddMinutes(statusMinutes.Value),
                null or -1 when user.StatusUntil > DateTime.UtcNow => user.StatusUntil,
                _ => null
            };

            var trimmedAvatarUrl = SanitizeImageUrl(avatarUrl);
            var trimmedBannerColor = SanitizeBanner(bannerColor, user.BannerColor);

            if (!string.IsNullOrWhiteSpace(avatarCropData))
            {
                var avatarPath = SaveImageDataUrl(avatarCropData, "avatar", userId, isPro);
                if (!string.IsNullOrWhiteSpace(avatarPath))
                    user.AvatarUrl = avatarPath;
            }
            else
            {
                user.AvatarUrl = trimmedAvatarUrl;
            }

            if (!string.IsNullOrWhiteSpace(bannerCropData))
            {
                var bannerPath = SaveImageDataUrl(bannerCropData, "banner", userId, isPro);
                if (!string.IsNullOrWhiteSpace(bannerPath))
                    user.BannerColor = BuildBannerImageStyle(bannerPath);
            }
            else
            {
                user.BannerColor = string.IsNullOrWhiteSpace(trimmedBannerColor)
                    ? "linear-gradient(135deg,#0078d4,#00bcf2)"
                    : trimmedBannerColor;
            }

            _db.Logs.Add(new Log { Action = "UPDATE_PROFILE", Details = $"user={userId}", UserId = userId });
            await _db.SaveChangesAsync();

            if (change.Pending) return Redirect("/Auth/VerifyEmail");
            TempData["Success"] = "Профиль обновлён";
            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> ChangePassword(string oldPassword, string newPassword, string newPassword2)
        {
            var userId = GetUserId();
            var user = await _db.Users.FindAsync(userId);
            if (user == null)
                return RedirectToAction("Index");

            if (CipherTrack.Services.Passwords.Problem(newPassword) is string problem)
            {
                TempData["Error"] = problem;
                return RedirectToAction("Index");
            }

            if (newPassword != newPassword2)
            {
                TempData["Error"] = "Пароли не совпадают";
                return RedirectToAction("Index");
            }

            if (!CipherTrack.Services.Passwords.Verify(oldPassword ?? "", user.PasswordHash))
            {
                TempData["Error"] = "Неверный текущий пароль";
                return RedirectToAction("Index");
            }

            CipherTrack.Services.AccountSecurity.SetPassword(user, newPassword);
            _db.Logs.Add(new Log { Action = "CHANGE_PASSWORD", Details = $"user={userId}", UserId = userId });
            await _db.SaveChangesAsync();

            await AuthCookie.RefreshAsync(HttpContext, user);
            CipherTrack.Services.AccountSecurity.DropConnectionsAfterResponse(HttpContext, user.Id);

            TempData["Success"] = "Пароль обновлён. На других устройствах выполнен выход";
            return RedirectToAction("Index");
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return claim != null ? int.Parse(claim.Value) : 0;
        }

        private string SaveImageDataUrl(string dataUrl, string prefix, int userId, bool allowGif)
        {
            var match = Regex.Match(dataUrl, @"^data:(image\/[a-zA-Z0-9.+-]+);base64,(.+)$");
            if (!match.Success)
                return "";

            var mimeType = match.Groups[1].Value.ToLowerInvariant();
            if (mimeType is not ("image/png" or "image/jpeg" or "image/webp") && !(allowGif && mimeType == "image/gif"))
                return "";

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(match.Groups[2].Value);
            }
            catch (FormatException)
            {
                return "";
            }

            if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
                return "";

            // Картинка хранится в базе: диск бесплатного хостинга очищается при перезапуске.
            var file = new StoredFile { ContentType = mimeType, Data = bytes, UserId = userId, CreatedAt = DateTime.Now };
            _db.StoredFiles.Add(file);
            _db.SaveChanges();

            return $"/Files/{file.Id}";
        }

        private const int MaxImageBytes = 5 * 1024 * 1024;

        /// <summary>Ссылка на аватар: только свои файлы (/...) или https — без javascript: и прочего.</summary>
        private static string SanitizeImageUrl(string? url)
        {
            url = (url ?? "").Trim();
            if (url.StartsWith("/") && !url.StartsWith("//"))
                return url;
            return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? url : "";
        }

        private static string Clip(string value, int max) => value.Length > max ? value.Substring(0, max) : value;

        private static readonly Regex BannerHex = new(@"^#[0-9a-fA-F]{3,8}$");
        private static readonly Regex BannerGradient = new(@"^linear-gradient\(\s*\d{1,3}deg(\s*,\s*#[0-9a-fA-F]{3,8}(\s+\d{1,3}%)?){2,6}\s*\)$");
        private static readonly Regex BannerImage = new(@"^linear-gradient\(rgba\(10,10,12,\.18\), rgba\(10,10,12,\.18\)\), url\('/Files/\d+'\) center/cover no-repeat$");

        /// <summary>
        /// Фон баннера вставляется в style-атрибут, поэтому принимаем только цвет, градиент из hex-цветов
        /// или свою загруженную картинку. Чужие url(...) запрещены: по ним можно узнавать IP тех, кто смотрит профиль.
        /// </summary>
        private static string SanitizeBanner(string? value, string current)
        {
            value = (value ?? "").Trim();
            if (value.Length == 0) return "";
            if (value == current && BannerImage.IsMatch(value)) return value;
            if (BannerHex.IsMatch(value) || BannerGradient.IsMatch(value) || BannerImage.IsMatch(value)) return value;
            return "";
        }

        /// <summary>Фон баннера, который можно безопасно показать другим (старые записи могли быть до проверки). Иначе пусто.</summary>
        public static string SafeBanner(string? value)
        {
            value = (value ?? "").Trim();
            return BannerHex.IsMatch(value) || BannerGradient.IsMatch(value) || BannerImage.IsMatch(value) ? value : "";
        }

        private static string BuildBannerImageStyle(string imagePath)
        {
            return $"linear-gradient(rgba(10,10,12,.18), rgba(10,10,12,.18)), url('{imagePath}') center/cover no-repeat";
        }
    }
}

namespace CipherTrack.Controllers
{
    public record ProfileRole(string Name, string Color);

    public class ProfilePageModel
    {
        public CipherTrack.Models.User User { get; set; } = new();
        public CipherTrack.Models.Organization? Org { get; set; }
        public bool IsAdmin { get; set; }
        public bool IsOwner { get; set; }
        public bool IsPro { get; set; }
        public int Messages { get; set; }
        public int TasksDone { get; set; }
        public int TasksOpen { get; set; }
        public int Members { get; set; }
        public string Department { get; set; } = "";
        public List<ProfileRole> Roles { get; set; } = new();
        public List<string> UserRoles { get; set; } = new();
    }
}
