using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public sealed class ProjectCard
    {
        public OrgProject Project { get; init; } = new();
        public int Total { get; set; }
        public int Done { get; set; }
        public int Open { get; set; }
        public int Overdue { get; set; }
        public DateTime? NextDue { get; set; }
        public DateTime? LastActivity { get; set; }
        public List<WsMember> People { get; set; } = new();
        public int Percent => Total == 0 ? 0 : (int)Math.Round(Done * 100.0 / Total);
    }

    public sealed class ProjectsIndexModel
    {
        public List<ProjectCard> Projects { get; set; } = new();
        public string Query { get; set; } = "";
        public string Filter { get; set; } = "all";
        public int TotalCount { get; set; }
        public bool CanManage { get; set; }
        public int NoProjectOpen { get; set; }
    }

    /// <summary>Обзор проектов организации: прогресс по задачам, участники, просроченное. Сами задачи — на доске «Задачи».</summary>
    public class ProjectsController : WorkspaceBase
    {
        public ProjectsController(AppDbContext db) : base(db) { }
        protected override string Area => "Projects";
        protected override string HomeUrl => "/Projects/Index";

        /// <summary>Проекты с прогрессом (для страницы и дашборда).</summary>
        public static async Task<List<ProjectCard>> CardsAsync(AppDbContext db, Organization org, List<WsMember>? members = null)
        {
            var projects = await db.OrgProjects.AsNoTracking().Where(p => p.OrganizationId == org.Id)
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync();
            if (projects.Count == 0) return new();
            var tasks = await db.OrgTasks.AsNoTracking()
                .Where(t => t.OrganizationId == org.Id && t.ProjectId != null)
                .Select(t => new { t.ProjectId, t.Status, t.DueAt, t.AssigneeId, t.UpdatedAt })
                .ToListAsync();
            var today = UserTime.Now.Date;
            var byId = members?.ToDictionary(m => m.Id) ?? new Dictionary<int, WsMember>();
            return projects.Select(p =>
            {
                var mine = tasks.Where(t => t.ProjectId == p.Id).ToList();
                return new ProjectCard
                {
                    Project = p,
                    Total = mine.Count,
                    Done = mine.Count(t => t.Status == "done"),
                    Open = mine.Count(t => t.Status != "done"),
                    Overdue = mine.Count(t => t.Status != "done" && t.DueAt != null && t.DueAt.Value.Date < today),
                    NextDue = mine.Where(t => t.Status != "done" && t.DueAt != null && t.DueAt.Value.Date >= today).Select(t => t.DueAt).Min(),
                    LastActivity = mine.Count == 0 ? null : mine.Max(t => t.UpdatedAt),
                    People = mine.Where(t => t.AssigneeId != null).GroupBy(t => t.AssigneeId!.Value)
                        .OrderByDescending(g => g.Count())
                        .Select(g => byId.TryGetValue(g.Key, out var mm) ? mm : null).Where(x => x != null).Select(x => x!).ToList(),
                };
            }).ToList();
        }

        public async Task<IActionResult> Index(string? q, string? f)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();

            var members = await MembersAsync(ctx.Org);
            var cards = await CardsAsync(Db, ctx.Org, members);
            var query = (q ?? "").Trim();
            if (query.Length > 100) query = query[..100];
            var filter = f is "active" or "done" or "mine" ? f : "all";

            var total = cards.Count;
            if (query.Length > 0)
                cards = cards.Where(c => c.Project.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                                      || c.Project.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
            cards = filter switch
            {
                "active" => cards.Where(c => c.Total == 0 || c.Done < c.Total).ToList(),
                "done" => cards.Where(c => c.Total > 0 && c.Done == c.Total).ToList(),
                "mine" => cards.Where(c => c.People.Any(p => p.Id == ctx.Me.Id) || c.Project.CreatedById == ctx.Me.Id).ToList(),
                _ => cards,
            };

            return View(new ProjectsIndexModel
            {
                Projects = cards,
                Query = query,
                Filter = filter,
                TotalCount = total,
                CanManage = ctx.Can("Управлять задачами"),
                NoProjectOpen = await Db.OrgTasks.CountAsync(t => t.OrganizationId == ctx.Org.Id && t.ProjectId == null && t.Status != "done"),
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(int id, string? name, string? color, string? description)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();
            if (!ctx.Can("Управлять задачами")) return Fail("Проекты создаёт администратор или роль с правом «Управлять задачами»");
            var cleanName = (name ?? "").Trim();
            var cleanDesc = (description ?? "").Trim();
            if (cleanName.Length == 0) return Fail("Назовите проект");
            if (cleanName.Length > TasksController.MaxProjectName) return Fail($"Название проекта — не больше {TasksController.MaxProjectName} символов");
            if (cleanDesc.Length > TasksController.MaxProjectDescription) return Fail($"Описание — не больше {TasksController.MaxProjectDescription} символов");

            OrgProject? pr;
            if (id > 0)
            {
                pr = await Db.OrgProjects.FirstOrDefaultAsync(p => p.Id == id && p.OrganizationId == ctx.Org.Id);
                if (pr == null) return Fail("Проект не найден — возможно, его удалили");
            }
            else
            {
                if (await Db.OrgProjects.CountAsync(p => p.OrganizationId == ctx.Org.Id) >= TasksController.MaxProjects)
                    return Fail($"Проектов уже {TasksController.MaxProjects} — удалите ненужные");
                pr = new OrgProject { OrganizationId = ctx.Org.Id, CreatedById = ctx.Me.Id, CreatedAt = DateTime.Now };
                Db.OrgProjects.Add(pr);
            }
            pr.Name = cleanName;
            pr.Description = cleanDesc;
            pr.Color = TasksController.ProjectColors.Contains(color) ? color! : TasksController.ProjectColors[0];
            Log(ctx, id > 0 ? "PROJECT_EDIT" : "PROJECT_ADD", $"org={ctx.Org.Id} «{cleanName}»");
            await Db.SaveChangesAsync();
            return Done(id > 0 ? "Проект сохранён" : $"Проект «{cleanName}» создан — добавьте в него задачи");
        }
    }
}
