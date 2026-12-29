using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    /// <summary>Что человек может делать с таблицей. Manage — переименовать, открыть или закрыть команде, удалить.</summary>
    public sealed record SheetRights(bool View, bool Edit, bool Manage)
    {
        public static SheetRights Of(OrgSheet sheet, ChatAccess access) =>
            Of(sheet, access.User.Id, access.IsAdmin || access.Org.OwnerId == access.User.Id, p => access.Can(p));

        public static SheetRights Of(OrgSheet sheet, int userId, bool isAdmin, Func<string, bool> can)
        {
            var mine = sheet.CreatedById == userId;
            if (sheet.Access == "private") return mine || isAdmin ? new(true, true, true) : new(false, false, false);
            var manage = mine || isAdmin || can(OrgMembership.ManageSheets);
            return new(true, manage || (sheet.Access == "edit" && can("Писать в каналах")), manage);
        }
    }

    public sealed class SheetRow
    {
        public required OrgSheet Sheet { get; init; }
        public required SheetRights Rights { get; init; }
        public string Author { get; init; } = "";
        public string Editor { get; init; } = "";
        public List<string> Now { get; init; } = new();
    }

    public sealed class TablesIndexModel
    {
        public List<SheetRow> Sheets { get; init; } = new();
        public string Query { get; init; } = "";
        public int Total { get; init; }
        public bool CanCreate { get; init; }
    }

    public sealed class SheetOpenModel
    {
        public required OrgSheet Sheet { get; init; }
        public required SheetRights Rights { get; init; }
        public string DataJson { get; init; } = "";
    }

    /// <summary>
    /// «Таблицы»: свои таблицы организации с формулами, которые команда правит вместе. Формулы и вид ячеек — дело браузера
    /// (wwwroot/js/formula.js и sheet.js), сервер проверяет права, хранит ячейки и рассылает изменения.
    /// </summary>
    public class TablesController : WorkspaceBase
    {
        public static readonly IReadOnlyDictionary<string, string> AccessLabels = new Dictionary<string, string>
        {
            ["edit"] = "Меняет вся команда", ["view"] = "Команда только смотрит", ["private"] = "Только я и администраторы",
        };

        private const int MaxBody = 12 * 1024 * 1024;
        /// <summary>Крупную вставку коллеги перечитывают сами: так дешевле, чем рассылать её каждому.</summary>
        private const int MaxBroadcastCells = 3000;
        /// <summary>Кириллица остаётся буквами, а &lt; и &amp; экранируются — этот JSON можно вставить в страницу.</summary>
        private static readonly JsonSerializerOptions PageJson = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

        private readonly ChatService _access;
        private readonly SheetRooms _rooms;
        private readonly IHubContext<ChatHub> _hub;

        public TablesController(AppDbContext db, ChatService access, SheetRooms rooms, IHubContext<ChatHub> hub) : base(db)
        {
            _access = access;
            _rooms = rooms;
            _hub = hub;
        }

        protected override string Area => "Tables";
        protected override string HomeUrl => "/Tables/Index";

        private static bool CanCreate(WsCtx ctx) => ctx.Can("Писать в каналах") || ctx.Can(OrgMembership.ManageSheets);
        private static SheetRights Rights(WsCtx ctx, OrgSheet sheet) => SheetRights.Of(sheet, ctx.Me.Id, ctx.IsAdmin, ctx.Can);
        private bool WantsJson => Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);

        public async Task<IActionResult> Index(string? q)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();

            var query = (q ?? "").Trim();
            if (query.Length > SheetStore.MaxName) query = query[..SheetStore.MaxName];
            var all = (await Db.OrgSheets.AsNoTracking().Where(s => s.OrganizationId == ctx.Org.Id)
                .Select(s => new OrgSheet
                {
                    Id = s.Id, Name = s.Name, Access = s.Access, Cells = s.Cells, CreatedById = s.CreatedById, UpdatedById = s.UpdatedById,
                    CreatedAt = s.CreatedAt, UpdatedAt = s.UpdatedAt,
                }).ToListAsync())
                .Where(s => Rights(ctx, s).View).ToList();
            var people = all.SelectMany(s => new[] { s.CreatedById, s.UpdatedById }).Distinct().ToList();
            var names = await Db.Users.AsNoTracking().Where(u => people.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name);
            string Name(int id) => names.TryGetValue(id, out var n) ? n : "Бывший участник";

            return View(new TablesIndexModel
            {
                Sheets = all.Where(s => query.Length == 0 || s.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    .OrderByDescending(s => s.UpdatedAt).Select(s => new SheetRow
                    {
                        Sheet = s, Rights = Rights(ctx, s), Author = Name(s.CreatedById), Editor = Name(s.UpdatedById),
                        Now = _rooms.Seats(s.Id).Where(p => p.UserId != ctx.Me.Id).Select(p => p.Name).Distinct().ToList(),
                    }).ToList(),
                Query = query,
                Total = all.Count,
                CanCreate = CanCreate(ctx),
            });
        }

        public async Task<IActionResult> Open(int id)
        {
            var ctx = await ContextAsync();
            var sheet = await Db.OrgSheets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id);
            if (sheet != null && ctx?.Org.Id != sheet.OrganizationId && UserId is int me
                && await Db.OrgMembers.AnyAsync(m => m.UserId == me && m.OrganizationId == sheet.OrganizationId))
                return Redirect(OrgSwitch.Link(sheet.OrganizationId, $"/Tables/Open/{id}")); // таблица другой моей организации
            if (ctx == null) return NoOrg();
            var rights = sheet == null || sheet.OrganizationId != ctx.Org.Id ? null : Rights(ctx, sheet);
            if (sheet == null || rights is not { View: true }) return Fail("Таблицу удалили или закрыли к ней доступ");
            return View(new SheetOpenModel { Sheet = sheet, Rights = rights, DataJson = JsonSerializer.Serialize(await ContentAsync(sheet, rights), PageJson) });
        }

        /// <summary>Таблица целиком — когда страница пропустила чьи-то изменения.</summary>
        [HttpGet]
        public async Task<IActionResult> Data(int id)
        {
            var (ctx, sheet) = await FindAsync(id);
            return ctx == null || sheet == null ? Gone() : new JsonResult(await ContentAsync(sheet, Rights(ctx, sheet)), PageJson);
        }

        /// <summary>
        /// Изменения из редактора: {tab, ops:[…], cells:[[строка, столбец, значение, оформление]…]}.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(MaxBody)]
        public async Task<IActionResult> Save(int id)
        {
            var (ctx, sheet) = await FindAsync(id);
            if (ctx == null || sheet == null) return Gone();
            if (!Rights(ctx, sheet).Edit) return Refuse("Эту таблицу вы можете только смотреть", StatusCodes.Status403Forbidden);
            var me = ctx.Me.Id;

            JsonElement ops;
            List<SheetCellEdit> cells;
            string tab;
            try
            {
                using var body = await JsonDocument.ParseAsync(Request.Body, cancellationToken: HttpContext.RequestAborted);
                ops = body.RootElement.GetProperty("ops").Clone();
                cells = SheetStore.ReadCells(body.RootElement.GetProperty("cells"));
                tab = body.RootElement.GetProperty("tab").GetString() ?? "";
                if (ops.ValueKind != JsonValueKind.Array || tab.Length > 40) throw new FormatException();
            }
            catch (SheetLimitException ex) { return Refuse(ex.Message); }
            catch (Exception ex) when (IsMalformed(ex)) { return Refuse("Не удалось прочитать изменения"); }

            SheetSaved saved;
            try { saved = await SheetStore.SaveAsync(Db, id, me, ops, cells); }
            catch (Exception ex) when (IsMalformed(ex)) { return Refuse("Не удалось прочитать изменения"); }
            if (saved.Error != null) return Refuse(saved.Error);

            var big = cells.Count > MaxBroadcastCells;
            await _hub.Clients.Group(ChatHub.SheetGroup(id)).SendAsync("sheet", new
            {
                id, rev = saved.Rev, sum = saved.Checksum, tab, by = me, big,
                ops = big ? (object)Array.Empty<int>() : ops,
                cells = big ? new() : cells.Select(c => new object[] { c.Row, c.Col, c.Value, c.Style }).ToList(),
            });
            return Json(new { ok = true, rev = saved.Rev, sum = saved.Checksum });
        }

        private static bool IsMalformed(Exception ex) =>
            ex is JsonException or FormatException or KeyNotFoundException or InvalidOperationException { Source: "System.Text.Json" } or IndexOutOfRangeException;

        /// <summary>Новая таблица: {name, access, rows, cols:[ширины], fr, fc, cells:[…]}. Содержимое шаблона или файла собирает браузер.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(MaxBody)]
        public async Task<IActionResult> Create()
        {
            var ctx = await ContextAsync();
            if (ctx == null) return Refuse("Сначала вступите в организацию");
            if (!CanCreate(ctx)) return Refuse("Создавать таблицы может роль с правом «Писать в каналах»", StatusCodes.Status403Forbidden);

            string name, access;
            SheetLayout layout;
            List<SheetCellEdit> cells;
            try
            {
                using var body = await JsonDocument.ParseAsync(Request.Body, cancellationToken: HttpContext.RequestAborted);
                var root = body.RootElement;
                name = SheetStore.CleanName(root.GetProperty("name").GetString());
                access = root.GetProperty("access").GetString() ?? "";
                layout = SheetLayout.New(root.GetProperty("rows").GetInt32(), root.GetProperty("cols").EnumerateArray().Select(w => w.GetInt32()).ToList(),
                    root.GetProperty("fr").GetInt32(), root.GetProperty("fc").GetInt32());
                cells = SheetStore.ReadCells(root.GetProperty("cells"));
            }
            catch (SheetLimitException ex) { return Refuse(ex.Message); }
            catch (Exception ex) when (IsMalformed(ex)) { return Refuse("Не удалось прочитать таблицу"); }
            if (name.Length == 0) return Refuse("Введите название таблицы");
            if (!AccessLabels.ContainsKey(access)) access = "edit";

            var (id, error) = await SheetStore.CreateAsync(Db, ctx.Org.Id, ctx.Me.Id, name, access, layout, cells);
            if (error != null) return Refuse(error);
            Log(ctx, "SHEET_CREATE", $"org={ctx.Org.Id} «{name}»");
            await Db.SaveChangesAsync();
            return Json(new { ok = true, url = $"/Tables/Open/{id}" });
        }

        /// <summary>Название и доступ. Что не прислали — остаётся как было.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Update(int id, string? name, string? access)
        {
            var (ctx, sheet) = await FindAsync(id, change: true);
            if (ctx == null || sheet == null) return Answer("Таблицу удалили или закрыли к ней доступ", false);
            if (!Rights(ctx, sheet).Manage) return Answer("Менять название и доступ может автор таблицы, администратор или роль с правом «Управлять таблицами»", false);

            if (name != null)
            {
                var clean = SheetStore.CleanName(name);
                if (clean.Length == 0) return Answer("Введите название таблицы", false);
                sheet.Name = clean;
            }
            if (access != null && access != sheet.Access)
            {
                if (!AccessLabels.ContainsKey(access)) return Answer("Выберите доступ из списка", false);
                // «Только я» — это автор и администраторы. Человек с правом «Управлять таблицами» закрыл бы её от самого себя.
                if (access == "private" && sheet.CreatedById != ctx.Me.Id && !ctx.IsAdmin) return Answer("Закрыть таблицу от команды может её автор или администратор", false);
                sheet.Access = access;
                Log(ctx, "SHEET_ACCESS", $"org={ctx.Org.Id} «{sheet.Name}»: {AccessLabels[access]}");
            }
            await Db.SaveChangesAsync();
            await AnnounceAsync(sheet);
            return Answer("Сохранено", true);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Copy(int id)
        {
            var (ctx, sheet) = await FindAsync(id);
            if (ctx == null || sheet == null) return Fail("Таблицу удалили или закрыли к ней доступ");
            if (!CanCreate(ctx)) return Fail("Создавать таблицы может роль с правом «Писать в каналах»");
            var name = SheetStore.Cut(sheet.Name, SheetStore.MaxName - 8);
            var cells = await Db.OrgSheetCells.AsNoTracking().Where(c => c.SheetId == id).Select(c => new SheetCellEdit(c.RowId, c.ColId, c.Value, c.Style)).ToListAsync();
            var (copy, error) = await SheetStore.CreateAsync(Db, ctx.Org.Id, ctx.Me.Id, name + " — копия", sheet.Access, SheetLayout.Parse(sheet.LayoutJson), cells);
            if (error != null) return Fail(error);
            Log(ctx, "SHEET_CREATE", $"org={ctx.Org.Id} «{name} — копия»");
            await Db.SaveChangesAsync();
            return Redirect($"/Tables/Open/{copy}");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var (ctx, sheet) = await FindAsync(id);
            if (ctx == null || sheet == null) return Fail("Таблицу уже удалили");
            if (!Rights(ctx, sheet).Manage) return Fail("Удалить таблицу может её автор, администратор или роль с правом «Управлять таблицами»");
            await SheetStore.DeleteAsync(Db, id);
            Log(ctx, "SHEET_DELETE", $"org={ctx.Org.Id} «{sheet.Name}»");
            await Db.SaveChangesAsync();
            await _hub.Clients.Group(ChatHub.SheetGroup(id)).SendAsync("sheetGone", new { id, text = "Таблицу удалили" });
            return Done($"Таблица «{sheet.Name}» удалена");
        }

        private int? UserId => int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null;

        /// <summary>
        /// Таблица, которую человек видит, и его права в её организации — какую бы он ни открыл в соседней вкладке:
        /// начатая таблица там и продолжает работать.
        /// </summary>
        private async Task<(WsCtx? Ctx, OrgSheet? Sheet)> FindAsync(int id, bool change = false)
        {
            if (UserId is not int me) return (null, null);
            var sheet = await (change ? Db.OrgSheets : Db.OrgSheets.AsNoTracking()).FirstOrDefaultAsync(s => s.Id == id);
            var access = sheet == null ? null : await _access.OrgAccessAsync(me, sheet.OrganizationId);
            if (sheet == null || access == null) return (null, null);
            var ctx = new WsCtx { Me = access.User, Org = access.Org, Perms = access.Permissions, IsAdmin = access.IsAdmin || access.Org.OwnerId == me };
            return Rights(ctx, sheet).View ? (ctx, sheet) : (null, null);
        }

        private async Task<object> ContentAsync(OrgSheet sheet, SheetRights rights)
        {
            // Правку, сохранённую между двумя чтениями, страница увидит дважды — это безвредно, а пропустить её нельзя.
            var cells = await Db.OrgSheetCells.AsNoTracking().Where(c => c.SheetId == sheet.Id)
                .Select(c => new { c.RowId, c.ColId, c.Value, c.Style }).ToListAsync();
            var layout = SheetLayout.Parse(sheet.LayoutJson);
            return new
            {
                ok = true, id = sheet.Id, name = sheet.Name, access = sheet.Access, rev = sheet.Rev, sum = layout.Checksum(),
                can = new { edit = rights.Edit, manage = rights.Manage },
                layout = new { rows = layout.Rows, cols = layout.Cols.Select(c => new[] { c.Id, c.Width }), fr = layout.FrozenRows, fc = layout.FrozenCols },
                cells = cells.Select(c => new object[] { c.RowId, c.ColId, c.Value, c.Style }),
            };
        }

        /// <summary>Открытые редакторы узнают новое название и доступ; у кого доступа больше нет — закрываются.</summary>
        private async Task AnnounceAsync(OrgSheet sheet)
        {
            foreach (var person in _rooms.Seats(sheet.Id).GroupBy(s => s.UserId))
            {
                var access = await _access.OrgAccessAsync(person.Key, sheet.OrganizationId);
                var rights = access == null ? null : SheetRights.Of(sheet, access);
                var windows = person.Select(s => s.ConnId).ToList();
                if (rights is { View: true })
                {
                    await _hub.Clients.Clients(windows).SendAsync("sheetMeta", new { id = sheet.Id, name = sheet.Name, access = sheet.Access, can = new { edit = rights.Edit, manage = rights.Manage } });
                    continue;
                }
                foreach (var window in windows)
                {
                    _rooms.Leave(window);
                    await _hub.Groups.RemoveFromGroupAsync(window, ChatHub.SheetGroup(sheet.Id));
                }
                await _hub.Clients.Clients(windows).SendAsync("sheetGone", new { id = sheet.Id, text = "Доступ к таблице закрыли" });
            }
            await _hub.Clients.Group(ChatHub.SheetGroup(sheet.Id)).SendAsync("sheetPeople", new { id = sheet.Id, people = _rooms.People(sheet.Id) });
        }

        private IActionResult Answer(string message, bool ok) =>
            WantsJson ? ok ? Json(new { ok, message }) : Refuse(message) : ok ? Done(message) : Fail(message);

        private JsonResult Refuse(string error, int status = StatusCodes.Status400BadRequest) => new(new { ok = false, error }) { StatusCode = status };
        private JsonResult Gone() => Refuse("Таблицу удалили или закрыли к ней доступ", StatusCodes.Status404NotFound);
    }
}
