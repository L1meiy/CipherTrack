using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json;
using CipherTrack.Models;

namespace CipherTrack.Controllers
{
    [Authorize]
    public class RolesController : Controller
    {
        private readonly AppDbContext _db;

        public RolesController(AppDbContext db)
        {
            _db = db;
        }

        private static List<string> ParseJsonList(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new List<string>();

            try
            {
                return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static List<string> NormalizeRoles(List<string> roles)
        {
            return roles
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Distinct()
                .ToList();
        }

        private static string ResolvePrimaryRole(List<string> roles, string? currentRole = null)
        {
            if (!string.IsNullOrWhiteSpace(currentRole) && roles.Contains(currentRole))
                return currentRole;

            return roles.FirstOrDefault() ?? "";
        }

        private static bool HasPermission(List<string> permissions, string permission)
        {
            return permissions.Any(p =>
                string.Equals(p, permission, StringComparison.OrdinalIgnoreCase) ||
                p.StartsWith("Все права", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsAllRights(string? permissionsJson) =>
            ParseJsonList(permissionsJson).Any(p => p.StartsWith("Все права", StringComparison.OrdinalIgnoreCase));

        // Заполняются перед каждым POST-действием (кроме KickMember, у него своя проверка).
        private User _me = null!;
        private Organization _org = null!;
        private bool _isAdmin; // админ организации или её владелец

        /// <summary>
        /// Все изменения ролей — только для админа организации или роли с правом «Управлять ролями»,
        /// и только внутри своей организации.
        /// </summary>
        public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var actionName = (context.ActionDescriptor as ControllerActionDescriptor)?.ActionName;
            if (HttpMethods.IsPost(Request.Method) && actionName != nameof(KickMember))
            {
                var me = await _db.Users.FindAsync(GetUserId());
                var org = me == null || string.IsNullOrWhiteSpace(me.OrgCode)
                    ? null
                    : await _db.Organizations.Include(o => o.Roles).FirstOrDefaultAsync(o => o.InviteCode == me.OrgCode);

                if (me == null || org == null)
                {
                    context.Result = BadRequest();
                    return;
                }

                var permissions = OrgMembership.ForUser(org.Roles, me);
                if (!me.IsAdmin && org.OwnerId != me.Id && !HasPermission(permissions, "Управлять ролями"))
                {
                    context.Result = StatusCode(StatusCodes.Status403Forbidden);
                    return;
                }

                _me = me;
                _org = org;
                _isAdmin = me.IsAdmin || org.OwnerId == me.Id;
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

        private async Task<User?> FindOrgMemberAsync(int userId) =>
            await _db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.OrgCode == _org.InviteCode);

        public async Task<IActionResult> Index()
        {
            var orgCode = User.FindFirst("OrgCode")?.Value ?? "";
            if (string.IsNullOrWhiteSpace(orgCode))
                return RedirectToAction("Index", "Dashboard");

            var org = await _db.Organizations
                .Include(o => o.Roles)
                .FirstOrDefaultAsync(o => o.InviteCode == orgCode);

            if (org == null)
                return RedirectToAction("Index", "Dashboard");

            var members = await _db.Users.Where(u => u.OrgCode == orgCode).ToListAsync();

            ViewBag.Org = org;
            ViewBag.Roles = org.Roles.OrderBy(r => r.SortOrder).ThenBy(r => r.Id).ToList();
            ViewBag.Members = members;
            ViewBag.UserName = User.FindFirst("FullName")?.Value ?? "";
            ViewBag.IsAdmin = User.FindFirst("IsAdmin")?.Value == "True";
            ViewBag.HasOrg = true;
            ViewBag.OrgName = org.Name;
            var me = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == GetUserId());
            ViewBag.UserRole = me?.Role ?? "";
            ViewBag.IsAdmin = me?.IsAdmin == true || (me != null && org.OwnerId == me.Id);
            ViewBag.UserId = GetUserId();

            var currentRoleName = ViewBag.UserRole as string ?? "";
            var currentRolePermissions = org.Roles.FirstOrDefault(r => r.Name == currentRoleName)?.PermissionsJson;
            var permissions = me == null ? new List<string>() : OrgMembership.ForUser(org.Roles, me);
            ViewBag.CanKickMembers = (bool)ViewBag.IsAdmin || HasPermission(permissions, "Кикать участников");
            ViewBag.CanManageRoles = (bool)ViewBag.IsAdmin || HasPermission(permissions, "Управлять ролями");
            ViewBag.Departments = await _db.OrgDepartments.AsNoTracking().Where(d => d.OrganizationId == org.Id).ToDictionaryAsync(d => d.Id, d => d.Name);
            ViewBag.AiOn = HttpContext.RequestServices.GetRequiredService<CipherTrack.Services.AiService>().IsConfigured
                && org.AiEnabled && await CipherTrack.Services.BillingService.HasAiPlanAsync(_db, org.Id);

            return View();
        }

        private static readonly System.Text.RegularExpressions.Regex HexColor = new("^#[0-9a-fA-F]{6}$");
        private static readonly System.Text.RegularExpressions.Regex GradColor = new(@"^linear-gradient\(\d{1,3}deg(,\s*#[0-9a-fA-F]{6}(\s+\d{1,3}%)?){2,4}\)$");

        /// <summary>Цвет роли попадает в style-атрибуты: принимаем только #rrggbb или gradient:linear-gradient(...) из hex-цветов.</summary>
        private static string SafeRoleColor(string? color)
        {
            color = (color ?? "").Trim();
            if (HexColor.IsMatch(color)) return color;
            if (color.StartsWith("gradient:") && GradColor.IsMatch(color.Substring(9))) return color;
            return "#aaaaaa";
        }

        private static string SafeBadge(string? badge)
        {
            badge = new string((badge ?? "").Trim().Where(c => !char.IsControl(c)).ToArray());
            if (badge.Length == 0) return "USER";
            return badge.Length > 16 ? badge.Substring(0, 16) : badge;
        }

        [HttpPost]
        public async Task<IActionResult> Create(string name, string color, string badge, string font, string permissionsJson)
        {
            var userId = _me.Id;
            var orgId = _org.Id;
            name = (name ?? "").Trim();
            var permissions = NormalizeRoles(ParseJsonList(permissionsJson));
            if (IsFetch)
            {
                // Создание из ИИ-помощника: отвечаем JSON с понятной ошибкой.
                if (name.Length == 0 || name.Length > 40) return Json(new { ok = false, error = "Название роли — от 1 до 40 символов" });
                if (_org.Roles.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))) return Json(new { ok = false, error = $"Роль «{name}» уже есть — выберите другое название" });
                if (_org.Roles.Count >= MaxRoles) return Json(new { ok = false, error = $"Ролей уже {MaxRoles} — удалите лишние" });
                if (!_isAdmin && IsAllRights(JsonSerializer.Serialize(permissions))) return Json(new { ok = false, error = "Выдавать «Все права» может только администратор" });
                permissions = permissions.Where(p => OrgMembership.AllPermissions.Contains(p)).ToList();
            }
            if (name.Length == 0 || _org.Roles.Any(r => r.Name == name))
                return RedirectToAction("Index");
            if (!_isAdmin && IsAllRights(JsonSerializer.Serialize(permissions)))
                return StatusCode(StatusCodes.Status403Forbidden);

            var nextOrder = await _db.OrgRoles
                .Where(r => r.OrganizationId == orgId)
                .Select(r => (int?)r.SortOrder)
                .MaxAsync() ?? 0;

            var role = new OrgRole
            {
                Name = name,
                Color = SafeRoleColor(color),
                Badge = SafeBadge(badge),
                PermissionsJson = JsonSerializer.Serialize(permissions),
                SortOrder = nextOrder + 1,
                OrganizationId = orgId
            };

            _db.OrgRoles.Add(role);
            _db.Logs.Add(new Log { Action = "CREATE_ROLE", Details = $"name=\"{name}\"", UserId = userId });
            await _db.SaveChangesAsync();

            return IsFetch ? Json(new { ok = true, id = role.Id, name = role.Name }) : RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> Edit(int id, string name, string color, string badge, string font, string permissionsJson)
        {
            var userId = _me.Id;
            name = (name ?? "").Trim();
            var permissions = NormalizeRoles(ParseJsonList(permissionsJson));
            var role = await _db.OrgRoles
                .Include(r => r.Organization)
                .FirstOrDefaultAsync(r => r.Id == id && r.OrganizationId == _org.Id);

            if (role != null && !_isAdmin && (IsAllRights(role.PermissionsJson) || IsAllRights(JsonSerializer.Serialize(permissions))))
                return IsFetch ? Json(new { ok = false, error = "Роли со «Всеми правами» меняет только администратор" }) : StatusCode(StatusCodes.Status403Forbidden);

            if (role != null && name.Length > 0 && !_org.Roles.Any(r => r.Id != id && r.Name == name))
            {
                var oldName = role.Name;
                role.Name = name;
                role.Color = SafeRoleColor(color);
                role.Badge = SafeBadge(badge);
                role.PermissionsJson = JsonSerializer.Serialize(permissions);

                if (!string.Equals(oldName, name, StringComparison.Ordinal))
                {
                    var users = await _db.Users
                        .Where(u => u.OrgCode == role.Organization!.InviteCode)
                        .ToListAsync();

                    foreach (var user in users)
                    {
                        var roles = ParseJsonList(user.RolesJson);
                        var changed = false;

                        for (var i = 0; i < roles.Count; i++)
                        {
                            if (roles[i] == oldName)
                            {
                                roles[i] = name;
                                changed = true;
                            }
                        }

                        if (user.Role == oldName)
                        {
                            user.Role = name;
                            changed = true;
                        }

                        if (changed)
                            user.RolesJson = JsonSerializer.Serialize(roles.Distinct().ToList());
                    }

                    var channels = await _db.Channels
                        .Where(c => c.OrganizationId == role.OrganizationId)
                        .ToListAsync();

                    foreach (var channel in channels)
                    {
                        var allowedRoles = ParseJsonList(channel.AllowedRolesJson);
                        var changed = false;

                        for (var i = 0; i < allowedRoles.Count; i++)
                        {
                            if (allowedRoles[i] == oldName)
                            {
                                allowedRoles[i] = name;
                                changed = true;
                            }
                        }

                        if (changed)
                            channel.AllowedRolesJson = JsonSerializer.Serialize(allowedRoles.Distinct().ToList());
                    }
                }

                _db.Logs.Add(new Log { Action = "EDIT_ROLE", Details = $"name=\"{name}\"", UserId = userId });
                await _db.SaveChangesAsync();
            }

            if (IsFetch)
                return role == null ? Json(new { ok = false, error = "Роль не найдена — возможно, её удалили" })
                    : role.Name != name ? Json(new { ok = false, error = $"Название «{name}» уже занято" })
                    : Json(new { ok = true, id = role.Id, name = role.Name });
            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> Delete(int id)
        {
            var userId = _me.Id;
            var role = await _db.OrgRoles
                .Include(r => r.Organization)
                .FirstOrDefaultAsync(r => r.Id == id && r.OrganizationId == _org.Id);

            if (role != null && !_isAdmin && IsAllRights(role.PermissionsJson))
                return StatusCode(StatusCodes.Status403Forbidden);

            if (role != null)
            {
                var users = await _db.Users
                    .Where(u => u.OrgCode == role.Organization!.InviteCode)
                    .ToListAsync();

                foreach (var user in users)
                {
                    var roles = ParseJsonList(user.RolesJson);
                    if (roles.Remove(role.Name))
                        user.RolesJson = JsonSerializer.Serialize(roles);

                    if (user.Role == role.Name)
                        user.Role = roles.FirstOrDefault() ?? "";
                }

                var channels = await _db.Channels
                    .Where(c => c.OrganizationId == role.OrganizationId)
                    .ToListAsync();

                foreach (var channel in channels)
                {
                    var allowedRoles = ParseJsonList(channel.AllowedRolesJson);
                    if (allowedRoles.Remove(role.Name))
                    {
                        channel.AllowedRolesJson = JsonSerializer.Serialize(allowedRoles);
                        if (channel.IsPrivate && allowedRoles.Count == 0)
                            channel.IsPrivate = false;
                    }
                }

                _db.OrgRoles.Remove(role);
                var remainingRoles = await _db.OrgRoles
                    .Where(r => r.OrganizationId == role.OrganizationId && r.Id != id)
                    .OrderBy(r => r.SortOrder)
                    .ThenBy(r => r.Id)
                    .ToListAsync();

                for (var i = 0; i < remainingRoles.Count; i++)
                    remainingRoles[i].SortOrder = i + 1;

                _db.Logs.Add(new Log { Action = "DELETE_ROLE", Details = $"id={id}", UserId = userId });
                await _db.SaveChangesAsync();
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> Reorder([FromBody] int[] roleIds)
        {
            var orgCode = User.FindFirst("OrgCode")?.Value ?? "";
            if (string.IsNullOrWhiteSpace(orgCode) || roleIds == null || roleIds.Length == 0)
                return BadRequest();

            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == orgCode);
            if (org == null)
                return BadRequest();

            var roles = await _db.OrgRoles
                .Where(r => r.OrganizationId == org.Id)
                .ToListAsync();

            var roleMap = roles.ToDictionary(r => r.Id);
            var orderedIds = roleIds.Where(roleMap.ContainsKey).Distinct().ToList();

            if (orderedIds.Count != roles.Count)
            {
                orderedIds.AddRange(
                    roles
                        .Where(r => !orderedIds.Contains(r.Id))
                        .OrderBy(r => r.SortOrder)
                        .ThenBy(r => r.Id)
                        .Select(r => r.Id));
            }

            for (var i = 0; i < orderedIds.Count; i++)
                roleMap[orderedIds[i]].SortOrder = i + 1;

            _db.Logs.Add(new Log { Action = "REORDER_ROLES", Details = $"org={org.Id} count={orderedIds.Count}", UserId = GetUserId() });
            await _db.SaveChangesAsync();

            return Ok();
        }

        [HttpPost]
        public async Task<IActionResult> KickMember(int userId2)
        {
            var orgCode = User.FindFirst("OrgCode")?.Value ?? "";
            if (string.IsNullOrWhiteSpace(orgCode))
                return BadRequest();

            var currentUserId = GetUserId();
            if (userId2 == currentUserId)
                return BadRequest();

            var org = await _db.Organizations
                .Include(o => o.Roles)
                .FirstOrDefaultAsync(o => o.InviteCode == orgCode);
            if (org == null)
                return BadRequest();

            var meUser = await _db.Users.FindAsync(currentUserId);
            var isAdmin = meUser?.IsAdmin == true || org.OwnerId == currentUserId;
            var permissions = meUser == null ? new List<string>() : OrgMembership.ForUser(org.Roles, meUser);
            if (!isAdmin && !HasPermission(permissions, "Кикать участников"))
                return Forbid();

            var targetUser = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId2 && u.OrgCode == orgCode);
            if (targetUser == null)
                return NotFound();

            if (targetUser.Id == org.OwnerId)
                return BadRequest();

            if (!isAdmin && targetUser.IsAdmin)
                return Forbid();

            OrgMembership.ClearMembership(targetUser);

            _db.Logs.Add(new Log { Action = "KICK_MEMBER", Details = $"user={userId2} org={org.Id}", UserId = currentUserId });
            await _db.SaveChangesAsync();

            return Ok();
        }

        [HttpPost]
        public Task<IActionResult> AssignRole(int userId2, string role) => GrantRole(userId2, role, "ASSIGN_ROLE", ajax: false);

        [HttpPost]
        public Task<IActionResult> AddRole(int userId2, string role) => GrantRole(userId2, role, "ADD_ROLE", ajax: true);

        private async Task<IActionResult> GrantRole(int userId2, string role, string logAction, bool ajax)
        {
            var target = await FindOrgMemberAsync(userId2);
            var orgRole = FindManageableRole(role);
            if (target == null || orgRole == null || (target.IsAdmin && !_isAdmin))
                return ajax ? BadRequest() : RedirectToAction("Index");

            var roles = ParseJsonList(target.RolesJson);
            roles.Remove(orgRole.Name);
            roles.Insert(0, orgRole.Name);

            target.Role = orgRole.Name;
            target.RolesJson = JsonSerializer.Serialize(NormalizeRoles(roles));
            _db.Logs.Add(new Log { Action = logAction, Details = $"user={userId2} role=\"{orgRole.Name}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();

            return ajax ? Ok() : RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> RemoveRole(int userId2, string role)
        {
            var target = await FindOrgMemberAsync(userId2);
            if (target == null || (target.IsAdmin && !_isAdmin))
                return BadRequest();

            // Роль могли уже удалить из организации — тогда снять её с участника можно всегда.
            var orgRole = _org.Roles.FirstOrDefault(r => r.Name == role);
            if (orgRole != null && FindManageableRole(role) == null)
                return StatusCode(StatusCodes.Status403Forbidden);

            var roles = ParseJsonList(target.RolesJson);
            roles.Remove(role);
            roles = NormalizeRoles(roles);

            target.Role = ResolvePrimaryRole(roles, target.Role == role ? null : target.Role);
            target.RolesJson = JsonSerializer.Serialize(roles);
            _db.Logs.Add(new Log { Action = "REMOVE_ROLE", Details = $"user={userId2} role=\"{role}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();

            return Ok();
        }

        private bool IsFetch => Request.Headers["X-Requested-With"] == "fetch";

        /// <summary>Создать роль из готового шаблона (Руководитель, Бухгалтер, HR…).</summary>
        [HttpPost]
        public async Task<IActionResult> Template(string key)
        {
            var t = OrgMembership.RoleTemplates.FirstOrDefault(x => x.Key == key);
            if (t == null) return Json(new { ok = false, error = "Шаблон не найден" });
            if (_org.Roles.Any(r => string.Equals(r.Name, t.Name, StringComparison.OrdinalIgnoreCase)))
                return Json(new { ok = false, error = $"Роль «{t.Name}» уже есть" });
            if (_org.Roles.Count >= MaxRoles) return Json(new { ok = false, error = $"Ролей уже {MaxRoles} — удалите лишние" });

            var nextOrder = _org.Roles.Select(r => (int?)r.SortOrder).Max() ?? 0;
            var role = new OrgRole
            {
                Name = t.Name,
                Color = SafeRoleColor(t.Color),
                Badge = SafeBadge(t.Badge),
                PermissionsJson = JsonSerializer.Serialize(t.Permissions.Where(p => OrgMembership.AllPermissions.Contains(p)).ToList()),
                SortOrder = nextOrder + 1,
                OrganizationId = _org.Id
            };
            _db.OrgRoles.Add(role);
            _db.Logs.Add(new Log { Action = "CREATE_ROLE", Details = $"name=\"{t.Name}\" template={t.Key}", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Json(new { ok = true, id = role.Id, name = role.Name });
        }

        private const int MaxRoles = 50;

        /// <summary>Индивидуальные права участника — сверх тех, что дают его роли.</summary>
        [HttpPost]
        public async Task<IActionResult> SetExtraPerms(int userId2, string? permissionsJson)
        {
            var target = await FindOrgMemberAsync(userId2);
            if (target == null) return Json(new { ok = false, error = "Участник не найден" });
            if (target.Id == _org.OwnerId) return Json(new { ok = false, error = "У владельца и так все права" });
            if (target.IsAdmin && !_isAdmin) return Json(new { ok = false, error = "Права администратора меняет только администратор" });
            if (target.Id == _me.Id && !_isAdmin) return Json(new { ok = false, error = "Свои права может менять только администратор" });

            var perms = OrgMembership.ExtraPermissions(permissionsJson);
            if (!_isAdmin && perms.Any(p => p.StartsWith("Все права", StringComparison.OrdinalIgnoreCase)))
                return Json(new { ok = false, error = "Выдавать «Все права» может только администратор" });

            target.ExtraPermsJson = JsonSerializer.Serialize(perms);
            _db.Logs.Add(new Log { Action = "SET_EXTRA_PERMS", Details = $"user={userId2} perms=\"{string.Join(", ", perms)}\"", UserId = _me.Id });
            await _db.SaveChangesAsync();
            return Json(new { ok = true, perms });
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return int.TryParse(claim?.Value, out var id) ? id : 0;
        }
    }
}
