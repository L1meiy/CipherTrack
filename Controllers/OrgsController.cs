using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;

namespace CipherTrack.Controllers
{
    /// <summary>Правила вступления в организацию, общие для каталога, настроек и регистрации.</summary>
    public static class OrgJoinRules
    {
        public const int MaxDescription = 300;
        public const int MaxRequestMessage = 300;
        public const int MaxTokenNote = 100;
        public const int MaxTokensPerBatch = 50;

        public static readonly string[] Modes = { "open", "request", "token" };

        /// <summary>Режим вступления из базы, приведённый к допустимому значению.</summary>
        public static string ModeOf(Organization org)
        {
            var mode = (org.JoinMode ?? "").Trim().ToLowerInvariant();
            if (mode == "token" && !org.IsOfficial) return "request";
            return Modes.Contains(mode) ? mode : "request";
        }

        /// <summary>Ошибка, если по коду приглашения в эту организацию войти нельзя; иначе null.</summary>
        public static string? InviteCodeError(Organization org) =>
            ModeOf(org) == "token"
                ? $"В «{org.Name}» вступают только по одноразовому токену доступа, который выдаёт сама организация. Код приглашения здесь не действует."
                : null;
    }

    /// <summary>Организация, в которой состоит человек, — для списка «Мои организации» и переключателя в меню.</summary>
    public sealed record MyOrg(int Id, string Name, string Color, string Role, bool IsOwner, bool Open, int Members);

    public class OrgCatalogItem
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Color { get; set; } = "#3b82f6";
        public string JoinMode { get; set; } = "request";
        public bool IsOfficial { get; set; }
        /// <summary>Платный тариф: free | pro | official. Платные организации выше в каталоге.</summary>
        public string Plan { get; set; } = "free";
        public int Members { get; set; }
        public DateTime CreatedAt { get; set; }
        public int? PendingRequestId { get; set; }
        /// <summary>Человек уже состоит в этой организации.</summary>
        public bool Mine { get; set; }
    }

    public class OrgsIndexModel
    {
        public List<OrgCatalogItem> Items { get; set; } = new();
        public string Query { get; set; } = "";
        public string Filter { get; set; } = "all";
        /// <summary>Организации, в которых человек состоит; открытая сейчас — первая.</summary>
        public List<MyOrg> My { get; set; } = new();
        /// <summary>Открытая сейчас организация: её название и id.</summary>
        public int? MyOrgId { get; set; }
        public string MyOrgName { get; set; } = "";
        public bool CanCreate { get; set; }
        public bool IsBanned { get; set; }
        public bool Inspecting { get; set; }
        public int TotalAll { get; set; }
        public int TotalOpen { get; set; }
        public int TotalRequest { get; set; }
        public int TotalOfficial { get; set; }
    }

    public class OrgRequestRow
    {
        public int Id { get; set; }
        public string UserName { get; set; } = "";
        public string UserLogin { get; set; } = "";
        public string Message { get; set; } = "";
        public DateTime CreatedAt { get; set; }
    }

    public class OrgTokenRow
    {
        public int Id { get; set; }
        public string Code { get; set; } = "";
        public string Note { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public DateTime? UsedAt { get; set; }
        public string UsedBy { get; set; } = "";
        /// <summary>free | used | expired</summary>
        public string State { get; set; } = "free";
    }

    public class OrgsManageModel
    {
        public Organization? Org { get; set; }
        public int Members { get; set; }
        public Dictionary<string, int> Images { get; set; } = new();
        public bool CanSettings { get; set; }
        public bool AiPlan { get; set; }
        public bool CanRequests { get; set; }
        public bool CanTokens { get; set; }
        public string JoinMode { get; set; } = "request";
        public List<OrgRequestRow> Requests { get; set; } = new();
        public List<OrgTokenRow> Tokens { get; set; } = new();
        public string TokenFilter { get; set; } = "all";
        public int TokensFree { get; set; }
        public int TokensUsed { get; set; }
        public int TokensExpired { get; set; }
        public List<string> NewCodes { get; set; } = new();
    }

    [Authorize]
    public partial class OrgsController : Controller
    {
        private readonly AppDbContext _db;

        public OrgsController(AppDbContext db)
        {
            _db = db;
        }

        // ===================== Каталог =====================

        public async Task<IActionResult> Index(string? q, string? f)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var filter = f is "open" or "request" or "official" ? f : "all";
            var query = (q ?? "").Trim();
            if (query.Length > 100) query = query[..100];

            var orgs = await _db.Organizations.AsNoTracking()
                .Select(o => new { o.Id, o.Name, o.Description, o.Color, o.JoinMode, o.IsOfficial, o.CreatedAt, o.InviteCode, o.Plan, o.OwnerId })
                .ToListAsync();

            var members = await _db.OrgMembers.AsNoTracking()
                .GroupBy(m => m.OrganizationId)
                .Select(g => new { Id = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Id, g => g.Count);
            var my = await MyOrgsAsync(user);

            var myPending = await _db.OrgJoinRequests.AsNoTracking()
                .Where(r => r.UserId == user.Id && r.Status == "pending")
                .Select(r => new { r.Id, r.OrganizationId })
                .ToListAsync();
            var pendingByOrg = myPending.GroupBy(r => r.OrganizationId).ToDictionary(g => g.Key, g => g.First().Id);

            var myOrg = string.IsNullOrWhiteSpace(user.OrgCode) ? null : orgs.FirstOrDefault(o => o.InviteCode == user.OrgCode);

            var all = orgs.Select(o =>
            {
                var tmp = new Organization { Name = o.Name, JoinMode = o.JoinMode, IsOfficial = o.IsOfficial };
                return new OrgCatalogItem
                {
                    Id = o.Id,
                    Name = o.Name,
                    Description = o.Description ?? "",
                    Color = Regex.IsMatch(o.Color ?? "", "^#[0-9a-fA-F]{6}$") ? o.Color! : "#3b82f6",
                    JoinMode = OrgJoinRules.ModeOf(tmp),
                    IsOfficial = o.IsOfficial,
                    Plan = o.Plan ?? "free",
                    Members = members.GetValueOrDefault(o.Id),
                    Mine = my.Any(m => m.Id == o.Id),
                    CreatedAt = o.CreatedAt,
                    PendingRequestId = pendingByOrg.TryGetValue(o.Id, out var rid) ? rid : null,
                };
            }).ToList();

            var model = new OrgsIndexModel
            {
                Query = query,
                Filter = filter!,
                My = my,
                MyOrgId = myOrg?.Id,
                MyOrgName = myOrg?.Name ?? "",
                CanCreate = my.Count(m => m.IsOwner) < Memberships.MaxOwned,
                IsBanned = user.IsBanned,
                Inspecting = !string.IsNullOrWhiteSpace(user.PlatformHomeJson),
                TotalAll = all.Count,
                TotalOpen = all.Count(i => i.JoinMode == "open"),
                TotalRequest = all.Count(i => i.JoinMode == "request"),
                TotalOfficial = all.Count(i => i.IsOfficial),
            };

            IEnumerable<OrgCatalogItem> list = all;
            if (query.Length > 0)
                list = list.Where(i => i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase));
            list = filter switch
            {
                "open" => list.Where(i => i.JoinMode == "open"),
                "request" => list.Where(i => i.JoinMode == "request"),
                "official" => list.Where(i => i.IsOfficial),
                _ => list,
            };
            model.Items = list
                .OrderByDescending(i => i.Plan != "free")
                .ThenByDescending(i => i.Members)
                .ThenByDescending(i => i.IsOfficial)
                .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Join(int id)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == id);
            if (org == null) return Fail("Организация не найдена");

            var block = await JoinBlockReasonAsync(user, org.Id);
            if (block != null) return Fail(block);

            var mode = OrgJoinRules.ModeOf(org);
            if (mode == "request") return Fail("В эту организацию вступают по заявке — отправь её из каталога");
            if (mode == "token") return Fail("В эту организацию вступают только по токену доступа, который выдаёт сама организация");

            return await CompleteJoinAsync(user, org);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Apply(int id, string? message)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == id);
            if (org == null) return Fail("Организация не найдена");

            var block = await JoinBlockReasonAsync(user, org.Id);
            if (block != null) return Fail(block);

            var mode = OrgJoinRules.ModeOf(org);
            if (mode == "open") return await CompleteJoinAsync(user, org);
            if (mode == "token") return Fail("В эту организацию вступают только по токену доступа, который выдаёт сама организация");

            message = (message ?? "").Trim();
            if (message.Length > OrgJoinRules.MaxRequestMessage)
                return Fail($"Сообщение длиннее {OrgJoinRules.MaxRequestMessage} символов");

            if (await _db.OrgJoinRequests.AnyAsync(r => r.UserId == user.Id && r.OrganizationId == org.Id && r.Status == "pending"))
                return Fail("Заявка в эту организацию уже отправлена");

            _db.OrgJoinRequests.Add(new OrgJoinRequest { OrganizationId = org.Id, UserId = user.Id, Message = message });
            _db.Logs.Add(new Log { Action = "JOIN_REQUEST", Details = $"org={org.Id}", UserId = user.Id, OrganizationId = org.Id });
            await _db.SaveChangesAsync();

            return Done($"Заявка в «{org.Name}» отправлена. Ответ появится здесь же, в каталоге.");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelRequest(int id)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var mine = _db.OrgJoinRequests.Where(r => r.Id == id && r.UserId == user.Id && r.Status == "pending");
            var orgId = await mine.Select(r => (int?)r.OrganizationId).FirstOrDefaultAsync();
            if (orgId == null || await mine.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, "cancelled").SetProperty(r => r.ReviewedAt, (DateTime?)DateTime.Now)) != 1)
                return Fail("Заявка не найдена или уже рассмотрена");

            _db.Logs.Add(new Log { Action = "JOIN_REQUEST_CANCEL", Details = $"request={id}", UserId = user.Id, OrganizationId = orgId });
            await _db.SaveChangesAsync();
            return Done("Заявка отозвана");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> JoinByCode(string? inviteCode)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var block = await JoinBlockReasonAsync(user);
            if (block != null) return Fail(block);

            var code = OrgTokens.Normalize(inviteCode);
            if (code.Length == 0 || code.Length > 64) return Fail("Введи код приглашения");

            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode.ToUpper() == code);
            if (org == null)
            {
                // Человек мог вставить токен доступа в поле кода приглашения — поможем.
                if (code.Length <= 32 && await _db.OrgAccessTokens.AnyAsync(t => t.Code == code))
                    return await RedeemCoreAsync(user, code, null);
                return Fail("Организация с таким кодом не найдена");
            }

            var err = OrgJoinRules.InviteCodeError(org);
            if (err != null) return Fail(err);

            return await CompleteJoinAsync(user, org);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RedeemToken(string? code, int? orgId)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var block = await JoinBlockReasonAsync(user);
            if (block != null) return Fail(block);

            var normalized = OrgTokens.Normalize(code);
            if (normalized.Length == 0) return Fail("Введи токен доступа");
            if (normalized.Length > 32) return Fail("Токен не найден");
            return await RedeemCoreAsync(user, normalized, orgId);
        }

        private async Task<IActionResult> RedeemCoreAsync(User user, string code, int? orgId)
        {
            var now = DateTime.Now;
            var token = await _db.OrgAccessTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Code == code);
            if (token == null || (orgId.HasValue && token.OrganizationId != orgId.Value))
                return Fail(orgId.HasValue ? "Токен не подходит к этой организации" : "Токен не найден");
            if (token.UsedById != null) return Fail("Этот токен уже использован");
            if (token.ExpiresAt != null && token.ExpiresAt <= now) return Fail("Срок действия токена истёк");

            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.Id == token.OrganizationId);
            if (org == null) return Fail("Организация не найдена");
            if (!org.IsOfficial) return Fail("Токены этой организации больше не действуют");

            await using var tx = await _db.Database.BeginTransactionAsync();

            // Токен одноразовый: занимаем его условным обновлением, второй одновременный запрос получит 0 строк.
            var taken = await _db.OrgAccessTokens
                .Where(t => t.Id == token.Id && t.UsedById == null && (t.ExpiresAt == null || t.ExpiresAt > now))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedById, (int?)user.Id).SetProperty(t => t.UsedAt, (DateTime?)now));
            if (taken != 1)
            {
                await tx.RollbackAsync();
                return Fail("Этот токен уже использован");
            }

            if (await Memberships.JoinAsync(_db, user, org, open: true) is string refused)
            {
                await tx.RollbackAsync();
                return Fail(refused);
            }

            _db.Logs.Add(new Log { Action = "TOKEN_REDEEM", Details = $"org={org.Id} token={token.Id}", UserId = user.Id, OrganizationId = org.Id });
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return Joined(user, org);
        }

        // ===================== Управление =====================

        public async Task<IActionResult> Manage(string? tokens)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var model = new OrgsManageModel();
            var org = await MyOrgAsync(user);
            if (org == null) return View(model);

            var perms = await PermissionsAsync(user, org);
            model.Org = org;
            model.JoinMode = OrgJoinRules.ModeOf(org);
            model.CanSettings = IsOrgAdmin(user, org);
            model.Images = await _db.OrgImages.Where(i => i.OrganizationId == org.Id).OrderBy(i => i.Slot)
                .Select(i => new { i.Name, i.Id }).ToDictionaryAsync(i => i.Name, i => i.Id);
            model.CanRequests = model.CanSettings || OrgMembership.Has(perms, "Принимать участников");
            model.CanTokens = model.CanSettings && org.IsOfficial;
            model.AiPlan = await CipherTrack.Services.BillingService.HasAiPlanAsync(_db, org.Id);
            model.Members = await _db.OrgMembers.CountAsync(m => m.OrganizationId == org.Id);

            if (model.CanRequests)
            {
                model.Requests = await _db.OrgJoinRequests.AsNoTracking()
                    .Where(r => r.OrganizationId == org.Id && r.Status == "pending")
                    .OrderBy(r => r.Id)
                    .Select(r => new OrgRequestRow
                    {
                        Id = r.Id,
                        UserName = r.User != null ? r.User.Name : "",
                        UserLogin = r.User != null ? r.User.Login : "",
                        Message = r.Message,
                        CreatedAt = r.CreatedAt,
                    })
                    .Take(200)
                    .ToListAsync();
            }

            if (model.CanTokens)
            {
                var now = DateTime.Now;
                var raw = await _db.OrgAccessTokens.AsNoTracking()
                    .Where(t => t.OrganizationId == org.Id)
                    .OrderByDescending(t => t.Id)
                    .Take(500)
                    .Select(t => new { t.Id, t.Code, t.Note, t.CreatedAt, t.ExpiresAt, t.UsedAt, t.UsedById })
                    .ToListAsync();
                var usedIds = raw.Where(t => t.UsedById != null).Select(t => t.UsedById!.Value).Distinct().ToList();
                var usedNames = await _db.Users.AsNoTracking()
                    .Where(u => usedIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.Name, u.Login })
                    .ToDictionaryAsync(u => u.Id, u => $"{u.Name} (@{u.Login})");

                var rows = raw.Select(t => new OrgTokenRow
                {
                    Id = t.Id,
                    Code = t.Code,
                    Note = t.Note,
                    CreatedAt = t.CreatedAt,
                    ExpiresAt = t.ExpiresAt,
                    UsedAt = t.UsedAt,
                    UsedBy = t.UsedById == null ? "" : usedNames.TryGetValue(t.UsedById.Value, out var n) ? n : "удалённый пользователь",
                    State = t.UsedById != null ? "used" : t.ExpiresAt != null && t.ExpiresAt <= now ? "expired" : "free",
                }).ToList();

                model.TokensFree = rows.Count(r => r.State == "free");
                model.TokensUsed = rows.Count(r => r.State == "used");
                model.TokensExpired = rows.Count(r => r.State == "expired");
                model.TokenFilter = tokens is "free" or "used" or "expired" ? tokens : "all";
                model.Tokens = model.TokenFilter == "all" ? rows : rows.Where(r => r.State == model.TokenFilter).ToList();

                if (TempData["OrgsNewTokens"] is string fresh && fresh.Length > 0)
                    model.NewCodes = fresh.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            }

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateSettings(string? description, string? joinMode)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var org = await MyOrgAsync(user);
            if (org == null) return ManageFail("Ты не состоишь в организации");
            if (!IsOrgAdmin(user, org)) return ManageFail("Настройки меняет только администратор организации");

            description = (description ?? "").Trim().Replace("\r\n", "\n");
            if (description.Length > OrgJoinRules.MaxDescription)
                return ManageFail($"Описание длиннее {OrgJoinRules.MaxDescription} символов");

            var mode = (joinMode ?? "").Trim().ToLowerInvariant();
            if (!OrgJoinRules.Modes.Contains(mode)) return ManageFail("Неизвестный режим вступления");
            if (mode == "token" && !org.IsOfficial)
                return ManageFail("Вступление по токенам доступно только официальным организациям");

            var oldMode = org.JoinMode;
            org.Description = description;
            org.JoinMode = mode;
            _db.Logs.Add(new Log { Action = "UPDATE_ORG_JOIN", Details = $"org={org.Id} mode={oldMode}->{mode}", UserId = user.Id });
            await _db.SaveChangesAsync();
            return ManageDone("Настройки сохранены", "settings");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Approve(int id)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var org = await MyOrgAsync(user);
            if (org == null || !await CanReviewAsync(user, org)) return ManageFail("Нет права принимать участников");

            var request = await _db.OrgJoinRequests.FirstOrDefaultAsync(r => r.Id == id && r.OrganizationId == org.Id && r.Status == "pending");
            if (request == null) return ManageFail("Заявка не найдена или уже рассмотрена", "requests");

            var target = await _db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId);
            var now = DateTime.Now;
            var refused = target == null ? "Аккаунт удалён" : await Memberships.BlockReasonAsync(_db, target, org.Id);
            if (target == null || refused != null)
            {
                request.Status = "cancelled";
                request.ReviewedById = user.Id;
                request.ReviewedAt = now;
                await _db.SaveChangesAsync();
                return ManageFail($"Принять не получилось, заявка закрыта. Причина: {refused}", "requests");
            }

            await using var tx = await _db.Database.BeginTransactionAsync();
            // Организация, в которой человек сейчас работает, остаётся открытой: о приёме скажет колокольчик.
            refused = await Memberships.JoinAsync(_db, target, org, open: false);
            if (refused != null)
            {
                await tx.RollbackAsync();
                return ManageFail(refused, "requests");
            }

            request.Status = "approved";
            request.ReviewedById = user.Id;
            request.ReviewedAt = now;
            _db.Logs.Add(new Log { Action = "JOIN_APPROVE", Details = $"org={org.Id} user={target.Id} request={request.Id}", UserId = user.Id });
            _db.Notifications.Add(new Notification
            {
                UserId = target.Id, OrganizationId = org.Id, Kind = "org", Title = $"Вас приняли в «{org.Name}»",
                Text = "Организация появилась в меню слева", Url = "/Dashboard/Index",
            });
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            await HttpContext.RequestServices.GetRequiredService<IHubContext<ChatHub>>()
                .Clients.Group(ChatHub.UserGroup(target.Id)).SendAsync("bell");

            return ManageDone($"{target.Name} теперь в организации", "requests");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(int id)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var org = await MyOrgAsync(user);
            if (org == null || !await CanReviewAsync(user, org)) return ManageFail("Нет права принимать участников");

            var now = DateTime.Now;
            var affected = await _db.OrgJoinRequests
                .Where(r => r.Id == id && r.OrganizationId == org.Id && r.Status == "pending")
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, "rejected")
                    .SetProperty(r => r.ReviewedById, (int?)user.Id)
                    .SetProperty(r => r.ReviewedAt, (DateTime?)now));
            if (affected != 1) return ManageFail("Заявка не найдена или уже рассмотрена", "requests");

            _db.Logs.Add(new Log { Action = "JOIN_REJECT", Details = $"org={org.Id} request={id}", UserId = user.Id });
            await _db.SaveChangesAsync();
            return ManageDone("Заявка отклонена", "requests");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateTokens(int count, string? note, int? expiresDays)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var org = await MyOrgAsync(user);
            if (org == null || !IsOrgAdmin(user, org)) return ManageFail("Токены выпускает только администратор организации");
            if (!org.IsOfficial) return ManageFail("Токены доступны только официальным организациям");

            if (count < 1 || count > OrgJoinRules.MaxTokensPerBatch)
                return ManageFail($"Количество — от 1 до {OrgJoinRules.MaxTokensPerBatch}", "tokens");
            note = (note ?? "").Trim();
            if (note.Length > OrgJoinRules.MaxTokenNote)
                return ManageFail($"Заметка длиннее {OrgJoinRules.MaxTokenNote} символов", "tokens");
            if (expiresDays.HasValue && (expiresDays < 1 || expiresDays > 365))
                return ManageFail("Срок действия — от 1 до 365 дней (или оставь пустым)", "tokens");

            var now = DateTime.Now;
            var codes = new HashSet<string>();
            while (codes.Count < count) codes.Add(OrgTokens.NewCode());
            // 60 бит случайности: совпадение почти невозможно, но проверим и заменим.
            var codeList = codes.ToList();
            var clash = await _db.OrgAccessTokens.Where(t => codeList.Contains(t.Code)).Select(t => t.Code).ToListAsync();
            foreach (var c in clash)
            {
                codes.Remove(c);
                string fresh;
                do fresh = OrgTokens.NewCode(); while (codes.Contains(fresh) || await _db.OrgAccessTokens.AnyAsync(t => t.Code == fresh));
                codes.Add(fresh);
            }

            foreach (var c in codes)
            {
                _db.OrgAccessTokens.Add(new OrgAccessToken
                {
                    OrganizationId = org.Id,
                    Code = c,
                    Note = note,
                    CreatedById = user.Id,
                    CreatedAt = now,
                    ExpiresAt = expiresDays.HasValue ? now.AddDays(expiresDays.Value) : null,
                });
            }
            _db.Logs.Add(new Log { Action = "TOKEN_CREATE", Details = $"org={org.Id} count={codes.Count}", UserId = user.Id });
            await _db.SaveChangesAsync();

            TempData["OrgsNewTokens"] = string.Join(",", codes);
            return ManageDone(codes.Count == 1 ? "Токен создан" : $"Создано токенов: {codes.Count}", "tokens");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteToken(int id)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();

            var org = await MyOrgAsync(user);
            if (org == null || !IsOrgAdmin(user, org) || !org.IsOfficial)
                return ManageFail("Токены удаляет только администратор официальной организации");

            var affected = await _db.OrgAccessTokens
                .Where(t => t.Id == id && t.OrganizationId == org.Id && t.UsedById == null)
                .ExecuteDeleteAsync();
            if (affected != 1) return ManageFail("Токен не найден или уже использован", "tokens");

            _db.Logs.Add(new Log { Action = "TOKEN_DELETE", Details = $"org={org.Id} token={id}", UserId = user.Id });
            await _db.SaveChangesAsync();
            return ManageDone("Токен удалён", "tokens");
        }

        // ===================== Вспомогательное =====================

        private async Task<IActionResult> CompleteJoinAsync(User user, Organization org)
        {
            await using var tx = await _db.Database.BeginTransactionAsync();
            if (await Memberships.JoinAsync(_db, user, org, open: true) is string refused)
            {
                await tx.RollbackAsync();
                return Fail(refused);
            }
            await tx.CommitAsync();
            return Joined(user, org);
        }

        /// <summary>Вступил — новая организация сразу открыта, другие вкладки перейдут в неё же.</summary>
        private IActionResult Joined(User user, Organization org)
        {
            OrgSwitch.AnnounceAfterResponse(HttpContext, user.Id, org.Id);
            return Redirect("/Chats/Index");
        }

        /// <summary>Почему человек не может вступить в эту организацию (0 — в любую); null — может.</summary>
        private async Task<string?> JoinBlockReasonAsync(User user, int orgId = 0) =>
            string.IsNullOrWhiteSpace(user.PlatformHomeJson)
                ? await Memberships.BlockReasonAsync(_db, user, orgId)
                : "Сначала выйдите из режима просмотра организации";

        // ===================== Мои организации =====================

        /// <summary>Все организации человека, открытая — первая, остальные — по времени последнего открытия.</summary>
        private async Task<List<MyOrg>> MyOrgsAsync(User user)
        {
            var rows = await _db.OrgMembers.AsNoTracking().Where(m => m.UserId == user.Id)
                .OrderByDescending(m => m.OpenedAt).ThenByDescending(m => m.Id)
                .Select(m => new
                {
                    m.Organization!.Id, m.Organization.Name, m.Organization.Color, m.Organization.InviteCode, m.Organization.OwnerId, m.IsAdmin, m.Role,
                    Members = _db.OrgMembers.Count(x => x.OrganizationId == m.OrganizationId)
                }).ToListAsync();
            var inside = string.IsNullOrWhiteSpace(user.PlatformHomeJson) ? user.OrgCode : "";
            return rows.Select(o => new MyOrg(o.Id, o.Name, Regex.IsMatch(o.Color ?? "", "^#[0-9a-fA-F]{6}$") ? o.Color! : "#3b82f6",
                    o.OwnerId == user.Id ? "Владелец" : o.IsAdmin ? "Администратор" : string.IsNullOrWhiteSpace(o.Role) ? "Участник" : o.Role,
                    o.OwnerId == user.Id, o.InviteCode == inside, o.Members))
                .OrderByDescending(o => o.Open).ToList();
        }

        /// <summary>Список для переключателя в меню слева: организации и непрочитанные сообщения в каждой.</summary>
        [HttpGet]
        public async Task<IActionResult> Mine([FromServices] ChatService chat)
        {
            var user = await CurrentUserAsync();
            if (user == null) return Unauthorized();
            var my = await MyOrgsAsync(user);
            var unread = await chat.UnreadByOrgAsync(user.Id);
            return Json(new
            {
                openId = HttpContext.Items[OrgSwitch.ItemKey] as int? ?? 0,
                inspecting = !string.IsNullOrWhiteSpace(user.PlatformHomeJson),
                canCreate = my.Count(m => m.IsOwner) < Memberships.MaxOwned,
                items = my.Select(o => new { o.Id, o.Name, o.Color, o.Role, o.Open, unread = o.Open ? 0 : unread.GetValueOrDefault(o.Id) })
            });
        }

        /// <summary>Открыть другую свою организацию.</summary>
        [HttpPost]
        public Task<IActionResult> Switch(int id, string? to) => OpenAsync(id, to);

        /// <summary>То же по ссылке из уведомления: открыть организацию и перейти к сообщению или задаче.</summary>
        [HttpGet]
        public Task<IActionResult> Open(int id, string? to) => OpenAsync(id, to);

        private async Task<IActionResult> OpenAsync(int id, string? to)
        {
            var user = await CurrentUserAsync();
            if (user == null) return await SignOutAndRedirect();
            var member = await _db.OrgMembers.Include(m => m.Organization).FirstOrDefaultAsync(m => m.UserId == user.Id && m.OrganizationId == id);
            var org = member?.Organization ?? await _db.Organizations.FirstOrDefaultAsync(o => o.Id == id);
            var target = Url.IsLocalUrl(to) ? to! : "/Dashboard/Index";
            if (org != null && user.OrgCode == org.InviteCode) return Redirect(target);
            if (member == null || org == null) return Fail("Вы не состоите в этой организации");
            if (!string.IsNullOrWhiteSpace(user.PlatformHomeJson)) return Fail("Сначала выйдите из режима просмотра организации");

            Memberships.Open(user, org, member);
            await _db.SaveChangesAsync();
            OrgSwitch.AnnounceAfterResponse(HttpContext, user.Id, org.Id);
            return Redirect(target);
        }

        private static bool IsOrgAdmin(User user, Organization org) => user.IsAdmin || org.OwnerId == user.Id;

        private async Task<bool> CanReviewAsync(User user, Organization org) =>
            IsOrgAdmin(user, org) || OrgMembership.Has(await PermissionsAsync(user, org), "Принимать участников");

        private async Task<List<string>> PermissionsAsync(User user, Organization org)
        {
            var roles = await _db.OrgRoles.AsNoTracking().Where(r => r.OrganizationId == org.Id).ToListAsync();
            return OrgMembership.ForUser(roles, user);
        }

        private async Task<Organization?> MyOrgAsync(User user) =>
            string.IsNullOrWhiteSpace(user.OrgCode)
                ? null
                : await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == user.OrgCode);

        private async Task<User?> CurrentUserAsync()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return int.TryParse(claim?.Value, out var id) ? await _db.Users.FirstOrDefaultAsync(u => u.Id == id) : null;
        }

        private async Task<IActionResult> SignOutAndRedirect()
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction("Login", "Auth");
        }

        private IActionResult Done(string message)
        {
            TempData["OrgsOk"] = message;
            return Redirect(BackToCatalog());
        }

        private IActionResult Fail(string message)
        {
            TempData["OrgsErr"] = message;
            return Redirect(BackToCatalog());
        }

        /// <summary>Возврат в каталог с теми же поиском и фильтром (только локальный адрес каталога).</summary>
        private string BackToCatalog()
        {
            var back = Request.HasFormContentType ? Request.Form["back"].ToString() : "";
            return back.StartsWith("/Orgs/Index", StringComparison.Ordinal) && !back.Contains("//") && !back.Contains('\\')
                ? back
                : "/Orgs/Index";
        }

        private IActionResult ManageDone(string message, string section = "")
        {
            TempData["OrgsOk"] = message;
            return Redirect("/Orgs/Manage" + (section.Length > 0 ? "#" + section : ""));
        }

        private IActionResult ManageFail(string message, string section = "")
        {
            TempData["OrgsErr"] = message;
            return Redirect("/Orgs/Manage" + (section.Length > 0 ? "#" + section : ""));
        }
    }
}
