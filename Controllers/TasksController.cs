using System.Security.Claims;
using System.Text.Json;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public sealed record TaskMember(int Id, string Name, string Avatar, string Initials);

    public sealed class TaskCheckItem
    {
        public string T { get; set; } = "";
        public bool D { get; set; }
    }

    public sealed class TaskCard
    {
        public OrgTask Task { get; init; } = new();
        public TaskMember? Assignee { get; init; }
        public TaskProject? Project { get; init; }
        public string CreatorName { get; init; } = "";
        public List<TaskCheckItem> Checklist { get; init; } = new();
        public bool CanEdit { get; init; }
        public bool CanMove { get; init; }
        /// <summary>overdue | today | soon | "" — для цвета срока.</summary>
        public string DueState { get; init; } = "";
        public string DueLabel { get; init; } = "";
        public int CheckDone => Checklist.Count(c => c.D);
    }

    public sealed class TaskProject
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public string Color { get; init; } = "#338ced";
        public int Total { get; set; }
        public int Done { get; set; }
        public int Overdue { get; set; }
        public int Percent => Total == 0 ? 0 : (int)Math.Round(Done * 100.0 / Total);
    }

    public class TasksIndexModel
    {
        public List<TaskProject> Projects { get; set; } = new();
        public int Project { get; set; }
        public List<TaskCard> Cards { get; set; } = new();
        public List<TaskMember> Members { get; set; } = new();
        public string Filter { get; set; } = "all";
        public int Who { get; set; }
        public string Query { get; set; } = "";
        public bool CanManage { get; set; }
        public int MeId { get; set; }
        public int MineOpen { get; set; }
        public int Overdue { get; set; }
        public int DueToday { get; set; }
        public int DoneWeek { get; set; }
        public int OpenTotal { get; set; }
        public int OpenId { get; set; }
        /// <summary>ИИ подключён на сервере и включён для организации.</summary>
        public bool AiOn { get; set; }
        public bool Filtered => Filter != "all" || Who != 0 || Query.Length > 0;
        public TaskProject? CurrentProject => Projects.FirstOrDefault(p => p.Id == Project);
    }

    /// <summary>
    /// Задачи организации: доска «К выполнению → В работе → На проверке → Готово».
    /// Видят и создают все участники. Менять задачу целиком может автор, админ и роль с правом «Управлять задачами»;
    /// исполнитель двигает её по колонкам и отмечает подзадачи.
    /// </summary>
    [Authorize]
    public class TasksController : Controller
    {
        public static readonly (string Key, string Label)[] Statuses =
        {
            ("todo", "Ожидает"), ("doing", "Выполняется"), ("review", "На проверке"), ("done", "Завершено"),
        };
        public static readonly (string Key, string Label)[] Priorities =
        {
            ("urgent", "Срочно"), ("high", "Высокий"), ("normal", "Обычный"), ("low", "Низкий"),
        };
        public const int MaxTitle = 200, MaxDescription = 4000, MaxChecklist = 30, MaxCheckText = 200, MaxOpenTasks = 500;
        private const int DoneShownDays = 30, DoneShownMax = 60;

        private readonly AppDbContext _db;
        private readonly IHubContext<ChatHub> _hub;
        private readonly ILogger<TasksController> _log;
        private readonly AiService _ai;

        public TasksController(AppDbContext db, IHubContext<ChatHub> hub, ILogger<TasksController> log, AiService ai)
        {
            _db = db; _hub = hub; _log = log; _ai = ai;
        }

        public static string StatusLabel(string s) => Statuses.FirstOrDefault(x => x.Key == s).Label ?? s;
        public static string PriorityLabel(string p) => Priorities.FirstOrDefault(x => x.Key == p).Label ?? p;

        private sealed record Ctx(User Me, Organization Org, bool CanManage);

        public async Task<IActionResult> Index(string? f, int who = 0, string? q = null, int open = 0, int p = 0)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();

            var filter = f is "mine" or "created" or "overdue" ? f : "all";
            var query = (q ?? "").Trim();
            if (query.Length > 100) query = query[..100];

            // Открыл задачу по ссылке — уведомления о ней прочитаны.
            if (open > 0)
                await _db.Notifications.Where(n => n.UserId == ctx.Me.Id && n.TaskId == open && !n.IsRead)
                    .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true));

            var members = await MembersAsync(ctx.Org);
            var byId = members.ToDictionary(m => m.Id);
            var today = UserTime.Now.Date;
            var doneSince = DateTime.Now.AddDays(-DoneShownDays);

            var open_ = await _db.OrgTasks.AsNoTracking()
                .Where(t => t.OrganizationId == ctx.Org.Id && t.Status != "done")
                .ToListAsync();
            var done = await _db.OrgTasks.AsNoTracking()
                .Where(t => t.OrganizationId == ctx.Org.Id && t.Status == "done" && (t.CompletedAt == null || t.CompletedAt >= doneSince))
                .OrderByDescending(t => t.CompletedAt).Take(DoneShownMax)
                .ToListAsync();

            // Проекты и их прогресс считаем по всем задачам, а не только по видимым на доске.
            var projects = await ProjectsAsync(ctx.Org.Id, today);
            if (p > 0 && !projects.Any(x => x.Id == p)) p = 0;
            if (p != 0)
            {
                bool InProject(OrgTask t) => p > 0 ? t.ProjectId == p : t.ProjectId == null || !projects.Any(x => x.Id == t.ProjectId);
                open_ = open_.Where(InProject).ToList();
                done = done.Where(InProject).ToList();
            }
            var weekAgo = DateTime.Now.AddDays(-7);

            var model = new TasksIndexModel
            {
                Members = members,
                Projects = projects,
                Project = p,
                Filter = filter,
                Who = who,
                Query = query,
                CanManage = ctx.CanManage,
                MeId = ctx.Me.Id,
                OpenId = open,
                AiOn = _ai.IsConfigured && ctx.Org.AiEnabled,
                OpenTotal = open_.Count,
                MineOpen = open_.Count(t => t.AssigneeId == ctx.Me.Id),
                Overdue = open_.Count(t => t.DueAt != null && t.DueAt.Value.Date < today),
                DueToday = open_.Count(t => t.DueAt != null && t.DueAt.Value.Date == today),
                DoneWeek = done.Count(t => t.CompletedAt >= weekAgo),
            };

            IEnumerable<OrgTask> all = open_.Concat(done);
            if (filter == "mine") all = all.Where(t => t.AssigneeId == ctx.Me.Id);
            else if (filter == "created") all = all.Where(t => t.CreatedById == ctx.Me.Id);
            else if (filter == "overdue") all = all.Where(t => t.Status != "done" && t.DueAt != null && t.DueAt.Value.Date < today);
            if (who > 0) all = all.Where(t => t.AssigneeId == who);
            else if (who == -1) all = all.Where(t => t.AssigneeId == null || !byId.ContainsKey(t.AssigneeId.Value));
            if (query.Length > 0)
                all = all.Where(t => t.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                                  || t.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase));

            var creators = await CreatorNamesAsync(all.Select(t => t.CreatedById).Distinct().Where(id => !byId.ContainsKey(id)).ToList());
            model.Cards = all
                .OrderBy(t => t.SortOrder).ThenByDescending(t => t.Id)
                .Select(t => BuildCard(t, ctx, byId, creators, today, projects))
                .ToList();
            return View(model);
        }

        private TaskCard BuildCard(OrgTask t, Ctx ctx, Dictionary<int, TaskMember> byId, Dictionary<int, string> creators, DateTime today, List<TaskProject> projects)
        {
            var (state, label) = DueInfo(t, today);
            var canEdit = CanEdit(ctx, t);
            return new TaskCard
            {
                Task = t,
                Assignee = t.AssigneeId != null && byId.TryGetValue(t.AssigneeId.Value, out var a) ? a : null,
                Project = t.ProjectId == null ? null : projects.FirstOrDefault(x => x.Id == t.ProjectId),
                CreatorName = byId.TryGetValue(t.CreatedById, out var c) ? c.Name : creators.GetValueOrDefault(t.CreatedById, "бывший участник"),
                Checklist = ParseChecklist(t.ChecklistJson),
                CanEdit = canEdit,
                CanMove = canEdit || t.AssigneeId == ctx.Me.Id,
                DueState = state,
                DueLabel = label,
            };
        }

        private static readonly string[] Months = { "янв", "фев", "мар", "апр", "мая", "июн", "июл", "авг", "сен", "окт", "ноя", "дек" };

        public static (string state, string label) DueInfo(OrgTask t, DateTime today)
        {
            if (t.DueAt == null) return ("", "");
            var d = t.DueAt.Value.Date;
            var text = d.Year == today.Year ? $"{d.Day} {Months[d.Month - 1]}" : $"{d.Day} {Months[d.Month - 1]} {d.Year}";
            if (t.Status == "done") return ("", text);
            var days = (d - today).Days;
            if (days < 0) return ("overdue", days == -1 ? "вчера" : text);
            if (days == 0) return ("today", "сегодня");
            if (days == 1) return ("soon", "завтра");
            return (days <= 3 ? "soon" : "", text);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(int id, string? title, string? description, int assigneeId, string? due,
                                              string? priority, string? status, string? checklist, int projectId = 0)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");

            var cleanTitle = (title ?? "").Trim();
            var cleanDesc = (description ?? "").Trim().Replace("\r\n", "\n");
            var items = ParseChecklist(checklist);
            var st = Statuses.Any(s => s.Key == status) ? status! : "todo";
            var pr = Priorities.Any(p => p.Key == priority) ? priority! : "normal";

            OrgTask? task = null;
            if (id > 0)
            {
                task = await _db.OrgTasks.FirstOrDefaultAsync(t => t.Id == id && t.OrganizationId == ctx.Org.Id);
                if (task == null) return Fail("Задача не найдена — возможно, её удалили");
                if (!Statuses.Any(s => s.Key == status)) st = task.Status;
            }

            // Исполнитель без прав на правку меняет только статус и подзадачи.
            if (task != null && !CanEdit(ctx, task))
            {
                if (task.AssigneeId != ctx.Me.Id) return Fail("Эту задачу может менять только автор или администратор");
                var oldSt = task.Status;
                ApplyStatus(task, st);
                task.ChecklistJson = MergeChecks(task.ChecklistJson, items);
                task.UpdatedAt = DateTime.Now;
                await _db.SaveChangesAsync();
                await AfterChangeAsync(ctx, task, oldSt, task.AssigneeId);
                return Done(task.Id, "Задача обновлена");
            }

            if (cleanTitle.Length == 0) return Fail("Напишите, что нужно сделать");
            if (cleanTitle.Length > MaxTitle) return Fail($"Название — не больше {MaxTitle} символов");
            if (cleanDesc.Length > MaxDescription) return Fail($"Описание — не больше {MaxDescription} символов");
            if (items.Count > MaxChecklist) return Fail($"Подзадач — не больше {MaxChecklist}");

            int? project = null;
            if (projectId > 0)
            {
                if (!await _db.OrgProjects.AnyAsync(x => x.Id == projectId && x.OrganizationId == ctx.Org.Id))
                    return Fail("Проект не найден — возможно, его удалили");
                project = projectId;
            }

            int? assignee = null;
            if (assigneeId > 0)
            {
                var ok = await _db.OrgMembers.AnyAsync(m => m.UserId == assigneeId && m.OrganizationId == ctx.Org.Id && !m.User!.IsBanned);
                if (!ok) return Fail("Исполнитель не состоит в организации");
                assignee = assigneeId;
            }

            DateTime? dueAt = null;
            if (!string.IsNullOrWhiteSpace(due))
            {
                if (!DateTime.TryParseExact(due.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var d) || d.Year < 2000 || d.Year > 2100)
                    return Fail("Не понял срок — выберите дату в календаре");
                dueAt = d.Date;
            }

            var isNew = task == null;
            var oldStatus = task?.Status ?? "";
            var oldAssignee = task?.AssigneeId;
            var oldDue = task?.DueAt;
            if (task == null)
            {
                var count = await _db.OrgTasks.CountAsync(t => t.OrganizationId == ctx.Org.Id && t.Status != "done");
                if (count >= MaxOpenTasks) return Fail($"Открытых задач уже {MaxOpenTasks} — закройте часть, прежде чем добавлять новые");
                var top = await _db.OrgTasks.Where(t => t.OrganizationId == ctx.Org.Id && t.Status == st)
                    .MinAsync(t => (double?)t.SortOrder) ?? 0;
                task = new OrgTask { OrganizationId = ctx.Org.Id, CreatedById = ctx.Me.Id, SortOrder = top - 1, CreatedAt = DateTime.Now };
                _db.OrgTasks.Add(task);
            }

            task.Title = cleanTitle;
            task.Description = cleanDesc;
            task.Priority = pr;
            task.AssigneeId = assignee;
            task.DueAt = dueAt;
            task.ProjectId = project;
            task.ChecklistJson = JsonSerializer.Serialize(items);
            task.UpdatedAt = DateTime.Now;
            ApplyStatus(task, st);
            if (isNew) task.CompletedAt = st == "done" ? DateTime.Now : null;

            await _db.SaveChangesAsync();
            if (isNew)
            {
                _db.Logs.Add(new Log { Action = "TASK_CREATE", Details = $"id={task.Id} org={ctx.Org.Id}", UserId = ctx.Me.Id });
                await _db.SaveChangesAsync();
            }
            await AfterChangeAsync(ctx, task, isNew ? "" : oldStatus, oldAssignee, isNew, !isNew && oldDue != dueAt);
            return Done(task.Id, isNew ? "Задача создана" : "Задача сохранена");
        }

        /// <summary>Перетаскивание: новая колонка и место. beforeId — задача, перед которой встать (0 — в конец).</summary>
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Move(int id, string? status, int beforeId)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");
            var task = await _db.OrgTasks.FirstOrDefaultAsync(t => t.Id == id && t.OrganizationId == ctx.Org.Id);
            if (task == null) return Fail("Задача не найдена — возможно, её удалили");
            if (!CanEdit(ctx, task) && task.AssigneeId != ctx.Me.Id) return Fail("Двигать задачу может автор, исполнитель или администратор");
            var st = Statuses.Any(s => s.Key == status) ? status! : task.Status;

            var column = await _db.OrgTasks
                .Where(t => t.OrganizationId == ctx.Org.Id && t.Status == st && t.Id != task.Id)
                .OrderBy(t => t.SortOrder).ThenByDescending(t => t.Id)
                .ToListAsync();
            var at = beforeId > 0 ? column.FindIndex(t => t.Id == beforeId) : -1;
            if (at < 0) at = column.Count;
            column.Insert(at, task);
            for (var i = 0; i < column.Count; i++) column[i].SortOrder = i;

            var oldStatus = task.Status;
            ApplyStatus(task, st);
            task.UpdatedAt = DateTime.Now;
            await _db.SaveChangesAsync();
            await AfterChangeAsync(ctx, task, oldStatus, task.AssigneeId);
            return Json(new { ok = true });
        }

        /// <summary>Отметить подзадачу.</summary>
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Check(int id, int index, bool done)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");
            var task = await _db.OrgTasks.FirstOrDefaultAsync(t => t.Id == id && t.OrganizationId == ctx.Org.Id);
            if (task == null) return Fail("Задача не найдена — возможно, её удалили");
            if (!CanEdit(ctx, task) && task.AssigneeId != ctx.Me.Id) return Fail("Отмечать подзадачи может автор, исполнитель или администратор");
            var items = ParseChecklist(task.ChecklistJson);
            if (index < 0 || index >= items.Count) return Fail("Подзадача не найдена");
            items[index].D = done;
            task.ChecklistJson = JsonSerializer.Serialize(items);
            task.UpdatedAt = DateTime.Now;
            await _db.SaveChangesAsync();
            await BoardChangedAsync(ctx);
            return Json(new { ok = true, done = items.Count(i => i.D), total = items.Count });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");
            var task = await _db.OrgTasks.FirstOrDefaultAsync(t => t.Id == id && t.OrganizationId == ctx.Org.Id);
            if (task == null) return Done(0, "Задача уже удалена");
            if (!CanEdit(ctx, task)) return Fail("Удалить задачу может только автор или администратор");
            _db.OrgTasks.Remove(task);
            await _db.Notifications.Where(n => n.TaskId == id && n.OrganizationId == ctx.Org.Id).ExecuteDeleteAsync();
            _db.Logs.Add(new Log { Action = "TASK_DELETE", Details = $"id={id} org={ctx.Org.Id}", UserId = ctx.Me.Id });
            await _db.SaveChangesAsync();
            await BoardChangedAsync(ctx);
            return Done(0, "Задача удалена");
        }

        // ---------- проекты ----------

        public static readonly string[] ProjectColors = { "#338ced", "#e76624", "#00a888", "#d28e05", "#e24d8b", "#0aac23", "#9887ef", "#eb6263" };
        public const int MaxProjects = 50, MaxProjectName = 60, MaxProjectDescription = 500;

        /// <summary>Создать или изменить проект. Только админ и роль с правом «Управлять задачами».</summary>
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ProjectSave(int id, string? name, string? color, string? description)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");
            if (!ctx.CanManage) return Fail("Проекты создаёт администратор или роль с правом «Управлять задачами»");
            var cleanName = (name ?? "").Trim();
            var cleanDesc = (description ?? "").Trim();
            if (cleanName.Length == 0) return Fail("Назовите проект");
            if (cleanName.Length > MaxProjectName) return Fail($"Название проекта — не больше {MaxProjectName} символов");
            if (cleanDesc.Length > MaxProjectDescription) return Fail($"Описание проекта — не больше {MaxProjectDescription} символов");
            var col = ProjectColors.Contains(color) ? color! : ProjectColors[0];

            OrgProject? pr;
            if (id > 0)
            {
                pr = await _db.OrgProjects.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == ctx.Org.Id);
                if (pr == null) return Fail("Проект не найден — возможно, его удалили");
            }
            else
            {
                if (await _db.OrgProjects.CountAsync(x => x.OrganizationId == ctx.Org.Id) >= MaxProjects)
                    return Fail($"Проектов уже {MaxProjects} — удалите ненужные");
                pr = new OrgProject { OrganizationId = ctx.Org.Id, CreatedById = ctx.Me.Id, CreatedAt = DateTime.Now };
                _db.OrgProjects.Add(pr);
            }
            pr.Name = cleanName;
            pr.Description = cleanDesc;
            pr.Color = col;
            await _db.SaveChangesAsync();
            if (id == 0) _db.Logs.Add(new Log { Action = "PROJECT_CREATE", Details = $"id={pr.Id} org={ctx.Org.Id}", UserId = ctx.Me.Id });
            await _db.SaveChangesAsync();
            await BoardChangedAsync(ctx);
            return Done(pr.Id, id == 0 ? "Проект создан" : "Проект сохранён");
        }

        /// <summary>Удалить проект. Задачи остаются на доске без проекта.</summary>
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ProjectDelete(int id)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Fail("Сначала вступите в организацию");
            if (!ctx.CanManage) return Fail("Удалить проект может администратор или роль с правом «Управлять задачами»");
            var pr = await _db.OrgProjects.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == ctx.Org.Id);
            if (pr == null) return Done(0, "Проект уже удалён");
            await _db.OrgTasks.Where(t => t.OrganizationId == ctx.Org.Id && t.ProjectId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ProjectId, (int?)null));
            _db.OrgProjects.Remove(pr);
            _db.Logs.Add(new Log { Action = "PROJECT_DELETE", Details = $"id={id} org={ctx.Org.Id}", UserId = ctx.Me.Id });
            await _db.SaveChangesAsync();
            await BoardChangedAsync(ctx);
            return Done(0, "Проект удалён, его задачи остались на доске");
        }

        private async Task<List<TaskProject>> ProjectsAsync(int orgId, DateTime today)
        {
            var list = await _db.OrgProjects.AsNoTracking().Where(x => x.OrganizationId == orgId)
                .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
                .Select(x => new TaskProject { Id = x.Id, Name = x.Name, Description = x.Description, Color = x.Color })
                .ToListAsync();
            if (list.Count == 0) return list;
            var stats = await _db.OrgTasks.AsNoTracking()
                .Where(t => t.OrganizationId == orgId && t.ProjectId != null)
                .Select(t => new { t.ProjectId, t.Status, t.DueAt })
                .ToListAsync();
            foreach (var pr in list)
            {
                var mine = stats.Where(s => s.ProjectId == pr.Id).ToList();
                pr.Total = mine.Count;
                pr.Done = mine.Count(s => s.Status == "done");
                pr.Overdue = mine.Count(s => s.Status != "done" && s.DueAt != null && s.DueAt.Value.Date < today);
            }
            return list;
        }

        // ---------- помощники ----------

        private static void ApplyStatus(OrgTask task, string status)
        {
            if (task.Status == status) return;
            if (status == "done") task.CompletedAt = DateTime.Now;
            else if (task.Status == "done") task.CompletedAt = null;
            task.Status = status;
        }

        /// <summary>Исполнитель без прав правки может только ставить и снимать галочки — тексты подзадач остаются прежними.</summary>
        private static string MergeChecks(string currentJson, List<TaskCheckItem> sent)
        {
            var current = ParseChecklist(currentJson);
            for (var i = 0; i < current.Count && i < sent.Count; i++)
                if (current[i].T == sent[i].T) current[i].D = sent[i].D;
            return JsonSerializer.Serialize(current);
        }

        public static List<TaskCheckItem> ParseChecklist(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try
            {
                var list = JsonSerializer.Deserialize<List<TaskCheckItem>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
                return list
                    .Select(i => new TaskCheckItem { T = (i.T ?? "").Trim(), D = i.D })
                    .Where(i => i.T.Length > 0)
                    .Select(i => { if (i.T.Length > MaxCheckText) i.T = i.T[..MaxCheckText]; return i; })
                    .Take(MaxChecklist + 1)
                    .ToList();
            }
            catch (JsonException) { return new(); }
        }

        private static bool CanEdit(Ctx ctx, OrgTask t) => ctx.CanManage || t.CreatedById == ctx.Me.Id;

        /// <summary>Уведомления: новому исполнителю, автору — когда задачу сдали на проверку или выполнили. Всем — обновить доску.</summary>
        private async Task AfterChangeAsync(Ctx ctx, OrgTask task, string oldStatus, int? oldAssignee, bool isNew = false, bool dueChanged = false)
        {
            try
            {
                // Задача сдана, перенесена или передана другому — прежнее напоминание о сроке уже неверно.
                if (!isNew && (task.Status == "done" || dueChanged || oldAssignee != task.AssigneeId))
                    await _db.Notifications.Where(n => n.TaskId == task.Id && n.Kind == "due").ExecuteDeleteAsync();
                var url = $"/Tasks/Index?open={task.Id}";
                var who = string.IsNullOrWhiteSpace(ctx.Me.Name) ? ctx.Me.Login : ctx.Me.Name;
                if (task.AssigneeId is int a && a != ctx.Me.Id && (isNew || a != oldAssignee))
                {
                    var due = task.DueAt != null ? $" · срок {task.DueAt.Value:dd.MM}" : "";
                    await NotifyAsync(ctx, a, task.Id, "Вам назначена задача", $"{who}: {task.Title}{due}", url);
                }
                if (!isNew && oldStatus != task.Status && task.CreatedById != ctx.Me.Id && task.Status is "review" or "done")
                {
                    var title = task.Status == "done" ? "Задача выполнена" : "Задача ждёт проверки";
                    await NotifyAsync(ctx, task.CreatedById, task.Id, title, $"{who}: {task.Title}", url);
                }
                await BoardChangedAsync(ctx);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Не удалось разослать уведомление о задаче {TaskId}", task.Id);
            }
        }

        /// <summary>Запись в колокольчик (останется, если человек не в сети) и всплывающее уведомление.</summary>
        private async Task NotifyAsync(Ctx ctx, int userId, int taskId, string title, string text, string url)
        {
            _db.Notifications.Add(new Notification
            {
                UserId = userId, OrganizationId = ctx.Org.Id, Kind = "task", TaskId = taskId, Title = title, Text = text, Url = url
            });
            await _db.SaveChangesAsync();
            var user = _hub.Clients.Group(ChatHub.UserGroup(userId));
            await user.SendAsync("task", new { title, text, url, orgId = ctx.Org.Id, org = ctx.Org.Name });
            await user.SendAsync("bell");
        }

        private async Task BoardChangedAsync(Ctx ctx)
        {
            try { await _hub.Clients.Group(ChatHub.OrgGroup(ctx.Org.Id)).SendAsync("taskBoard", new { by = ctx.Me.Id, orgId = ctx.Org.Id }); }
            catch (Exception ex) { _log.LogWarning(ex, "Не удалось обновить доску задач"); }
        }

        private async Task<List<TaskMember>> MembersAsync(Organization org)
        {
            var users = await _db.Members(org.Id)
                .Where(u => !u.IsBanned)
                .Select(u => new { u.Id, u.Name, u.Login, u.AvatarUrl })
                .ToListAsync();
            return users
                .Select(u =>
                {
                    var name = string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name.Trim();
                    return new TaskMember(u.Id, name, u.AvatarUrl ?? "", Initials(name));
                })
                .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private async Task<Dictionary<int, string>> CreatorNamesAsync(List<int> ids)
        {
            if (ids.Count == 0) return new();
            var rows = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.Name, u.Login }).ToListAsync();
            return rows.ToDictionary(r => r.Id, r => string.IsNullOrWhiteSpace(r.Name) ? r.Login : r.Name);
        }

        public static string Initials(string name)
        {
            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "?";
            var s = parts.Length == 1 ? parts[0][..Math.Min(2, parts[0].Length)] : $"{parts[0][0]}{parts[1][0]}";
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
            return new Ctx(me, org, me.IsAdmin || org.OwnerId == me.Id || OrgMembership.Has(perms, "Управлять задачами"));
        }

        private bool IsFetch => Request.Headers["X-Requested-With"] == "fetch";

        private IActionResult NoOrg()
        {
            TempData["OrgsErr"] = "Задачи живут внутри организации — сначала вступите в неё или создайте свою.";
            return Redirect("/Orgs/Index");
        }

        private IActionResult Fail(string message)
        {
            if (IsFetch) return Json(new { ok = false, error = message });
            TempData["TasksErr"] = message;
            return Redirect("/Tasks/Index");
        }

        private IActionResult Done(int id, string message)
        {
            if (IsFetch) return Json(new { ok = true, id, message });
            TempData["TasksOk"] = message;
            return Redirect("/Tasks/Index");
        }
    }
}
