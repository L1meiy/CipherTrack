using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Models;
using CipherTrack.Services;

namespace CipherTrack.Controllers
{
    /// <summary>Собственное членство админа платформы, пока он «внутри» чужой организации.</summary>
    public sealed class PlatformHome
    {
        public string OrgCode { get; set; } = "";
        public bool IsAdmin { get; set; }
        public string Role { get; set; } = "";
        public string RolesJson { get; set; } = "[]";

        public static PlatformHome? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonSerializer.Deserialize<PlatformHome>(json); }
            catch (JsonException) { return null; }
        }

        public string ToJson() => JsonSerializer.Serialize(this);
    }

    public sealed class PlatformOrgRow
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Color { get; set; } = "";
        public string InviteCode { get; set; } = "";
        public string OwnerName { get; set; } = "";
        public string OwnerLogin { get; set; } = "";
        public int Members { get; set; }
        public int Channels { get; set; }
        public int Messages { get; set; }
        public int ActiveTokens { get; set; }
        public string JoinMode { get; set; } = "request";
        public bool IsOfficial { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public sealed class PlatformUserRow
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Login { get; set; } = "";
        public string Email { get; set; } = "";
        /// <summary>Организации, в которых состоит человек.</summary>
        public List<PlatformUserOrg> Orgs { get; set; } = new();
        /// <summary>Чужая организация, которую администратор платформы смотрит сейчас.</summary>
        public string InspectingOrg { get; set; } = "";
        public DateTime? ProUntil { get; set; }
        public bool TwoFactor { get; set; }
        public bool IsPlatformAdmin { get; set; }
        public bool IsBanned { get; set; }
        public string BanReason { get; set; } = "";
        public bool IsOnline { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    public sealed record PlatformUserOrg(int Id, string Name, bool IsAdmin, bool IsOwner);

    public sealed class PlatformLogRow
    {
        public DateTime CreatedAt { get; set; }
        public string Action { get; set; } = "";
        public string Details { get; set; } = "";
        public string UserName { get; set; } = "";
        public string UserLogin { get; set; } = "";
    }

    public sealed class PlatformDay
    {
        public DateTime Date { get; set; }
        public int Messages { get; set; }
        public int Registrations { get; set; }
    }

    public sealed class PlatformTopOrg
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Color { get; set; } = "";
        public bool IsOfficial { get; set; }
        public int Messages { get; set; }
        public int Members { get; set; }
    }

    public sealed class PlatformPageModel
    {
        public string Tab { get; set; } = "overview";
        public string Query { get; set; } = "";
        public string LogUser { get; set; } = "";
        public int MeId { get; set; }
        /// <summary>Текущий пользователь — главный администратор (логин из PlatformAdmin:Login, по умолчанию admin).</summary>
        public bool MeIsOwner { get; set; }
        public string OwnerLogin { get; set; } = "admin";
        public string MeName { get; set; } = "";
        public string InspectingOrg { get; set; } = "";
        /// <summary>Демо-организация уже создана (кнопки «Создать демо» / «Удалить демо»).</summary>
        public bool DemoExists { get; set; }

        // Обзор
        public int TotalUsers { get; set; }
        public int TotalOrgs { get; set; }
        public int TotalMessages { get; set; }
        public int Messages24h { get; set; }
        public int NewUsers7d { get; set; }
        public int OnlineNow { get; set; }
        public int BannedUsers { get; set; }
        public int OfficialOrgs { get; set; }
        public List<PlatformDay> Days { get; set; } = new();
        public List<PlatformUserRow> LatestUsers { get; set; } = new();
        public List<PlatformTopOrg> TopOrgs { get; set; } = new();

        // Разделы
        public List<PlatformOrgRow> Orgs { get; set; } = new();
        public List<PlatformUserRow> Users { get; set; } = new();
        public int UsersFound { get; set; }
        public List<PlatformNotice> Notices { get; set; } = new();
        public List<PlatformLogRow> Logs { get; set; } = new();
    }

    /// <summary>Панель администрации всей платформы. Доступна только пользователям с IsPlatformAdmin (проверка по базе на каждый запрос).</summary>
    [Authorize]
    public class PlatformController : Controller
    {
        private static readonly string[] Tabs = { "overview", "orgs", "users", "notices", "logs" };
        private static readonly string[] JoinModes = { "open", "request", "token" };
        private static readonly string[] NoticeKinds = { "info", "warn", "ok" };
        private const int MaxUsersShown = 300;

        private readonly AppDbContext _db;
        private readonly IConfiguration _config;
        private bool _meIsOwner;
        private User _me = null!;

        public PlatformController(AppDbContext db, IConfiguration config)
        {
            _db = db;
            _config = config;
        }

        public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id);
            var me = id == 0 ? null : await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (me == null || !me.IsPlatformAdmin || me.IsBanned)
            {
                // Для всех остальных панели «не существует».
                context.Result = NotFound();
                return;
            }
            _me = me;
            _meIsOwner = IsOwner(me);
            await next();
        }

        // ===================== Страница =====================

        [HttpGet]
        public async Task<IActionResult> Index(string? tab, string? q, string? user)
        {
            var model = new PlatformPageModel
            {
                Tab = Tabs.Contains(tab) ? tab! : "overview",
                Query = (q ?? "").Trim(),
                LogUser = (user ?? "").Trim(),
                MeId = _me.Id,
                MeIsOwner = _meIsOwner,
                OwnerLogin = OwnerLogin,
                MeName = _me.Name,
            };
            if (!string.IsNullOrWhiteSpace(_me.PlatformHomeJson) && !string.IsNullOrWhiteSpace(_me.OrgCode))
                model.InspectingOrg = await _db.Organizations.AsNoTracking().Where(o => o.InviteCode == _me.OrgCode).Select(o => o.Name).FirstOrDefaultAsync() ?? "";
            if (model.Tab is "overview" or "orgs")
                model.DemoExists = await _db.Users.AnyAsync(u => u.Login == DemoOrg.OwnerLogin);

            switch (model.Tab)
            {
                case "orgs": await LoadOrgsAsync(model); break;
                case "users": await LoadUsersAsync(model); break;
                case "notices": model.Notices = await _db.PlatformNotices.AsNoTracking().OrderByDescending(n => n.CreatedAt).ToListAsync(); break;
                case "logs": await LoadLogsAsync(model); break;
                default: await LoadOverviewAsync(model); break;
            }

            return View(model);
        }

        private async Task LoadOverviewAsync(PlatformPageModel m)
        {
            var now = DateTime.Now;
            m.TotalUsers = await _db.Users.CountAsync();
            m.TotalOrgs = await _db.Organizations.CountAsync();
            m.TotalMessages = await _db.ChatMessages.CountAsync();
            var since24 = now.AddHours(-24);
            m.Messages24h = await _db.ChatMessages.CountAsync(x => x.CreatedAt >= since24);
            var since7 = now.AddDays(-7);
            m.NewUsers7d = await _db.Users.CountAsync(u => u.CreatedAt >= since7);
            m.OnlineNow = PresenceTracker.OnlineCount;
            m.BannedUsers = await _db.Users.CountAsync(u => u.IsBanned);
            m.OfficialOrgs = await _db.Organizations.CountAsync(o => o.IsOfficial);

            // 14 дней: даты берём из базы, группируем в памяти (одинаково для SQLite и Postgres).
            var start = now.Date.AddDays(-13);
            var msgDates = await _db.ChatMessages.AsNoTracking().Where(x => x.CreatedAt >= start).Select(x => x.CreatedAt).ToListAsync();
            var regDates = await _db.Users.AsNoTracking().Where(u => u.CreatedAt >= start).Select(u => u.CreatedAt).ToListAsync();
            var msgByDay = msgDates.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.Count());
            var regByDay = regDates.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.Count());
            for (var i = 0; i < 14; i++)
            {
                var d = start.AddDays(i);
                m.Days.Add(new PlatformDay
                {
                    Date = d,
                    Messages = msgByDay.TryGetValue(d, out var mc) ? mc : 0,
                    Registrations = regByDay.TryGetValue(d, out var rc) ? rc : 0,
                });
            }

            m.LatestUsers = (await _db.Users.AsNoTracking().OrderByDescending(u => u.CreatedAt).Take(8)
                    .Select(u => new { u.Id, u.Name, u.Login, u.IsPlatformAdmin, u.IsBanned, u.CreatedAt }).ToListAsync())
                .Select(u => new PlatformUserRow
                {
                    Id = u.Id, Name = u.Name, Login = u.Login, IsPlatformAdmin = u.IsPlatformAdmin, IsBanned = u.IsBanned, CreatedAt = u.CreatedAt,
                    IsOnline = PresenceTracker.IsOnline(u.Id),
                }).ToList();
            await FillOrgsAsync(m.LatestUsers);

            // Самые активные организации: сообщения за 7 дней.
            var active = await _db.ChatMessages.AsNoTracking()
                .Where(x => x.CreatedAt >= since7)
                .GroupBy(x => x.Channel!.OrganizationId)
                .Select(g => new { OrgId = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .Take(6)
                .ToListAsync();
            if (active.Count > 0)
            {
                var ids = active.Select(a => a.OrgId).ToList();
                var orgs = await _db.Organizations.AsNoTracking().Where(o => ids.Contains(o.Id))
                    .Select(o => new { o.Id, o.Name, o.Color, o.IsOfficial }).ToListAsync();
                var members = await _db.OrgMembers.AsNoTracking().Where(x => ids.Contains(x.OrganizationId))
                    .GroupBy(x => x.OrganizationId).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count);
                foreach (var a in active)
                {
                    var o = orgs.FirstOrDefault(x => x.Id == a.OrgId);
                    if (o == null) continue;
                    m.TopOrgs.Add(new PlatformTopOrg
                    {
                        Id = o.Id, Name = o.Name, Color = o.Color, IsOfficial = o.IsOfficial, Messages = a.Count,
                        Members = members.GetValueOrDefault(o.Id),
                    });
                }
            }
        }

        private async Task LoadOrgsAsync(PlatformPageModel m)
        {
            var orgs = await _db.Organizations.AsNoTracking()
                .Select(o => new { o.Id, o.Name, o.Color, o.InviteCode, o.OwnerId, o.JoinMode, o.IsOfficial, o.CreatedAt, o.Description })
                .ToListAsync();
            if (m.Query.Length > 0)
            {
                var q = m.Query.ToLowerInvariant();
                orgs = orgs.Where(o => (o.Name ?? "").ToLowerInvariant().Contains(q)
                                    || (o.InviteCode ?? "").ToLowerInvariant().Contains(q)
                                    || (o.Description ?? "").ToLowerInvariant().Contains(q)).ToList();
            }

            var ownerIds = orgs.Select(o => o.OwnerId).Distinct().ToList();
            var owners = await _db.Users.AsNoTracking().Where(u => ownerIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Login }).ToDictionaryAsync(u => u.Id);
            var members = await _db.OrgMembers.AsNoTracking()
                .GroupBy(x => x.OrganizationId).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count);
            var channels = await _db.Channels.AsNoTracking().Where(c => c.Type != ChatService.DmType)
                .GroupBy(c => c.OrganizationId).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count);
            var messages = await _db.ChatMessages.AsNoTracking()
                .GroupBy(x => x.Channel!.OrganizationId).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count);
            var now = DateTime.Now;
            var tokens = await _db.OrgAccessTokens.AsNoTracking()
                .Where(t => t.UsedById == null && (t.ExpiresAt == null || t.ExpiresAt > now))
                .GroupBy(t => t.OrganizationId).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count);

            m.Orgs = orgs.Select(o => new PlatformOrgRow
            {
                Id = o.Id, Name = o.Name, Color = o.Color, InviteCode = o.InviteCode,
                OwnerName = owners.TryGetValue(o.OwnerId, out var ow) ? ow.Name : "",
                OwnerLogin = owners.TryGetValue(o.OwnerId, out var ow2) ? ow2.Login : "",
                Members = members.GetValueOrDefault(o.Id),
                Channels = channels.TryGetValue(o.Id, out var cc) ? cc : 0,
                Messages = messages.TryGetValue(o.Id, out var xc) ? xc : 0,
                ActiveTokens = tokens.TryGetValue(o.Id, out var tc) ? tc : 0,
                JoinMode = JoinModes.Contains(o.JoinMode) ? o.JoinMode : "request",
                IsOfficial = o.IsOfficial,
                CreatedAt = o.CreatedAt,
            })
            .OrderByDescending(o => o.IsOfficial).ThenByDescending(o => o.Messages).ThenBy(o => o.Name)
            .ToList();
        }

        private async Task LoadUsersAsync(PlatformPageModel m)
        {
            var users = await _db.Users.AsNoTracking()
                .Select(u => new { u.Id, u.Name, u.Login, u.Email, u.OrgCode, u.IsPlatformAdmin, u.IsBanned, u.BanReason, u.PlatformHomeJson, u.CreatedAt, u.ProUntil, u.TwoFactorEnabled })
                .ToListAsync();
            if (m.Query.Length > 0)
            {
                var q = m.Query.ToLowerInvariant();
                users = users.Where(u => (u.Name ?? "").ToLowerInvariant().Contains(q)
                                      || (u.Login ?? "").ToLowerInvariant().Contains(q)
                                      || (u.Email ?? "").ToLowerInvariant().Contains(q)).ToList();
            }
            m.UsersFound = users.Count;
            var orgNames = await OrgNamesByCodeAsync();
            m.Users = users
                .OrderByDescending(u => u.IsPlatformAdmin).ThenByDescending(u => u.CreatedAt)
                .Take(MaxUsersShown)
                .Select(u => new PlatformUserRow
                {
                    Id = u.Id, Name = u.Name, Login = u.Login, Email = u.Email,
                    InspectingOrg = string.IsNullOrWhiteSpace(u.PlatformHomeJson) ? "" : orgNames.GetValueOrDefault(u.OrgCode, ""),
                    IsPlatformAdmin = u.IsPlatformAdmin, IsBanned = u.IsBanned, BanReason = u.BanReason,
                    IsOnline = PresenceTracker.IsOnline(u.Id),
                    ProUntil = u.ProUntil,
                    TwoFactor = u.TwoFactorEnabled,
                    CreatedAt = u.CreatedAt,
                }).ToList();
            await FillOrgsAsync(m.Users);
        }

        private async Task FillOrgsAsync(List<PlatformUserRow> rows)
        {
            var ids = rows.Select(r => r.Id).ToList();
            var orgs = (await _db.OrgMembers.AsNoTracking().Where(x => ids.Contains(x.UserId)).OrderByDescending(x => x.OpenedAt)
                .Select(x => new { x.UserId, x.OrganizationId, x.Organization!.Name, x.Organization.OwnerId, x.IsAdmin }).ToListAsync()).ToLookup(x => x.UserId);
            foreach (var r in rows)
                r.Orgs = orgs[r.Id].Select(x => new PlatformUserOrg(x.OrganizationId, x.Name, x.IsAdmin, x.OwnerId == r.Id)).ToList();
        }

        private async Task LoadLogsAsync(PlatformPageModel m)
        {
            // Фильтр по тексту в памяти: регистронезависимо и для кириллицы, одинаково в SQLite и Postgres.
            var filtered = m.Query.Length > 0 || m.LogUser.Length > 0;
            var raw = await _db.Logs.AsNoTracking()
                .OrderByDescending(l => l.CreatedAt).ThenByDescending(l => l.Id)
                .Take(filtered ? 5000 : 300)
                .Select(l => new PlatformLogRow
                {
                    CreatedAt = l.CreatedAt, Action = l.Action, Details = l.Details,
                    UserName = l.User != null ? l.User.Name : "", UserLogin = l.User != null ? l.User.Login : "",
                })
                .ToListAsync();
            IEnumerable<PlatformLogRow> rows = raw;
            if (m.Query.Length > 0)
            {
                var q = m.Query.ToLowerInvariant();
                rows = rows.Where(l => (l.Action ?? "").ToLowerInvariant().Contains(q) || (l.Details ?? "").ToLowerInvariant().Contains(q));
            }
            if (m.LogUser.Length > 0)
            {
                var u = m.LogUser.ToLowerInvariant();
                rows = rows.Where(l => (l.UserLogin ?? "").ToLowerInvariant().Contains(u) || (l.UserName ?? "").ToLowerInvariant().Contains(u));
            }
            m.Logs = rows.Take(300).ToList();
        }

        private async Task<Dictionary<string, string>> OrgNamesByCodeAsync() =>
            (await _db.Organizations.AsNoTracking().Select(o => new { o.InviteCode, o.Name }).ToListAsync())
                .GroupBy(o => o.InviteCode).ToDictionary(g => g.Key, g => g.First().Name);

        // ===================== Вход в чужую организацию =====================

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> EnterOrg(int id)
        {
            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == id);
            if (org == null) return Flash("Организация не найдена", "err", "orgs");

            if (string.IsNullOrWhiteSpace(_me.PlatformHomeJson))
            {
                _me.PlatformHomeJson = new PlatformHome
                {
                    OrgCode = _me.OrgCode ?? "",
                    IsAdmin = _me.IsAdmin,
                    Role = _me.Role ?? "",
                    RolesJson = string.IsNullOrWhiteSpace(_me.RolesJson) ? "[]" : _me.RolesJson,
                }.ToJson();
            }
            _me.OrgCode = org.InviteCode;
            _me.IsAdmin = true;
            _me.Role = "";
            _me.RolesJson = "[]";
            AddLog("PLATFORM_ENTER_ORG", $"org={org.Id} name=\"{org.Name}\"");
            await _db.SaveChangesAsync();
            await AuthCookie.RefreshAsync(HttpContext, _me);
            return Redirect("/Chats/Index");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> LeaveOrg()
        {
            if (string.IsNullOrWhiteSpace(_me.PlatformHomeJson))
                return Redirect("/Platform/Index");

            var leftCode = _me.OrgCode;
            await Memberships.LeaveInspectionAsync(_db, _me, PlatformHome.Parse(_me.PlatformHomeJson));
            AddLog("PLATFORM_LEAVE_ORG", $"code=\"{leftCode}\"");
            await _db.SaveChangesAsync();
            await AuthCookie.RefreshAsync(HttpContext, _me);
            return Redirect("/Platform/Index?tab=orgs");
        }

        // ===================== Организации =====================

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SetOfficial(int id, bool official)
        {
            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == id);
            if (org == null) return Flash("Организация не найдена", "err", "orgs");
            org.IsOfficial = official;
            var note = "";
            if (!official && org.JoinMode == "token")
            {
                org.JoinMode = "request";
                note = " Вход переключён на заявки.";
            }
            AddLog(official ? "PLATFORM_ORG_OFFICIAL" : "PLATFORM_ORG_UNOFFICIAL", $"org={org.Id} name=\"{org.Name}\"");
            await _db.SaveChangesAsync();
            return Flash((official ? $"«{org.Name}» отмечена как официальная." : $"С «{org.Name}» снята отметка официальной.") + note, "ok", "orgs");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> SetJoinMode(int id, string? mode)
        {
            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == id);
            if (org == null) return Flash("Организация не найдена", "err", "orgs");
            if (mode == null || !JoinModes.Contains(mode)) return Flash("Неизвестный режим вступления", "err", "orgs");
            if (mode == "token" && !org.IsOfficial) return Flash("Вход по токенам доступен только официальным организациям", "err", "orgs");
            var old = org.JoinMode;
            org.JoinMode = mode;
            AddLog("PLATFORM_ORG_JOINMODE", $"org={org.Id} name=\"{org.Name}\" {old}->{mode}");
            await _db.SaveChangesAsync();
            return Flash($"Режим вступления в «{org.Name}»: {JoinModeLabel(mode)}", "ok", "orgs");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> GenerateTokens(int id, int count, string? note, int days)
        {
            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == id);
            if (org == null) return Flash("Организация не найдена", "err", "orgs");
            count = Math.Clamp(count, 1, 50);
            days = Math.Clamp(days, 0, 365);
            note = (note ?? "").Trim();
            if (note.Length > 100) note = note[..100];

            var codes = new List<string>();
            while (codes.Count < count)
            {
                var code = OrgTokens.NewCode();
                if (codes.Contains(code) || await _db.OrgAccessTokens.AnyAsync(t => t.Code == code)) continue;
                codes.Add(code);
            }
            var now = DateTime.Now;
            foreach (var code in codes)
            {
                _db.OrgAccessTokens.Add(new OrgAccessToken
                {
                    OrganizationId = org.Id, Code = code, Note = note, CreatedById = _me.Id, CreatedAt = now,
                    ExpiresAt = days > 0 ? now.AddDays(days) : null,
                });
            }
            AddLog("PLATFORM_TOKENS", $"org={org.Id} name=\"{org.Name}\" count={count}" + (days > 0 ? $" days={days}" : ""));
            await _db.SaveChangesAsync();

            TempData["PTokens"] = string.Join("\n", codes);
            TempData["PTokensOrg"] = org.Name;
            TempData["PTokensOfficial"] = org.IsOfficial && org.JoinMode == "token" ? "1" : "0";
            return Flash($"Создано токенов: {count}", "ok", "orgs");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteOrg(int id, string? confirmName)
        {
            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == id);
            if (org == null) return Flash("Организация не найдена", "err", "orgs");
            if ((confirmName ?? "").Trim() != org.Name.Trim())
                return Flash("Название не совпало, организация не удалена", "err", "orgs");

            var name = org.Name;
            var memberIds = await _db.OrgMembers.Where(m => m.OrganizationId == id && m.UserId != _me.Id).Select(m => m.UserId).ToListAsync();
            await using (var tx = await _db.Database.BeginTransactionAsync())
            {
                var memberCount = await OrgDeletion.DeleteAsync(_db, org);
                AddLog("PLATFORM_DELETE_ORG", $"org={id} name=\"{name}\" members={memberCount}");
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
            }

            // Если админ сам был внутри удалённой организации — обновляем его cookie.
            await AuthCookie.RefreshAsync(HttpContext, _me);
            foreach (var member in memberIds) AccountSecurity.ReconnectAfterResponse(HttpContext, member);
            return Flash($"Организация «{name}» удалена", "ok", "orgs");
        }

        // ===================== Демо-организация =====================

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateDemo()
        {
            if (await _db.Users.AnyAsync(u => u.Login.StartsWith(DemoOrg.LoginPrefix)))
                return Flash("Демо уже создано. Чтобы пересоздать, сначала удалите его.", "err", "orgs");

            Organization org;
            string password;
            try
            {
                await using var tx = await _db.Database.BeginTransactionAsync();
                (org, password) = await DemoOrg.CreateAsync(_db);
                AddLog("PLATFORM_DEMO_CREATE", $"org={org.Id} name=\"{org.Name}\"");
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch (Exception ex)
            {
                _db.ChangeTracker.Clear();
                return Flash("Не удалось создать демо: " + ex.GetBaseException().Message, "err", "orgs");
            }
            TempData["PDemoPass"] = password;
            TempData["PDemoOrg"] = org.Id.ToString();
            return Flash($"Демо-организация «{org.Name}» создана", "ok", "orgs");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteDemo()
        {
            int removed;
            await using (var tx = await _db.Database.BeginTransactionAsync())
            {
                removed = await DemoOrg.DeleteAsync(_db);
                AddLog("PLATFORM_DEMO_DELETE", $"users={removed}");
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            await AuthCookie.RefreshAsync(HttpContext, _me);
            return Flash(removed > 0 ? $"Демо удалено вместе с {removed} демо-аккаунтами" : "Демо-организации нет", removed > 0 ? "ok" : "err", "orgs");
        }

        // ===================== Главный администратор =====================

        /// <summary>Логин главного администратора платформы (PlatformAdmin:Login, по умолчанию admin).</summary>
        private string OwnerLogin
        {
            get
            {
                var login = _config["PlatformAdmin:Login"];
                return string.IsNullOrWhiteSpace(login) ? "admin" : login.Trim();
            }
        }

        private bool IsOwner(User user) => user.IsPlatformAdmin && string.Equals(user.Login, OwnerLogin, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Можно ли текущему админу платформы трогать этого пользователя. Главного админа не трогает никто,
        /// других админов платформы — только главный. null — можно, иначе текст отказа.
        /// </summary>
        private string? GuardTarget(User target)
        {
            if (target.Id == _me.Id) return null;
            if (IsOwner(target)) return "Главного администратора платформы изменить нельзя";
            if (target.IsPlatformAdmin && !_meIsOwner) return "Других администраторов платформы может менять только главный администратор";
            return null;
        }

        // ===================== Пользователи =====================

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> BanUser(int id, string? reason)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return Flash("Пользователь не найден", "err", "users");
            if (GuardTarget(user) is string deniedBanUser) return Flash(deniedBanUser, "err", "users");
            if (user.Id == _me.Id) return Flash("Нельзя заблокировать самого себя", "err", "users");
            if (user.IsPlatformAdmin) return Flash("Нельзя заблокировать администратора платформы", "err", "users");
            reason = (reason ?? "").Trim();
            if (reason.Length > 200) reason = reason[..200];
            user.IsBanned = true;
            user.BanReason = reason;
            AddLog("PLATFORM_BAN", $"user=\"{user.Login}\"" + (reason.Length > 0 ? $" reason=\"{reason}\"" : ""));
            await _db.SaveChangesAsync();
            return Flash($"{user.Login} заблокирован", "ok", "users");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> UnbanUser(int id)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return Flash("Пользователь не найден", "err", "users");
            if (GuardTarget(user) is string deniedUnbanUser) return Flash(deniedUnbanUser, "err", "users");
            user.IsBanned = false;
            user.BanReason = "";
            AddLog("PLATFORM_UNBAN", $"user=\"{user.Login}\"");
            await _db.SaveChangesAsync();
            return Flash($"{user.Login} разблокирован", "ok", "users");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetPassword(int id)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return Flash("Пользователь не найден", "err", "users");
            if (GuardTarget(user) is string deniedResetPassword) return Flash(deniedResetPassword, "err", "users");
            if (user.Id == _me.Id) return Flash("Свой пароль меняй в настройках", "err", "users");
            var temp = NewTempPassword();
            CipherTrack.Services.AccountSecurity.SetPassword(user, temp);
            AddLog("PLATFORM_RESET_PASSWORD", $"user=\"{user.Login}\"");
            await _db.SaveChangesAsync();
            CipherTrack.Services.AccountSecurity.DropConnectionsAfterResponse(HttpContext, user.Id);
            TempData["PTempPass"] = temp;
            TempData["PTempLogin"] = user.Login;
            return Back("users");
        }

        /// <summary>Сбросить двухфакторную защиту — если человек потерял телефон и резервные коды.</summary>
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetTwoFactor(int id)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return Flash("Пользователь не найден", "err", "users");
            if (GuardTarget(user) is string denied) return Flash(denied, "err", "users");
            if (user.Id == _me.Id) return Flash("Свою защиту выключай в настройках", "err", "users");
            user.TwoFactorEnabled = false;
            user.TotpSecret = "";
            user.TotpLastStep = 0;
            user.RecoveryCodesJson = "";
            AddLog("PLATFORM_RESET_2FA", $"user=\"{user.Login}\"");
            await _db.SaveChangesAsync();
            return Flash($"У {user.Login} выключена двухфакторная защита", "ok", "users");
        }

        /// <summary>Выдать или снять личный Pro (без оплаты): days &gt; 0 — продлить на столько дней, 0 — снять.</summary>
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> GrantPro(int id, int days)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return Flash("Пользователь не найден", "err", "users");
            if (GuardTarget(user) is string deniedGrantPro) return Flash(deniedGrantPro, "err", "users");
            var now = DateTime.Now;
            if (days <= 0)
            {
                user.ProUntil = null;
                user.ProAutoRenew = false;
                AddLog("PLATFORM_REVOKE_PRO", $"user=\"{user.Login}\"");
                await _db.SaveChangesAsync();
                return Flash($"Pro у {user.Login} снят", "ok", "users");
            }
            days = Math.Min(days, 3650);
            var from = user.ProUntil != null && user.ProUntil > now ? user.ProUntil.Value : now;
            user.ProUntil = from.AddDays(days);
            user.ProAutoRenew = false; // подарок не продлевается сам
            AddLog("PLATFORM_GRANT_PRO", $"user=\"{user.Login}\" days={days}");
            await _db.SaveChangesAsync();
            return Flash($"{user.Login}: Pro до {user.ProUntil:dd.MM.yyyy}", "ok", "users");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> TogglePlatformAdmin(int id)
        {
            if (!_meIsOwner) return Flash("Выдавать и снимать права платформы может только главный администратор (" + OwnerLogin + ")", "err", "users");
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return Flash("Пользователь не найден", "err", "users");
            if (user.Id == _me.Id) return Flash("Нельзя изменить свои права администратора платформы", "err", "users");
            if (IsOwner(user)) return Flash("Главного администратора платформы изменить нельзя", "err", "users");
            user.IsPlatformAdmin = !user.IsPlatformAdmin;
            if (user.IsPlatformAdmin)
            {
                user.IsBanned = false;
                user.BanReason = "";
            }
            else if (!string.IsNullOrWhiteSpace(user.PlatformHomeJson))
            {
                // Разжалованный админ не должен остаться «внутри» чужой организации с полными правами.
                await Memberships.LeaveInspectionAsync(_db, user, PlatformHome.Parse(user.PlatformHomeJson));
            }
            AddLog(user.IsPlatformAdmin ? "PLATFORM_GRANT_ADMIN" : "PLATFORM_REVOKE_ADMIN", $"user=\"{user.Login}\"");
            await _db.SaveChangesAsync();
            return Flash(user.IsPlatformAdmin ? $"{user.Login} теперь администратор платформы" : $"{user.Login} больше не администратор платформы", "ok", "users");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveFromOrg(int id, int orgId)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return Flash("Пользователь не найден", "err", "users");
            if (GuardTarget(user) is string deniedRemoveFromOrg) return Flash(deniedRemoveFromOrg, "err", "users");
            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == orgId);
            if (org == null || await Memberships.FindAsync(_db, id, orgId) == null) return Flash("Пользователь не состоит в этой организации", "err", "users");
            await Memberships.RemoveAsync(_db, user, org);
            AddLog("PLATFORM_REMOVE_FROM_ORG", $"user=\"{user.Login}\" org={org.Id} code=\"{org.InviteCode}\"");
            await _db.SaveChangesAsync();
            if (user.Id == _me.Id) await AuthCookie.RefreshAsync(HttpContext, _me);
            AccountSecurity.ReconnectAfterResponse(HttpContext, user.Id);
            return Flash($"{user.Login} исключён из «{org.Name}»", "ok", "users");
        }

        private static string NewTempPassword()
        {
            const string alphabet = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var chars = new char[12];
            for (var i = 0; i < chars.Length; i++)
                chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            return new string(chars);
        }

        // ===================== Объявления =====================

        public const int NoticeMaxText = 20000;
        public const int NoticeMaxTitle = 120;

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateNotice(string? text, string? kind, string? title)
        {
            text = (text ?? "").Trim();
            title = (title ?? "").Trim();
            if (text.Length == 0) return Flash("Текст объявления пустой", "err", "notices");
            if (text.Length > NoticeMaxText) return Flash($"Объявление длиннее {NoticeMaxText} символов", "err", "notices");
            if (title.Length > NoticeMaxTitle) return Flash($"Заголовок длиннее {NoticeMaxTitle} символов", "err", "notices");
            kind = kind != null && NoticeKinds.Contains(kind) ? kind : "info";
            var notice = new PlatformNotice { Title = title, Text = text, Kind = kind, IsActive = true };
            _db.PlatformNotices.Add(notice);
            await _db.SaveChangesAsync();
            AddLog("PLATFORM_NOTICE_CREATE", $"notice={notice.Id} kind={kind}");
            await _db.SaveChangesAsync();
            return Flash("Объявление опубликовано", "ok", "notices");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleNotice(int id)
        {
            var notice = await _db.PlatformNotices.FirstOrDefaultAsync(n => n.Id == id);
            if (notice == null) return Flash("Объявление не найдено", "err", "notices");
            notice.IsActive = !notice.IsActive;
            AddLog(notice.IsActive ? "PLATFORM_NOTICE_ON" : "PLATFORM_NOTICE_OFF", $"notice={notice.Id}");
            await _db.SaveChangesAsync();
            return Flash(notice.IsActive ? "Объявление показано" : "Объявление скрыто", "ok", "notices");
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteNotice(int id)
        {
            var notice = await _db.PlatformNotices.FirstOrDefaultAsync(n => n.Id == id);
            if (notice == null) return Flash("Объявление не найдено", "err", "notices");
            _db.PlatformNotices.Remove(notice);
            AddLog("PLATFORM_NOTICE_DELETE", $"notice={id}");
            await _db.SaveChangesAsync();
            return Flash("Объявление удалено", "ok", "notices");
        }

        // ===================== Вспомогательное =====================

        public static string JoinModeLabel(string? mode) => mode switch
        {
            "open" => "открытая",
            "token" => "по токену",
            _ => "по заявке",
        };

        private void AddLog(string action, string details) =>
            _db.Logs.Add(new Log { Action = action, Details = details, UserId = _me.Id });

        private IActionResult Flash(string text, string kind, string tab)
        {
            TempData["PFlash"] = text;
            TempData["PFlashKind"] = kind;
            return Back(tab);
        }

        /// <summary>Назад на вкладку, сохраняя строку поиска из формы.</summary>
        private IActionResult Back(string tab)
        {
            var q = Request.HasFormContentType ? Request.Form["q"].ToString().Trim() : "";
            var url = "/Platform/Index?tab=" + Uri.EscapeDataString(tab);
            if (q.Length > 0) url += "&q=" + Uri.EscapeDataString(q);
            return Redirect(url);
        }
    }
}
