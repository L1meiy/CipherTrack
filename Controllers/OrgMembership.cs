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
            "Управлять отделами",
            "Все права",
        };

        /// <summary>Права по разделам — так они показаны на странице ролей.</summary>
        public static readonly IReadOnlyList<(string Title, string[] Perms)> PermissionGroups = new[]
        {
            ("Общение", new[] { "Читать каналы", "Писать в каналах", "Загружать файлы", "Закреплять посты", "Удалять сообщения", "Создавать каналы" }),
            ("Работа", new[] { "Управлять задачами", "Создавать формы", "Просматривать аналитику" }),
            ("Финансы", new[] { "Просматривать финансы", "Управлять финансами" }),
            ("Люди и структура", new[] { "Принимать участников", "Кикать участников", "Управлять отделами", "Управлять ролями" }),
            ("Администрирование", new[] { "Просматривать логи", "Все права" }),
        };

        /// <summary>Что даёт каждое право — подсказки на странице ролей и описание для ИИ.</summary>
        public static readonly IReadOnlyDictionary<string, string> PermissionHints = new Dictionary<string, string>
        {
            ["Читать каналы"] = "видеть открытые каналы и сообщения",
            ["Писать в каналах"] = "отправлять сообщения в каналы",
            ["Удалять сообщения"] = "удалять чужие сообщения в каналах",
            ["Загружать файлы"] = "прикреплять фото и файлы",
            ["Закреплять посты"] = "закреплять важные сообщения",
            ["Создавать каналы"] = "создавать и настраивать каналы",
            ["Управлять ролями"] = "создавать роли, выдавать их и индивидуальные права",
            ["Создавать формы"] = "создавать формы и видеть ответы на них",
            ["Кикать участников"] = "исключать участников из организации",
            ["Просматривать логи"] = "видеть журнал действий",
            ["Просматривать финансы"] = "видеть кассу, отчёты и бюджеты",
            ["Управлять финансами"] = "добавлять и менять операции, бюджеты и цели",
            ["Принимать участников"] = "одобрять заявки на вступление",
            ["Управлять задачами"] = "ставить, менять и удалять любые задачи и проекты",
            ["Просматривать аналитику"] = "видеть аналитику организации и выгружать отчёты",
            ["Управлять отделами"] = "создавать отделы, назначать руководителей и распределять сотрудников",
            ["Все права"] = "полный доступ, как у администратора",
        };

        /// <summary>Готовая роль: создаётся в один клик со страницы ролей.</summary>
        public sealed record RoleTemplate(string Key, string Name, string Badge, string Color, string About, string[] Permissions);

        public static readonly IReadOnlyList<RoleTemplate> RoleTemplates = new[]
        {
            new RoleTemplate("head", "Руководитель", "HEAD", "#e76624", "Ведёт команду: задачи, отделы, аналитика и финансы без права менять роли",
                new[] { "Читать каналы", "Писать в каналах", "Удалять сообщения", "Загружать файлы", "Закреплять посты", "Создавать каналы", "Принимать участников", "Управлять задачами", "Просматривать аналитику", "Просматривать финансы", "Управлять отделами", "Просматривать логи" }),
            new RoleTemplate("pm", "Менеджер проектов", "PM", "#338ced", "Ставит задачи, ведёт проекты, собирает формы и смотрит аналитику",
                new[] { "Читать каналы", "Писать в каналах", "Загружать файлы", "Закреплять посты", "Создавать каналы", "Управлять задачами", "Создавать формы", "Просматривать аналитику" }),
            new RoleTemplate("accountant", "Бухгалтер", "FIN", "#00a888", "Ведёт кассу, бюджеты и финансовые отчёты",
                new[] { "Читать каналы", "Писать в каналах", "Загружать файлы", "Просматривать финансы", "Управлять финансами", "Просматривать аналитику" }),
            new RoleTemplate("hr", "HR-менеджер", "HR", "#e24d8b", "Принимает людей, распределяет по отделам, проводит опросы",
                new[] { "Читать каналы", "Писать в каналах", "Загружать файлы", "Принимать участников", "Кикать участников", "Создавать формы", "Управлять отделами" }),
            new RoleTemplate("moderator", "Модератор", "MOD", "#9887ef", "Следит за порядком в каналах",
                new[] { "Читать каналы", "Писать в каналах", "Удалять сообщения", "Закреплять посты", "Кикать участников", "Просматривать логи" }),
            new RoleTemplate("employee", "Сотрудник", "STAFF", "#0aac23", "Обычный участник: каналы и файлы",
                new[] { "Читать каналы", "Писать в каналах", "Загружать файлы" }),
            new RoleTemplate("guest", "Гость", "GUEST", "#8a8a9a", "Только читает открытые каналы",
                new[] { "Читать каналы" }),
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


        /// <summary>Индивидуальные права участника (сверх ролей).</summary>
        public static List<string> ExtraPermissions(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<string>();
            try
            {
                return (JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>())
                    .Where(p => AllPermissions.Contains(p)).Distinct().ToList();
            }
            catch (JsonException) { return new List<string>(); }
        }

        /// <summary>Все права участника: по всем его ролям плюс индивидуальные права. Единая точка расчёта для всего приложения.</summary>
        public static List<string> ForUser(IEnumerable<OrgRole> orgRoles, User user) =>
            ForUser(orgRoles, user.Role, user.RolesJson, user.ExtraPermsJson);

        public static List<string> ForUser(IEnumerable<OrgRole> orgRoles, string? role, string? rolesJson, string? extraJson)
        {
            var perms = PermissionsForUser(orgRoles, role, rolesJson);
            perms.AddRange(ExtraPermissions(extraJson));
            return perms.Distinct().ToList();
        }

        /// <summary>Делает пользователя рядовым участником организации (без роли и без прав администратора).</summary>
        public static void JoinUser(User user, Organization org)
        {
            user.OrgCode = org.InviteCode;
            user.IsAdmin = false;
            user.Role = "";
            user.RolesJson = "[]";
            user.ExtraPermsJson = "[]";
            user.DepartmentId = null;
        }

        /// <summary>Роль по умолчанию для новичков, если она ещё существует в организации; иначе "".</summary>
        public static async Task<string> DefaultRoleAsync(AppDbContext db, Organization org)
        {
            if (string.IsNullOrWhiteSpace(org.DefaultRole)) return "";
            var exists = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(
                db.OrgRoles, r => r.OrganizationId == org.Id && r.Name == org.DefaultRole);
            return exists ? org.DefaultRole : "";
        }

        /// <summary>Убирает пользователя из организации.</summary>
        public static void ClearMembership(User user)
        {
            user.OrgCode = "";
            user.IsAdmin = false;
            user.Role = "";
            user.RolesJson = "[]";
            user.ExtraPermsJson = "[]";
            user.DepartmentId = null;
        }
    }
}
