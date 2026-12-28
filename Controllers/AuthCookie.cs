using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    /// <summary>Выдаёт cookie входа. Используется при логине и когда данные пользователя меняются (имя, организация).</summary>
    public static class AuthCookie
    {
        public static async Task SignInAsync(HttpContext context, User user, bool persistent)
        {
            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(CipherTrack.Services.AccountSecurity.StampClaim, user.SessionStamp),
                new Claim("ChatSession", Guid.NewGuid().ToString("N")),
                new Claim(ClaimTypes.Name, user.Login),
                new Claim("FullName", user.Name),
                new Claim("Role", user.Role),
                new Claim("IsAdmin", user.IsAdmin.ToString()),
                new Claim("OrgCode", user.OrgCode),
                new Claim("IsPlatformAdmin", user.IsPlatformAdmin.ToString()),
                new Claim("InspectingOrg", await InspectingOrgNameAsync(context, user)),
            };

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var props = new AuthenticationProperties
            {
                IsPersistent = persistent,
                ExpiresUtc = persistent ? DateTimeOffset.UtcNow.AddDays(30) : DateTimeOffset.UtcNow.AddHours(12)
            };

            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity), props);
        }

        /// <summary>Название организации, которую админ платформы сейчас просматривает «изнутри». Пусто — не в режиме просмотра.</summary>
        private static async Task<string> InspectingOrgNameAsync(HttpContext context, User user)
        {
            if (string.IsNullOrWhiteSpace(user.PlatformHomeJson) || string.IsNullOrWhiteSpace(user.OrgCode)) return "";
            var db = context.RequestServices.GetRequiredService<AppDbContext>();
            var name = await db.Organizations.AsNoTracking()
                .Where(o => o.InviteCode == user.OrgCode)
                .Select(o => o.Name)
                .FirstOrDefaultAsync();
            return name ?? "";
        }

        /// <summary>Перевыпускает cookie текущего пользователя, сохраняя «запомнить меня».</summary>
        public static async Task RefreshAsync(HttpContext context, User user)
        {
            var current = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            var persistent = current.Properties?.IsPersistent ?? false;
            await SignInAsync(context, user, persistent);
        }
    }
}
