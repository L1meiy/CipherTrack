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

        private static string NormalizeDisplayText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "";

            if (!(value.Contains('Р') || value.Contains('С') || value.Contains('І') || value.Contains('Ѓ')))
                return value;

            try
            {
                var bytes = Encoding.GetEncoding(1251).GetBytes(value);
                var fixedValue = Encoding.UTF8.GetString(bytes);
                return string.IsNullOrWhiteSpace(fixedValue) ? value : fixedValue;
            }
            catch
            {
                return value;
            }
        }

        public async Task<IActionResult> Index()
        {
            var userId = GetUserId();
            var user = await _db.Users.FindAsync(userId);
            if (user == null)
                return RedirectToAction("Login", "Auth");

            var org = string.IsNullOrWhiteSpace(user.OrgCode)
                ? null
                : await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == user.OrgCode);

            var orgRoles = org == null
                ? new List<OrgRole>()
                : await _db.OrgRoles
                    .Where(r => r.OrganizationId == org.Id)
                    .OrderBy(r => r.SortOrder)
                    .ThenBy(r => r.Id)
                    .ToListAsync();

            ViewBag.User = user;
            ViewBag.Org = org;
            ViewBag.OrgRoles = orgRoles;
            ViewBag.MsgCount = await _db.ChatMessages.CountAsync(m => m.UserId == userId);
            ViewBag.TxCount = await _db.Transactions.CountAsync(t => t.UserId == userId);
            ViewBag.LogsCount = await _db.Logs.CountAsync(l => l.UserId == userId);
            ViewBag.MemberSince = user.CreatedAt;
            ViewBag.IsAdmin = User.FindFirst("IsAdmin")?.Value == "True";
            ViewBag.HasOrg = org != null;
            ViewBag.OrgName = org?.Name ?? "";
            ViewBag.UserName = NormalizeDisplayText(User.FindFirst("FullName")?.Value ?? user.Name);

            return View();
        }

        [HttpPost]
        [RequestSizeLimit(15_000_000)]
        [RequestFormLimits(ValueLengthLimit = 10_000_000, MultipartBodyLengthLimit = 15_000_000)]
        public async Task<IActionResult> Update(
            string name,
            string email,
            string? status,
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
            if (!string.IsNullOrWhiteSpace(email)) user.Email = Clip(email.Trim(), 120);
            user.Status = Clip((status ?? "").Trim(), isPro ? CipherTrack.Services.BillingService.ProStatusLength : CipherTrack.Services.BillingService.FreeStatusLength);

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

            if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 6)
            {
                TempData["Error"] = "Новый пароль должен быть не короче 6 символов";
                return RedirectToAction("Index");
            }

            if (newPassword != newPassword2)
            {
                TempData["Error"] = "Пароли не совпадают";
                return RedirectToAction("Index");
            }

            if (!BCrypt.Net.BCrypt.Verify(oldPassword, user.PasswordHash))
            {
                TempData["Error"] = "Неверный текущий пароль";
                return RedirectToAction("Index");
            }

            user.PasswordHash = CipherTrack.Services.Passwords.Hash(newPassword);
            _db.Logs.Add(new Log { Action = "CHANGE_PASSWORD", Details = $"user={userId}", UserId = userId });
            await _db.SaveChangesAsync();

            TempData["Success"] = "Пароль обновлён";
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

        private static string BuildBannerImageStyle(string imagePath)
        {
            return $"linear-gradient(rgba(10,10,12,.18), rgba(10,10,12,.18)), url('{imagePath}') center/cover no-repeat";
        }
    }
}
