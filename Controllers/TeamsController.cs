using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public sealed class TeamRow
    {
        public WsMember Member { get; init; } = new(0, "", "", "", "", null, false, false);
        public string Department { get; init; } = "";
        public string DepartmentColor { get; init; } = "";
        public string RoleLabel { get; init; } = "";
        public string Status { get; init; } = PresenceTracker.Offline;
        public int OpenTasks { get; init; }
    }

    public sealed class TeamGroup
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string Color { get; init; } = "";
        public int Count { get; init; }
        public int Online { get; init; }
    }

    public sealed class TeamsIndexModel
    {
        public List<TeamRow> Rows { get; set; } = new();
        public List<TeamGroup> Groups { get; set; } = new();
        public int MembersTotal { get; set; }
        public int OnlineTotal { get; set; }
        public int PendingRequests { get; set; }
        public int Dept { get; set; }
        public string Query { get; set; } = "";
        public bool CanInvite { get; set; }
        public int MeId { get; set; }
        public string InviteCode { get; set; } = "";
    }

    /// <summary>«Команды»: справочник сотрудников по отделам со статусом в сети и нагрузкой по задачам.</summary>
    public class TeamsController : WorkspaceBase
    {
        public TeamsController(AppDbContext db) : base(db) { }
        protected override string Area => "Teams";
        protected override string HomeUrl => "/Teams/Index";

        public static string StatusLabel(string s) => s switch
        {
            PresenceTracker.Online => "В сети",
            PresenceTracker.Idle => "Отошёл",
            PresenceTracker.Dnd => "Не беспокоить",
            _ => "Не в сети",
        };

        public async Task<IActionResult> Index(int dept = 0, string? q = null)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();

            var members = await MembersAsync(ctx.Org);
            var departments = await DepartmentsAsync(ctx.Org.Id);
            var depById = departments.ToDictionary(d => d.Id);
            var openTasks = await Db.OrgTasks.AsNoTracking()
                .Where(t => t.OrganizationId == ctx.Org.Id && t.Status != "done" && t.AssigneeId != null)
                .GroupBy(t => t.AssigneeId!.Value).Select(g => new { Id = g.Key, N = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.N);

            var rows = members.Select(mm =>
            {
                var dep = mm.DepartmentId is int d && depById.TryGetValue(d, out var od) ? od : null;
                return new TeamRow
                {
                    Member = mm,
                    Department = dep?.Name ?? "",
                    DepartmentColor = dep?.Color ?? "",
                    RoleLabel = mm.IsOwner ? "Владелец" : mm.Role.Length > 0 ? mm.Role : mm.IsAdmin ? "Администратор" : "Участник",
                    Status = mm.Id == ctx.Me.Id && PresenceTracker.StatusFor(mm.Id) == PresenceTracker.Offline && ctx.Me.PresenceMode != PresenceTracker.Invisible
                        ? PresenceTracker.Online : PresenceTracker.StatusFor(mm.Id),
                    OpenTasks = openTasks.TryGetValue(mm.Id, out var n) ? n : 0,
                };
            }).ToList();

            bool IsUp(TeamRow r) => r.Status != PresenceTracker.Offline;
            var groups = departments.Select(d => new TeamGroup
            {
                Id = d.Id, Name = d.Name, Color = d.Color,
                Count = rows.Count(r => r.Member.DepartmentId == d.Id),
                Online = rows.Count(r => r.Member.DepartmentId == d.Id && IsUp(r)),
            }).ToList();
            var noDept = rows.Count(r => r.Department.Length == 0);
            if (noDept > 0 && departments.Count > 0)
                groups.Add(new TeamGroup { Id = -1, Name = "Без отдела", Color = "#64748b", Count = noDept, Online = rows.Count(r => r.Department.Length == 0 && IsUp(r)) });

            var query = (q ?? "").Trim();
            if (query.Length > 100) query = query[..100];
            var shown = rows.AsEnumerable();
            if (dept > 0) shown = shown.Where(r => r.Member.DepartmentId == dept);
            else if (dept == -1) shown = shown.Where(r => r.Department.Length == 0);
            if (query.Length > 0)
                shown = shown.Where(r => r.Member.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                                      || r.RoleLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                                      || r.Department.Contains(query, StringComparison.CurrentCultureIgnoreCase));

            var canInvite = ctx.Can("Принимать участников");
            return View(new TeamsIndexModel
            {
                Rows = shown.OrderBy(r => r.Status == PresenceTracker.Offline).ThenBy(r => r.Member.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
                Groups = groups,
                MembersTotal = rows.Count,
                OnlineTotal = rows.Count(IsUp),
                PendingRequests = canInvite ? await Db.OrgJoinRequests.CountAsync(r => r.OrganizationId == ctx.Org.Id && r.Status == "pending") : 0,
                Dept = dept,
                Query = query,
                CanInvite = canInvite,
                MeId = ctx.Me.Id,
                InviteCode = canInvite ? ctx.Org.InviteCode : "",
            });
        }
    }
}
