using System.Security.Claims;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    /// <summary>Участник организации для списков, аватаров и выбора.</summary>
    public sealed record WsMember(int Id, string Name, string Avatar, string Initials, string Role, int? DepartmentId, bool IsAdmin, bool IsOwner);

    /// <summary>Контекст раздела организации: кто смотрит, в какой организации и с какими правами.</summary>
    public sealed class WsCtx
    {
        public User Me { get; init; } = new();
        public Organization Org { get; init; } = new();
        public List<string> Perms { get; init; } = new();
        public bool IsAdmin { get; init; }
        public bool Can(string perm) => IsAdmin || OrgMembership.Has(Perms, perm);
    }

    /// <summary>
    /// Общая основа разделов «Проекты», «Календарь», «Команды», «Документы» и «Бюджет компании»:
    /// всё живёт внутри организации пользователя, права — как в остальных разделах.
    /// </summary>
    [Authorize]
    public abstract class WorkspaceBase : Controller
    {
        protected readonly AppDbContext Db;
        protected WorkspaceBase(AppDbContext db) { Db = db; }

        /// <summary>Ключ TempData для сообщений этого раздела (например, "Calendar" → CalendarOk / CalendarErr).</summary>
        protected abstract string Area { get; }
        protected abstract string HomeUrl { get; }

        protected async Task<WsCtx?> ContextAsync()
        {
            if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)) return null;
            var me = await Db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (me == null || me.IsBanned || string.IsNullOrWhiteSpace(me.OrgCode)) return null;
            var org = await Db.Organizations.AsNoTracking().Include(o => o.Roles).FirstOrDefaultAsync(o => o.InviteCode == me.OrgCode);
            if (org == null) return null;
            return new WsCtx
            {
                Me = me,
                Org = org,
                Perms = OrgMembership.ForUser(org.Roles, me),
                IsAdmin = me.IsAdmin || org.OwnerId == me.Id,
            };
        }

        protected async Task<List<WsMember>> MembersAsync(Organization org)
        {
            var rows = await Db.Users.AsNoTracking()
                .Where(u => u.OrgCode == org.InviteCode && !u.IsBanned)
                .Select(u => new { u.Id, u.Name, u.Login, u.AvatarUrl, u.Role, u.DepartmentId, u.IsAdmin })
                .ToListAsync();
            return rows
                .Select(u =>
                {
                    var name = string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name.Trim();
                    return new WsMember(u.Id, name, u.AvatarUrl ?? "", TasksController.Initials(name), u.Role ?? "", u.DepartmentId,
                        u.IsAdmin || org.OwnerId == u.Id, org.OwnerId == u.Id);
                })
                .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        protected Task<List<OrgDepartment>> DepartmentsAsync(int orgId) =>
            Db.OrgDepartments.AsNoTracking().Where(d => d.OrganizationId == orgId)
                .OrderBy(d => d.SortOrder).ThenBy(d => d.Name).ToListAsync();

        protected void Log(WsCtx ctx, string action, string details) =>
            Db.Logs.Add(new Log { Action = action, Details = details, UserId = ctx.Me.Id, CreatedAt = DateTime.Now });

        protected IActionResult NoOrg()
        {
            TempData["OrgsErr"] = "Этот раздел живёт внутри организации — сначала вступите в неё или создайте свою.";
            return Redirect("/Orgs/Index");
        }

        protected IActionResult Fail(string message, string? back = null)
        {
            TempData[Area + "Err"] = message;
            return Redirect(SafeBack(back));
        }

        protected IActionResult Done(string message, string? back = null)
        {
            TempData[Area + "Ok"] = message;
            return Redirect(SafeBack(back));
        }

        /// <summary>Возврат только на свой раздел, чтобы ссылка из формы не увела на чужой сайт.</summary>
        private string SafeBack(string? back) =>
            !string.IsNullOrEmpty(back) && back.StartsWith(HomeUrl, StringComparison.OrdinalIgnoreCase) && !back.Contains("//") ? back : HomeUrl;

        public static readonly string[] Palette = { "#338ced", "#22c55e", "#f59e0b", "#ef4444", "#a855f7", "#06b6d4", "#ec4899", "#64748b" };
        public static string SafeColor(string? color) => Palette.Contains(color) ? color! : Palette[0];
    }
}
