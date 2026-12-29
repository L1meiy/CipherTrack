using System.Security.Claims;
using System.Text.RegularExpressions;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public sealed record DeptMember(int Id, string Name, string Login, string Avatar, string Initials, string Role, int? DepartmentId);

    public sealed class DeptNode
    {
        public OrgDepartment Dept { get; init; } = new();
        public int Depth { get; init; }
        public DeptMember? Head { get; init; }
        public List<DeptMember> Members { get; init; } = new();
        public List<DeptNode> Children { get; } = new();
        /// <summary>Люди в отделе вместе со всеми вложенными подразделениями.</summary>
        public int TotalMembers => Members.Count + Children.Sum(c => c.TotalMembers);
        public string Path { get; init; } = "";
    }

    public class DepartmentsIndexModel
    {
        public List<DeptNode> Roots { get; set; } = new();
        public List<DeptNode> Flat { get; set; } = new();
        public List<DeptMember> Members { get; set; } = new();
        public bool CanManage { get; set; }
        public int MeId { get; set; }
        public int Unassigned => Members.Count(m => m.DepartmentId == null || !Flat.Any(f => f.Dept.Id == m.DepartmentId));
    }

    /// <summary>
    /// Отделы организации: дерево подразделений, руководители и распределение сотрудников.
    /// Смотрят все участники; менять может администратор, владелец и роль с правом «Управлять отделами».
    /// </summary>
    [Authorize]
    public class DepartmentsController : Controller
    {
        public const int MaxDepartments = 100, MaxDepth = 6, MaxName = 60, MaxDescription = 300;
        public static readonly string[] Colors = { "#338ced", "#e76624", "#00a888", "#d28e05", "#e24d8b", "#0aac23", "#9887ef", "#eb6263" };

        private readonly AppDbContext _db;
        public DepartmentsController(AppDbContext db) { _db = db; }

        private sealed record Ctx(User Me, Organization Org, bool CanManage);

        public async Task<IActionResult> Index()
        {
            var ctx = await ContextAsync();
            if (ctx == null)
            {
                TempData["OrgsErr"] = "Отделы живут внутри организации — сначала вступите в неё или создайте свою.";
                return Redirect("/Orgs/Index");
            }

            var members = await MembersAsync(ctx.Org);
            var depts = await _db.OrgDepartments.AsNoTracking()
                .Where(d => d.OrganizationId == ctx.Org.Id)
                .OrderBy(d => d.SortOrder).ThenBy(d => d.Name)
                .ToListAsync();
            var (roots, flat) = BuildTree(depts, members);
            return View(new DepartmentsIndexModel
            {
                Roots = roots,
                Flat = flat,
                Members = members,
                CanManage = ctx.CanManage,
                MeId = ctx.Me.Id,
            });
        }

        [HttpPost]
        public async Task<IActionResult> Save(int id, string? name, string? description, string? color, int parentId = 0, int headId = 0)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");
            if (!ctx.CanManage) return Fail("Менять отделы может администратор или роль с правом «Управлять отделами»");

            var cleanName = Regex.Replace((name ?? "").Trim(), @"\s+", " ");
            if (cleanName.Length == 0) return Fail("Введите название отдела");
            if (cleanName.Length > MaxName) return Fail($"Название — не длиннее {MaxName} символов");
            var cleanDesc = (description ?? "").Trim().Replace("\r\n", "\n");
            if (cleanDesc.Length > MaxDescription) cleanDesc = cleanDesc[..MaxDescription];
            var col = Colors.Contains(color) ? color! : Colors[0];

            var all = await _db.OrgDepartments.Where(d => d.OrganizationId == ctx.Org.Id).ToListAsync();
            OrgDepartment? dept = null;
            if (id > 0)
            {
                dept = all.FirstOrDefault(d => d.Id == id);
                if (dept == null) return Fail("Отдел не найден — возможно, его удалили");
            }
            else if (all.Count >= MaxDepartments) return Fail($"В организации может быть не больше {MaxDepartments} отделов");

            if (all.Any(d => d.Id != id && d.ParentId == (parentId > 0 ? parentId : null)
                             && string.Equals(d.Name, cleanName, StringComparison.CurrentCultureIgnoreCase)))
                return Fail("Отдел с таким названием уже есть на этом уровне");

            int? parent = null;
            if (parentId > 0)
            {
                var p = all.FirstOrDefault(d => d.Id == parentId);
                if (p == null) return Fail("Вышестоящий отдел не найден");
                if (dept != null && (p.Id == dept.Id || IsDescendant(all, p.Id, dept.Id)))
                    return Fail("Отдел нельзя вложить сам в себя или в своё подразделение");
                var depth = DepthOf(all, p.Id) + 1 + (dept == null ? 0 : SubtreeHeight(all, dept.Id));
                if (depth > MaxDepth) return Fail($"Слишком глубокая иерархия — не больше {MaxDepth} уровней");
                parent = p.Id;
            }

            OrgMember? head = null;
            if (headId > 0)
            {
                head = await _db.OrgMembers.FirstOrDefaultAsync(m => m.UserId == headId && m.OrganizationId == ctx.Org.Id && !m.User!.IsBanned);
                if (head == null) return Fail("Руководитель должен быть участником организации");
            }

            var isNew = dept == null;
            if (dept == null)
            {
                dept = new OrgDepartment
                {
                    OrganizationId = ctx.Org.Id,
                    CreatedById = ctx.Me.Id,
                    CreatedAt = DateTime.Now,
                    SortOrder = all.Count == 0 ? 0 : all.Max(d => d.SortOrder) + 1,
                };
                _db.OrgDepartments.Add(dept);
            }
            dept.Name = cleanName;
            dept.Description = cleanDesc;
            dept.Color = col;
            dept.ParentId = parent;
            dept.HeadId = head?.UserId;
            await _db.SaveChangesAsync();

            // Руководитель без отдела сразу попадает в свой.
            if (head != null && (head.DepartmentId == null || !all.Any(d => d.Id == head.DepartmentId)))
            {
                head.DepartmentId = dept.Id;
                await _db.SaveChangesAsync();
            }

            Audit(ctx, isNew ? "DEPT_CREATE" : "DEPT_EDIT", $"{dept.Id}: {cleanName}");
            return Done(dept.Id, isNew ? $"Отдел «{cleanName}» создан" : "Отдел сохранён");
        }

        [HttpPost]
        public async Task<IActionResult> Delete(int id)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");
            if (!ctx.CanManage) return Fail("Удалять отделы может администратор или роль с правом «Управлять отделами»");
            var dept = await _db.OrgDepartments.FirstOrDefaultAsync(d => d.Id == id && d.OrganizationId == ctx.Org.Id);
            if (dept == null) return Fail("Отдел не найден — возможно, его уже удалили");

            // Подразделения поднимаются на уровень выше, сотрудники переходят туда же.
            var children = await _db.OrgDepartments.Where(d => d.OrganizationId == ctx.Org.Id && d.ParentId == id).ToListAsync();
            foreach (var c in children) c.ParentId = dept.ParentId;
            var people = await _db.OrgMembers.Where(m => m.OrganizationId == ctx.Org.Id && m.DepartmentId == id).ToListAsync();
            foreach (var m in people) m.DepartmentId = dept.ParentId;
            _db.OrgDepartments.Remove(dept);
            await _db.SaveChangesAsync();
            Audit(ctx, "DEPT_DELETE", $"{id}: {dept.Name}");
            return Done(id, $"Отдел «{dept.Name}» удалён");
        }

        [HttpPost]
        public async Task<IActionResult> Assign(int userId, int departmentId = 0)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");
            if (!ctx.CanManage) return Fail("Распределять сотрудников может администратор или роль с правом «Управлять отделами»");
            var member = await _db.OrgMembers.Include(m => m.User).FirstOrDefaultAsync(m => m.UserId == userId && m.OrganizationId == ctx.Org.Id);
            if (member?.User is not User user) return Fail("Сотрудник не найден в организации");
            OrgDepartment? dept = null;
            if (departmentId > 0)
            {
                dept = await _db.OrgDepartments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == departmentId && d.OrganizationId == ctx.Org.Id);
                if (dept == null) return Fail("Отдел не найден");
            }
            member.DepartmentId = dept?.Id;
            await _db.SaveChangesAsync();
            Audit(ctx, "DEPT_ASSIGN", $"user={user.Id} dept={dept?.Id.ToString() ?? "none"}");
            var who = string.IsNullOrWhiteSpace(user.Name) ? user.Login : user.Name;
            return Done(user.Id, dept == null ? $"{who}: без отдела" : $"{who} → {dept.Name}");
        }

        // ── дерево ──

        private static (List<DeptNode> roots, List<DeptNode> flat) BuildTree(List<OrgDepartment> depts, List<DeptMember> members)
        {
            var ids = depts.Select(d => d.Id).ToHashSet();
            var byMember = members.ToDictionary(m => m.Id);
            var flat = new List<DeptNode>();
            var roots = new List<DeptNode>();
            var seen = new HashSet<int>();

            void Walk(OrgDepartment d, int depth, List<DeptNode> into, string path)
            {
                if (!seen.Add(d.Id)) return;
                var node = new DeptNode
                {
                    Dept = d,
                    Depth = depth,
                    Head = d.HeadId != null && byMember.TryGetValue(d.HeadId.Value, out var h) ? h : null,
                    Members = members.Where(m => m.DepartmentId == d.Id).ToList(),
                    Path = path.Length == 0 ? d.Name : path + " / " + d.Name,
                };
                into.Add(node);
                flat.Add(node);
                foreach (var c in depts.Where(x => x.ParentId == d.Id)) Walk(c, depth + 1, node.Children, node.Path);
            }

            // Корни — без родителя или с потерянным родителем; всё недостижимое (цикл в старых данных) — тоже в корень.
            foreach (var d in depts.Where(d => d.ParentId == null || !ids.Contains(d.ParentId.Value))) Walk(d, 0, roots, "");
            foreach (var d in depts.Where(d => !seen.Contains(d.Id))) Walk(d, 0, roots, "");
            return (roots, flat);
        }

        private static bool IsDescendant(List<OrgDepartment> all, int candidate, int ancestor)
        {
            var cur = all.FirstOrDefault(d => d.Id == candidate);
            for (var guard = 0; cur?.ParentId != null && guard < 200; guard++)
            {
                if (cur.ParentId == ancestor) return true;
                cur = all.FirstOrDefault(d => d.Id == cur.ParentId);
            }
            return false;
        }

        /// <summary>Уровень отдела: 1 — корневой.</summary>
        private static int DepthOf(List<OrgDepartment> all, int id)
        {
            var depth = 1;
            var cur = all.FirstOrDefault(d => d.Id == id);
            for (var guard = 0; cur?.ParentId != null && guard < 200; guard++)
            {
                cur = all.FirstOrDefault(d => d.Id == cur.ParentId);
                if (cur == null) break;
                depth++;
            }
            return depth;
        }

        /// <summary>Сколько уровней под отделом (0 — нет подразделений).</summary>
        private static int SubtreeHeight(List<OrgDepartment> all, int id, int guard = 0)
        {
            if (guard > MaxDepth * 2) return 0;
            var kids = all.Where(d => d.ParentId == id).ToList();
            return kids.Count == 0 ? 0 : 1 + kids.Max(k => SubtreeHeight(all, k.Id, guard + 1));
        }

        // ── контекст ──

        private async Task<List<DeptMember>> MembersAsync(Organization org)
        {
            var users = await _db.Members(org.Id)
                .Where(u => !u.IsBanned)
                .Select(u => new { u.Id, u.Name, u.Login, u.AvatarUrl, u.Role, u.DepartmentId })
                .ToListAsync();
            return users
                .Select(u =>
                {
                    var name = string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name.Trim();
                    return new DeptMember(u.Id, name, u.Login, u.AvatarUrl ?? "", Initials(name), u.Role ?? "", u.DepartmentId);
                })
                .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static string Initials(string name)
        {
            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var s = parts.Length >= 2 ? $"{parts[0][0]}{parts[1][0]}" : name.Length > 0 ? name[..Math.Min(2, name.Length)] : "?";
            return s.ToUpperInvariant();
        }

        private async Task<Ctx?> ContextAsync()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            if (claim == null || !int.TryParse(claim.Value, out var userId)) return null;
            var me = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (me == null || string.IsNullOrWhiteSpace(me.OrgCode) || me.IsBanned) return null;
            var org = await _db.Organizations.AsNoTracking().Include(o => o.Roles).FirstOrDefaultAsync(o => o.InviteCode == me.OrgCode);
            if (org == null) return null;
            var perms = OrgMembership.ForUser(org.Roles, me);
            return new Ctx(me, org, me.IsAdmin || org.OwnerId == me.Id || OrgMembership.Has(perms, "Управлять отделами"));
        }

        private void Audit(Ctx ctx, string action, string details)
        {
            _db.Logs.Add(new Log { Action = action, Details = details, UserId = ctx.Me.Id });
            _db.SaveChanges();
        }

        private bool IsFetch => Request.Headers["X-Requested-With"] == "fetch";

        private IActionResult Fail(string message)
        {
            if (IsFetch) return Json(new { ok = false, error = message });
            TempData["DeptErr"] = message;
            return Redirect("/Departments/Index");
        }

        private IActionResult Done(int id, string message)
        {
            if (IsFetch) return Json(new { ok = true, id, message });
            TempData["DeptOk"] = message;
            return Redirect("/Departments/Index");
        }
    }
}
