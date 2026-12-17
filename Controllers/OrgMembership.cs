using System.Text.Json;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    /// <summary>Права участника внутри организации.</summary>
    public static class OrgMembership
    {
        /// <summary>
        /// Что может участник без роли (или с ролью, которую удалили): читать и писать в открытых каналах.
        /// При создании организации ролей нет, поэтому это поведение по умолчанию для всех новичков.
        /// </summary>
        public static readonly IReadOnlyList<string> DefaultMemberPermissions = new[] { "Читать каналы", "Писать в каналах" };

        /// <summary>Все права, которые можно выдать роли. "Все права" включает любые другие.</summary>
        public static readonly IReadOnlyList<string> AllPermissions = new[]
        {
            "Читать каналы",
            "Писать в каналах",
            "Удалять сообщения",
            "Загружать файлы",
            "Закреплять посты",
            "Создавать каналы",
            "Управлять ролями",
            "Создавать формы",
            "Кикать участников",
            "Просматривать логи",
            "Просматривать финансы",
            "Управлять финансами",
            "Принимать участников",
            "Управлять задачами",
            "Просматривать аналитику",
            "Все права",
        };

        public static List<string> PermissionsFor(IEnumerable<OrgRole> orgRoles, string? roleName)
        {
            var role = string.IsNullOrWhiteSpace(roleName) ? null : orgRoles.FirstOrDefault(r => r.Name == roleName);
            if (role == null)
                return DefaultMemberPermissions.ToList();

            try
            {
                return JsonSerializer.Deserialize<List<string>>(role.PermissionsJson) ?? new List<string>();
            }
            catch (JsonException)
            {
                return new List<string>();
            }
        }

        /// <summary>Права участника по основной роли и дополнительным ролям из RolesJson. Ни одной существующей роли — права новичка.</summary>
        public static List<string> PermissionsForUser(IEnumerable<OrgRole> orgRoles, string? role, string? rolesJson)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(role)) names.Add(role);
            try
            {
                foreach (var n in JsonSerializer.Deserialize<List<string>>(rolesJson ?? "[]") ?? new List<string>())
                    if (!string.IsNullOrWhiteSpace(n)) names.Add(n);
            }
            catch (JsonException) { }

            var all = orgRoles.ToList();
            var matched = all.Where(r => names.Contains(r.Name)).ToList();
            if (matched.Count == 0) return DefaultMemberPermissions.ToList();
            var perms = new List<string>();
            foreach (var r in matched) perms.AddRange(PermissionsFor(all, r.Name));
            return perms;
        }

        /// <summary>
        /// Есть ли право в списке. "Все права" означает любое право
        /// (в базе оно хранится и как "Все права (ADMIN)" — так подписан переключатель на странице ролей).
        /// </summary>
        public static bool Has(IEnumerable<string> perms, string perm) =>
            perms.Any(p => string.Equals(p, perm, StringComparison.OrdinalIgnoreCase) ||
                           p.StartsWith("Все права", StringComparison.OrdinalIgnoreCase));


        /// <summary>Делает пользователя рядовым участником организации (без роли и без прав администратора).</summary>
        public static void JoinUser(User user, Organization org)
        {
            user.OrgCode = org.InviteCode;
            user.IsAdmin = false;
            user.Role = "";
            user.RolesJson = "[]";
        }

        /// <summary>Убирает пользователя из организации.</summary>
        public static void ClearMembership(User user)
        {
            user.OrgCode = "";
            user.IsAdmin = false;
            user.Role = "";
            user.RolesJson = "[]";
        }
    }
}
