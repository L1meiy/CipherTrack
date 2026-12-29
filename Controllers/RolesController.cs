using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json;
using CipherTrack.Models;
using CipherTrack.Services;

namespace CipherTrack.Controllers
{
    public sealed class RoleVm
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string Color { get; init; } = "#aaaaaa";
        public string Badge { get; init; } = "";
        public string Description { get; init; } = "";
        public List<string> Perms { get; init; } = new();
        public int MemberCount { get; set; }
        public bool IsDefault { get; init; }
        public bool IsAllRights => Perms.Any(p => p.StartsWith("Все права", StringComparison.OrdinalIgnoreCase));
        /// <summary>Роль со «Всеми правами» меняет только администратор.</summary>
        public bool Locked { get; init; }
        /// <summary>Первый цвет — для точек и подписей, если у роли градиент.</summary>
        public string Solid => RolesController.SolidColor(Color);
        public string Css => Color.StartsWith("gradient:") ? Color.Substring(9) : Color;
    }

    public sealed class RoleMemberVm
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string Login { get; init; } = "";
        public string Avatar { get; init; } = "";
        public string Initials { get; init; } = "";
        public string Department { get; init; } = "";
        public List<string> Roles { get; init; } = new();
        public List<string> Extra { get; init; } = new();
        public bool IsOwner { get; init; }
        public bool IsAdmin { get; init; }
        public bool IsMe { get; init; }
        /// <summary>Можно менять роли и индивидуальные права этого человека.</summary>
        public bool Editable { get; init; }
        public bool Kickable { get; init; }
        /// <summary>Итоговые права: право → откуда оно (роль или «лично»).</summary>
        public List<(string Perm, string From)> Effective { get; init; } = new();
    }

    public sealed class RolesPageModel
    {
        public string OrgName { get; init; } = "";
        public List<RoleVm> Roles { get; init; } = new();
        public List<RoleMemberVm> Members { get; init; } = new();
        public bool CanManage { get; init; }
        public bool IsAdmin { get; init; }
        public bool AiOn { get; init; }
        public string DefaultRole { get; init; } = "";
        public string Tab { get; init; } = "roles";
        public int Selected { get; init; }
    }

    [Authorize]
    public class RolesController : Controller
    {
        public const int MaxRoles = 50, MaxName = 40, MaxDescription = 200;
        public static readonly string[] Colors = { "#338ced", "#00a888", "#0aac23", "#d28e05", "#e76624", "#eb6263", "#e24d8b", "#9887ef", "#8a8a9a" };
        public static readonly string[] Gradients =
        {
            "linear-gradient(135deg,#e74856,#f7cc1a,#e74856)",
            "linear-gradient(135deg,#b05cfc,#00bcf2,#b05cfc)",
            "linear-gradient(135deg,#16c60c,#00bcf2,#16c60c)",
            "linear-gradient(135deg,#ff8c00,#e74856,#ff8c00)",
        };

        private readonly AppDbContext _db;
        public RolesController(AppDbContext db) { _db = db; }

        private static List<string> ParseJsonList(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<string>();
            try { return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>(); }
            catch { return new List<string>(); }
        }

        private static List<string> Clean(IEnumerable<string> items) =>
            items.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct().ToList();

        private static bool IsAllRights(IEnumerable<string> perms) =>
            perms.Any(p => p.StartsWith("Все права", StringComparison.OrdinalIgnoreCase));

        private static bool IsAllRights(string? permissionsJson) => IsAllRights(ParseJsonList(permissionsJson));

        /// <summary>Права роли в каноничном виде: только известные, «Все права (ADMIN)» → «Все права».</summary>
        private static List<string> NormalizePerms(IEnumerable<string> perms) =>
            perms.Select(p => p.StartsWith("Все права", StringComparison.OrdinalIgnoreCase) ? "Все права" : p)
                 .Where(p => OrgMembership.AllPermissions.Contains(p))
                 .Distinct().ToList();

        public static string SolidColor(string color)
        {
            if (!color.StartsWith("gradient:")) return color;
            var m = System.Text.RegularExpressions.Regex.Match(color, "#[0-9a-fA-F]{6}");
            return m.Success ? m.Value : "#aaaaaa";
        }

        // Заполняются перед каждым POST-действием.
        private User _me = null!;
        private Organization _org = null!;
        private bool _isAdmin; // админ платформы/организации или владелец

        /// <summary>
        /// Изменения ролей — только для админа, владельца или роли с правом «Управлять ролями», и только внутри своей организации.
        /// Кик проверяет своё право «Кикать участников».
        /// </summary>
        public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (HttpMethods.IsPost(Request.Method))
            {
                var me = await _db.Users.FindAsync(GetUserId());
                var org = me == null || string.IsNullOrWhiteSpace(me.OrgCode)
                    ? null
                    : await _db.Organizations.Include(o => o.Roles).FirstOrDefaultAsync(o => o.InviteCode == me.OrgCode);
                if (me == null || org == null)
                {
                    context.Result = Fail("Сначала вступите в организацию");
                    return;
                }

                var isAdmin = me.IsAdmin || org.OwnerId == me.Id;
                var perms = OrgMembership.ForUser(org.Roles, me);
                var action = (context.ActionDescriptor as ControllerActionDescriptor)?.ActionName;
                var need = action == nameof(KickMember) ? "Кикать участников" : "Управлять ролями";
                if (!isAdmin && !OrgMembership.Has(perms, need))
                {
                    context.Result = IsFetch
                        ? Json(new { ok = false, error = $"Нужно право «{need}»" })
                        : StatusCode(StatusCodes.Status403Forbidden);
                    return;
                }

                _me = me;
                _org = org;
                _isAdmin = isAdmin;
            }
            await next();
        }

        /// <summary>Роль этой организации, которую текущему пользователю разрешено выдавать и менять.</summary>
        private OrgRole? FindManageableRole(string? roleName)
        {
            var role = _org.Roles.FirstOrDefault(r => r.Name == roleName);
            if (role == null) return null;
            return _isAdmin || !IsAllRights(role.PermissionsJson) ? role : null;
        }

        private async Task<OrgMember?> FindOrgMemberAsync(int userId) =>
            await _db.OrgMembers.Include(m => m.User).FirstOrDefaultAsync(m => m.UserId == userId && m.OrganizationId == _org.Id);

        // ───────────── страница ─────────────

        public async Task<IActionResult> Index(string? tab, int role = 0)
        {
            var me = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == GetUserId());
            if (me == null || string.IsNullOrWhiteSpace(me.OrgCode)) return RedirectToAction("Index", "Dashboard");
            var org = await _db.Organizations.AsNoTracking().Include(o => o.Roles).FirstOrDefaultAsync(o => o.InviteCode == me.OrgCode);
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var isAdmin = me.IsAdmin || org.OwnerId == me.Id;
            var myPerms = OrgMembership.ForUser(org.Roles, me);
            var canManage = isAdmin || OrgMembership.Has(myPerms, "Управлять ролями");
            var canKick = isAdmin || OrgMembership.Has(myPerms, "Кикать участников");

            var orgRoles = org.Roles.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).ToList();
            var roles = orgRoles.Select(r =>
            {
                var perms = NormalizePerms(ParseJsonList(r.PermissionsJson));
                return new RoleVm
                {
                    Id = r.Id,
                    Name = r.Name,
                    Color = r.Color,
                    Badge = r.Badge,
                    Description = r.Description ?? "",
                    Perms = perms,
                    IsDefault = r.Name == org.DefaultRole,
                    Locked = !isAdmin && IsAllRights(perms),
                };
            }).ToList();

            var depts = await _db.OrgDepartments.AsNoTracking().Where(d => d.OrganizationId == org.Id).ToDictionaryAsync(d => d.Id, d => d.Name);
            var users = await _db.Members(org.Id).Where(u => !u.IsBanned).ToListAsync();
            var order = roles.Select((r, i) => (r.Name, i)).ToDictionary(x => x.Name, x => x.i);

            var members = users.Select(u =>
            {
                var names = Clean(new[] { u.Role }.Concat(ParseJsonList(u.RolesJson))).Where(order.ContainsKey).OrderBy(n => order[n]).ToList();
                var extra = OrgMembership.ExtraPermissions(u.ExtraPermsJson);
                var isOwner = u.Id == org.OwnerId;
                var effective = new List<(string, string)>();
                if (isOwner || u.IsAdmin) effective.Add(("Все права", isOwner ? "владелец" : "администратор"));
                else
                {
                    var seen = new HashSet<string>();
                    if (names.Count == 0)
                        foreach (var p in OrgMembership.DefaultMemberPermissions) if (seen.Add(p)) effective.Add((p, "по умолчанию"));
                    foreach (var n in names)
                        foreach (var p in roles.First(r => r.Name == n).Perms) if (seen.Add(p)) effective.Add((p, n));
                    foreach (var p in extra) if (seen.Add(p)) effective.Add((p, "лично"));
                }
                var display = string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name.Trim();
                var parts = display.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return new RoleMemberVm
                {
                    Id = u.Id,
                    Name = display,
                    Login = u.Login,
                    Avatar = u.AvatarUrl ?? "",
                    Initials = (parts.Length >= 2 ? $"{parts[0][0]}{parts[1][0]}" : display[..Math.Min(2, display.Length)]).ToUpperInvariant(),
                    Department = u.DepartmentId is int d && depts.TryGetValue(d, out var dn) ? dn : "",
                    Roles = names,
                    Extra = extra,
                    IsOwner = isOwner,
                    IsAdmin = u.IsAdmin,
                    IsMe = u.Id == me.Id,
                    Editable = canManage && !isOwner && (isAdmin || (!u.IsAdmin && u.Id != me.Id)),
                    Kickable = canKick && !isOwner && u.Id != me.Id && (isAdmin || !u.IsAdmin),
                    Effective = effective,
                };
            })
            .OrderBy(m => m.IsOwner ? 0 : 1)
            .ThenBy(m => m.Roles.Count == 0 ? int.MaxValue : order[m.Roles[0]])
            .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

            foreach (var r in roles) r.MemberCount = members.Count(m => m.Roles.Contains(r.Name));

            ViewBag.HasOrg = true;
            return View(new RolesPageModel
            {
                OrgName = org.Name,
                Roles = roles,
                Members = members,
                CanManage = canManage,
                IsAdmin = isAdmin,
                AiOn = HttpContext.RequestServices.GetRequiredService<CipherTrack.Services.AiService>().IsConfigured
                    && org.AiEnabled && await CipherTrack.Services.BillingService.HasAiPlanAsync(_db, org.Id),
                DefaultRole = roles.Any(r => r.IsDefault) ? org.DefaultRole : "",
                Tab = tab is "members" or "matrix" ? tab : "roles",
                Selected = roles.Any(r => r.Id == role) ? role : roles.FirstOrDefault()?.Id ?? 0,
            });
        }

        // ───────────── роли ─────────────

        private static readonly System.Text.RegularExpressions.Regex HexColor = new("^#[0-9a-fA-F]{6}$");
        private static readonly System.Text.RegularExpressions.Regex GradColor = new(@"^linear-gradient\(\d{1,3}deg(,\s*#[0-9a-fA-F]{6}(\s+\d{1,3}%)?){2,4}\)$");

        /// <summary>Цвет роли попадает в style-атрибуты: принимаем только #rrggbb или gradient:linear-gradient(...) из hex-цветов.</summary>
        private static string SafeRoleColor(string? color)
        {
            color = (color ?? "").Trim();
            if (HexColor.IsMatch(color)) return color.ToLowerInvariant();
            if (color.StartsWith("gradient:") && GradColor.IsMatch(color.Substring(9))) return color;
            return "#8a8a9a";
        }

        private static string SafeBadge(string? badge)
        {
            badge = new string((badge ?? "").Trim().Where(c => !char.IsControl(c)).ToArray());
            return badge.Length > 8 ? badge.Substring(0, 8) : badge;
        }

        private static string SafeDescription(string? s)
        {
            s = new string((s ?? "").Trim().Where(c => !char.IsControl(c)).ToArray());
            return s.Length > MaxDescription ? s[..MaxDescription] : s;
        }

        private string? ValidateName(string name, int exceptId)
        {
            if (name.Length == 0) return "Введите название роли";
            if (name.Length > MaxName) return $"Название — не длиннее {MaxName} символов";
            if (_org.Roles.Any(r => r.Id != exceptId && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
                return $"Роль «{name}» уже есть — выберите другое название";
            return null;
        }

        [HttpPost]
        public async Task<IActionResult> Create(string name, string color, string badge, string? description, string permissionsJson)
        {
            name = (name ?? "").Trim();
            var permissions = NormalizePerms(ParseJsonList(permissionsJson));
            var err = ValidateName(name, 0);
            if (err != null) return Fail(err);
            if (_org.Roles.Count >= MaxRoles) return Fail($"Ролей уже {MaxRoles} — удалите лишние");
            if (!_isAdmin && IsAllRights(permissions)) return Fail("Выдавать «Все права» может только администратор");

            var role = new OrgRole
            {
                Name = name,
                Color = SafeRoleColor(color),
                Badge = SafeBadge(badge),
                Description = SafeDescription(description),
                PermissionsJson = JsonSerializer.Serialize(permissions),
                SortOrder = (_org.Roles.Select(r => (int?)r.SortOrder).Max() ?? 0) + 1,
                OrganizationId = _org.Id
            };
            _db.OrgRoles.Add(role);
            _db.Logs.Add(new Log { Action = "CREATE_ROLE", Details = $"name=\"{name}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(role.Id, role.Name, $"Роль «{role.Name}» создана");
        }

        [HttpPost]
        public async Task<IActionResult> Edit(int id, string name, string color, string badge, string? description, string permissionsJson)
        {
            name = (name ?? "").Trim();
            var permissions = NormalizePerms(ParseJsonList(permissionsJson));
            var role = _org.Roles.FirstOrDefault(r => r.Id == id);
            if (role == null) return Fail("Роль не найдена — возможно, её удалили");
            if (!_isAdmin && (IsAllRights(role.PermissionsJson) || IsAllRights(permissions)))
                return Fail("Роли со «Всеми правами» меняет только администратор");
            var err = ValidateName(name, id);
            if (err != null) return Fail(err);

            var oldName = role.Name;
            role.Name = name;
            role.Color = SafeRoleColor(color);
            role.Badge = SafeBadge(badge);
            role.Description = SafeDescription(description);
            role.PermissionsJson = JsonSerializer.Serialize(permissions);
            if (!string.Equals(oldName, name, StringComparison.Ordinal)) await RenameEverywhereAsync(oldName, name);

            _db.Logs.Add(new Log { Action = "EDIT_ROLE", Details = $"name=\"{name}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(role.Id, role.Name, $"Роль «{role.Name}» сохранена");
        }

        /// <summary>Переименование роли: участники, доступы каналов и роль по умолчанию.</summary>
        private async Task RenameEverywhereAsync(string oldName, string name)
        {
            var members = await _db.OrgMembers.Where(m => m.OrganizationId == _org.Id).ToListAsync();
            foreach (var user in members)
            {
                var list = ParseJsonList(user.RolesJson);
                var changed = false;
                for (var i = 0; i < list.Count; i++)
                    if (list[i] == oldName) { list[i] = name; changed = true; }
                if (user.Role == oldName) { user.Role = name; changed = true; }
                if (changed) user.RolesJson = JsonSerializer.Serialize(Clean(list));
            }
            var channels = await _db.Channels.Where(c => c.OrganizationId == _org.Id).ToListAsync();
            foreach (var channel in channels)
            {
                var allowed = ParseJsonList(channel.AllowedRolesJson);
                if (!allowed.Contains(oldName)) continue;
                channel.AllowedRolesJson = JsonSerializer.Serialize(Clean(allowed.Select(a => a == oldName ? name : a)));
            }
            if (_org.DefaultRole == oldName) _org.DefaultRole = name;
        }

        /// <summary>Быстрое включение/выключение одного права (матрица прав).</summary>
        [HttpPost]
        public async Task<IActionResult> TogglePerm(int id, string perm, bool on)
        {
            var role = _org.Roles.FirstOrDefault(r => r.Id == id);
            if (role == null) return Fail("Роль не найдена — возможно, её удалили");
            if (!OrgMembership.AllPermissions.Contains(perm)) return Fail("Такого права нет");
            var perms = NormalizePerms(ParseJsonList(role.PermissionsJson));
            if (!_isAdmin && (IsAllRights(perms) || perm == "Все права"))
                return Fail("«Все права» выдаёт и снимает только администратор");
            if (on) { if (!perms.Contains(perm)) perms.Add(perm); }
            else perms.Remove(perm);
            role.PermissionsJson = JsonSerializer.Serialize(perms);
            _db.Logs.Add(new Log { Action = "EDIT_ROLE", Details = $"name=\"{role.Name}\" {(on ? "+" : "-")}{perm}", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Json(new { ok = true, perms });
        }

        [HttpPost]
        public async Task<IActionResult> Duplicate(int id)
        {
            var src = _org.Roles.FirstOrDefault(r => r.Id == id);
            if (src == null) return Fail("Роль не найдена — возможно, её удалили");
            if (_org.Roles.Count >= MaxRoles) return Fail($"Ролей уже {MaxRoles} — удалите лишние");
            if (!_isAdmin && IsAllRights(src.PermissionsJson)) return Fail("Роли со «Всеми правами» копирует только администратор");

            var baseName = src.Name.Length > MaxName - 10 ? src.Name[..(MaxName - 10)] : src.Name;
            var name = baseName + " (копия)";
            for (var i = 2; _org.Roles.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
                name = $"{baseName} (копия {i})";

            // Копия встаёт сразу под оригиналом.
            foreach (var r in _org.Roles.Where(r => r.SortOrder > src.SortOrder)) r.SortOrder++;
            var role = new OrgRole
            {
                Name = name,
                Color = src.Color,
                Badge = src.Badge,
                Description = src.Description,
                PermissionsJson = src.PermissionsJson,
                SortOrder = src.SortOrder + 1,
                OrganizationId = _org.Id
            };
            _db.OrgRoles.Add(role);
            _db.Logs.Add(new Log { Action = "CREATE_ROLE", Details = $"name=\"{name}\" copy={src.Id}", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(role.Id, role.Name, $"Создана копия «{role.Name}»");
        }

        /// <summary>Роль, которую получают новички. id = 0 — новички без роли.</summary>
        [HttpPost]
        public async Task<IActionResult> SetDefault(int id)
        {
            var role = id == 0 ? null : _org.Roles.FirstOrDefault(r => r.Id == id);
            if (id != 0 && role == null) return Fail("Роль не найдена — возможно, её удалили");
            if (role != null && IsAllRights(role.PermissionsJson)) return Fail("Роль со «Всеми правами» нельзя давать всем новичкам");
            _org.DefaultRole = role?.Name ?? "";
            _db.Logs.Add(new Log { Action = "DEFAULT_ROLE", Details = $"role=\"{_org.DefaultRole}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(role?.Id ?? 0, role?.Name ?? "", role == null ? "Новички будут вступать без роли" : $"Новички будут получать роль «{role.Name}»");
        }

        [HttpPost]
        public async Task<IActionResult> Delete(int id)
        {
            var role = _org.Roles.FirstOrDefault(r => r.Id == id);
            if (role == null) return Fail("Роль не найдена — возможно, её уже удалили");
            if (!_isAdmin && IsAllRights(role.PermissionsJson)) return Fail("Роли со «Всеми правами» удаляет только администратор");

            var members = await _db.OrgMembers.Where(m => m.OrganizationId == _org.Id).ToListAsync();
            foreach (var user in members)
            {
                var list = ParseJsonList(user.RolesJson);
                if (list.Remove(role.Name)) user.RolesJson = JsonSerializer.Serialize(list);
                if (user.Role == role.Name) user.Role = list.FirstOrDefault() ?? "";
            }
            var channels = await _db.Channels.Where(c => c.OrganizationId == _org.Id).ToListAsync();
            foreach (var channel in channels)
            {
                var allowed = ParseJsonList(channel.AllowedRolesJson);
                if (!allowed.Remove(role.Name)) continue;
                channel.AllowedRolesJson = JsonSerializer.Serialize(allowed);
                if (channel.IsPrivate && allowed.Count == 0) channel.IsPrivate = false;
            }
            if (_org.DefaultRole == role.Name) _org.DefaultRole = "";

            _db.OrgRoles.Remove(role);
            var rest = _org.Roles.Where(r => r.Id != id).OrderBy(r => r.SortOrder).ThenBy(r => r.Id).ToList();
            for (var i = 0; i < rest.Count; i++) rest[i].SortOrder = i + 1;
            _db.Logs.Add(new Log { Action = "DELETE_ROLE", Details = $"id={id} name=\"{role.Name}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(id, role.Name, $"Роль «{role.Name}» удалена");
        }

        [HttpPost]
        public async Task<IActionResult> Reorder([FromBody] int[] roleIds)
        {
            if (roleIds == null || roleIds.Length == 0) return Fail("Пустой порядок ролей");
            var map = _org.Roles.ToDictionary(r => r.Id);
            var ordered = roleIds.Where(map.ContainsKey).Distinct().ToList();
            ordered.AddRange(_org.Roles.Where(r => !ordered.Contains(r.Id)).OrderBy(r => r.SortOrder).ThenBy(r => r.Id).Select(r => r.Id));
            for (var i = 0; i < ordered.Count; i++) map[ordered[i]].SortOrder = i + 1;
            _db.Logs.Add(new Log { Action = "REORDER_ROLES", Details = $"org={_org.Id} count={ordered.Count}", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Json(new { ok = true });
        }

        /// <summary>Создать роль из готового шаблона (Руководитель, Бухгалтер, HR…).</summary>
        [HttpPost]
        public async Task<IActionResult> Template(string key)
        {
            var t = OrgMembership.RoleTemplates.FirstOrDefault(x => x.Key == key);
            if (t == null) return Fail("Шаблон не найден");
            if (_org.Roles.Any(r => string.Equals(r.Name, t.Name, StringComparison.OrdinalIgnoreCase))) return Fail($"Роль «{t.Name}» уже есть");
            if (_org.Roles.Count >= MaxRoles) return Fail($"Ролей уже {MaxRoles} — удалите лишние");

            var role = new OrgRole
            {
                Name = t.Name,
                Color = SafeRoleColor(t.Color),
                Badge = SafeBadge(t.Badge),
                Description = SafeDescription(t.About),
                PermissionsJson = JsonSerializer.Serialize(NormalizePerms(t.Permissions)),
                SortOrder = (_org.Roles.Select(r => (int?)r.SortOrder).Max() ?? 0) + 1,
                OrganizationId = _org.Id
            };
            _db.OrgRoles.Add(role);
            _db.Logs.Add(new Log { Action = "CREATE_ROLE", Details = $"name=\"{t.Name}\" template={t.Key}", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(role.Id, role.Name, $"Роль «{role.Name}» создана");
        }

        // ───────────── участники ─────────────

        private async Task<(OrgMember? target, string? error)> EditableMemberAsync(int userId)
        {
            var target = await FindOrgMemberAsync(userId);
            if (target == null) return (null, "Участник не найден в организации");
            if (target.UserId == _org.OwnerId) return (null, "У владельца и так все права");
            if (target.IsAdmin && !_isAdmin) return (null, "Администратора меняет только администратор");
            if (target.UserId == _me.Id && !_isAdmin) return (null, "Свои роли и права может менять только администратор");
            return (target, null);
        }

        /// <summary>Сделать роль единственной у участника (role = "" — снять все роли).</summary>
        [HttpPost]
        public async Task<IActionResult> AssignRole(int userId2, string? role)
        {
            var (target, err) = await EditableMemberAsync(userId2);
            if (target == null) return Fail(err!);
            if (string.IsNullOrWhiteSpace(role))
            {
                var had = Clean(ParseJsonList(target.RolesJson).Append(target.Role));
                if (had.Any(n => _org.Roles.Any(r => r.Name == n) && FindManageableRole(n) == null))
                    return Fail("Роль со «Всеми правами» снимает только администратор");
                target.Role = "";
                target.RolesJson = "[]";
            }
            else
            {
                var orgRole = FindManageableRole(role);
                if (orgRole == null) return Fail("Эту роль может выдать только администратор");
                target.Role = orgRole.Name;
                target.RolesJson = JsonSerializer.Serialize(new[] { orgRole.Name });
            }
            _db.Logs.Add(new Log { Action = "ASSIGN_ROLE", Details = $"user={userId2} role=\"{target.Role}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(target.UserId, target.Role, "Роль изменена");
        }

        /// <summary>Добавить участнику ещё одну роль.</summary>
        [HttpPost]
        public async Task<IActionResult> AddRole(int userId2, string role)
        {
            var (target, err) = await EditableMemberAsync(userId2);
            if (target == null) return Fail(err!);
            var orgRole = FindManageableRole(role);
            if (orgRole == null) return Fail("Эту роль может выдать только администратор");
            var list = Clean(new[] { target.Role }.Concat(ParseJsonList(target.RolesJson))).Where(n => _org.Roles.Any(r => r.Name == n)).ToList();
            if (list.Contains(orgRole.Name)) return Fail("У участника уже есть эта роль");
            list.Add(orgRole.Name);
            target.RolesJson = JsonSerializer.Serialize(list);
            target.Role = list[0];
            _db.Logs.Add(new Log { Action = "ADD_ROLE", Details = $"user={userId2} role=\"{orgRole.Name}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(target.UserId, orgRole.Name, $"Роль «{orgRole.Name}» выдана");
        }

        [HttpPost]
        public async Task<IActionResult> RemoveRole(int userId2, string role)
        {
            var (target, err) = await EditableMemberAsync(userId2);
            if (target == null) return Fail(err!);
            // Роль могли уже удалить из организации — тогда снять её можно всегда.
            if (_org.Roles.Any(r => r.Name == role) && FindManageableRole(role) == null)
                return Fail("Роль со «Всеми правами» снимает только администратор");
            var list = Clean(new[] { target.Role }.Concat(ParseJsonList(target.RolesJson)));
            list.Remove(role);
            target.RolesJson = JsonSerializer.Serialize(list);
            target.Role = list.FirstOrDefault() ?? "";
            _db.Logs.Add(new Log { Action = "REMOVE_ROLE", Details = $"user={userId2} role=\"{role}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Done(target.UserId, role, $"Роль «{role}» снята");
        }

        /// <summary>Индивидуальные права участника — сверх тех, что дают его роли.</summary>
        [HttpPost]
        public async Task<IActionResult> SetExtraPerms(int userId2, string? permissionsJson)
        {
            var (target, err) = await EditableMemberAsync(userId2);
            if (target == null) return Fail(err!);
            var perms = OrgMembership.ExtraPermissions(permissionsJson);
            if (!_isAdmin && IsAllRights(perms)) return Fail("Выдавать «Все права» может только администратор");
            target.ExtraPermsJson = JsonSerializer.Serialize(perms);
            _db.Logs.Add(new Log { Action = "SET_EXTRA_PERMS", Details = $"user={userId2} perms=\"{string.Join(", ", perms)}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Json(new { ok = true, perms });
        }

        [HttpPost]
        public async Task<IActionResult> KickMember(int userId2)
        {
            if (userId2 == _me.Id) return Fail("Себя исключить нельзя — для этого есть «Покинуть организацию»");
            var member = await FindOrgMemberAsync(userId2);
            if (member?.User is not User target) return Fail("Участник не найден в организации");
            if (target.Id == _org.OwnerId) return Fail("Владельца исключить нельзя");
            if (member.IsAdmin && !_isAdmin) return Fail("Администратора исключает только администратор");
            await Memberships.RemoveAsync(_db, target, _org);
            _db.Logs.Add(new Log { Action = "KICK_MEMBER", Details = $"user={userId2} org={_org.Id}", UserId = _me.Id });
            await _db.SaveChangesAsync();
            AccountSecurity.ReconnectAfterResponse(HttpContext, target.Id);
            var who = string.IsNullOrWhiteSpace(target.Name) ? target.Login : target.Name;
            return Done(target.Id, who, $"{who} исключён из организации");
        }

        // ───────────── ответы ─────────────

        private bool IsFetch => Request.Headers["X-Requested-With"] == "fetch";

        private IActionResult Fail(string message)
        {
            if (IsFetch) return Json(new { ok = false, error = message });
            TempData["RolesErr"] = message;
            return RedirectToAction("Index");
        }

        private IActionResult Done(int id, string name, string message)
        {
            if (IsFetch) return Json(new { ok = true, id, name, message });
            TempData["RolesOk"] = message;
            return RedirectToAction("Index");
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return int.TryParse(claim?.Value, out var id) ? id : 0;
        }
    }
}
