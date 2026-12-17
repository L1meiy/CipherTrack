using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CipherTrack.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    [Authorize]
    public class FormsController : Controller
    {
        private readonly AppDbContext _db;
        private static readonly JsonSerializerOptions FormJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

        public FormsController(AppDbContext db) { _db = db; }

        private static string NormalizePossiblyBrokenText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            try
            {
                if (!(value.Contains('Р') || value.Contains('С') || value.Contains('Ё') || value.Contains('Ђ'))) return value;
                var bytes = Encoding.GetEncoding(1251).GetBytes(value);
                var fixedValue = Encoding.UTF8.GetString(bytes);
                return string.IsNullOrWhiteSpace(fixedValue) ? value : fixedValue;
            }
            catch { return value; }
        }

        private static List<string> ParseJsonList(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try
            {
                return (JsonSerializer.Deserialize<List<string>>(json) ?? new())
                    .Select(NormalizePossiblyBrokenText)
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch { return new(); }
        }

        private static bool HasPermission(List<string> permissions, string permission)
        {
            var normalizedPermission = NormalizePossiblyBrokenText(permission);
            return permissions.Any(p =>
            {
                var current = NormalizePossiblyBrokenText(p);
                return string.Equals(current, normalizedPermission, StringComparison.OrdinalIgnoreCase) ||
                       current.StartsWith("Все права", StringComparison.OrdinalIgnoreCase);
            });
        }

        private static string NormalizeQuestionType(string? type) => type switch
        {
            "text" or "textarea" or "number" or "single" or "multi" => type!,
            _ => "text"
        };

        private static string NormalizeTypeColor(string? color)
        {
            var cleaned = (color ?? "").Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? "#1da1f2" : cleaned;
        }

        private static string NormalizeTypeIcon(string? icon)
        {
            var cleaned = NormalizePossiblyBrokenText(icon).Trim();
            return string.IsNullOrWhiteSpace(cleaned) ? "📋" : cleaned;
        }

        private static List<FormQuestionItem> DefaultQuestions() => new()
        {
            new FormQuestionItem
            {
                Id = $"q{Guid.NewGuid():N}",
                Title = "Текст вопроса...",
                Placeholder = "Подсказка для пользователя (placeholder)...",
                Type = "text",
                Required = true
            }
        };

        private static List<FormQuestionItem> ParseQuestions(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return DefaultQuestions();
            try
            {
                var questions = JsonSerializer.Deserialize<List<FormQuestionItem>>(json, FormJsonOptions) ?? new();
                var cleaned = questions
                    .Where(q => !string.IsNullOrWhiteSpace(q.Title) || q.Options.Any() || !string.IsNullOrWhiteSpace(q.Placeholder))
                    .Select(q => new FormQuestionItem
                    {
                        Id = string.IsNullOrWhiteSpace(q.Id) ? $"q{Guid.NewGuid():N}" : q.Id,
                        Title = (q.Title ?? "").Trim(),
                        Placeholder = (q.Placeholder ?? "").Trim(),
                        Type = NormalizeQuestionType(q.Type),
                        Required = q.Required,
                        Options = (q.Options ?? new()).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToList()
                    }).ToList();
                if (!cleaned.Any()) return DefaultQuestions();
                foreach (var question in cleaned)
                    if (question.Type is "single" or "multi" && !question.Options.Any())
                        question.Options = new() { "Вариант 1", "Вариант 2" };
                return cleaned;
            }
            catch { return DefaultQuestions(); }
        }

        private static FormSettingsItem ParseSettings(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<FormSettingsItem>(json, FormJsonOptions) ?? new(); }
            catch { return new(); }
        }

        private static Dictionary<string, JsonElement> ParseAnswers(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? new(); }
            catch { return new(); }
        }

        private static bool HasAnswer(Dictionary<string, JsonElement> answers, FormQuestionItem question)
        {
            if (!answers.TryGetValue(question.Id, out var answer)) return false;
            return answer.ValueKind switch
            {
                JsonValueKind.String => !string.IsNullOrWhiteSpace(answer.GetString()),
                JsonValueKind.Array => answer.EnumerateArray().Any(x => !string.IsNullOrWhiteSpace(x.ToString())),
                JsonValueKind.Null => false,
                JsonValueKind.Undefined => false,
                _ => !string.IsNullOrWhiteSpace(answer.ToString())
            };
        }

        private static List<FormType> BuildDefaultFormTypes(int organizationId) => new()
        {
            new FormType { TypeKey = "report", Name = "Отчёты", Icon = "🗂", Color = "#1da1f2", SortOrder = 1, OrganizationId = organizationId },
            new FormType { TypeKey = "poll", Name = "Опросы", Icon = "📊", Color = "#b05cfc", SortOrder = 2, OrganizationId = organizationId },
            new FormType { TypeKey = "feedback", Name = "Обратная связь", Icon = "💬", Color = "#16c60c", SortOrder = 3, OrganizationId = organizationId },
            new FormType { TypeKey = "other", Name = "Другое", Icon = "📦", Color = "#ff8c00", SortOrder = 4, OrganizationId = organizationId }
        };

        private static string ResolveFormTypeKey(string? requestedType, List<FormType> formTypes)
        {
            if (formTypes.Any(t => string.Equals(t.TypeKey, requestedType, StringComparison.OrdinalIgnoreCase))) return requestedType!;
            return formTypes.FirstOrDefault(t => t.TypeKey == "other")?.TypeKey ?? formTypes.FirstOrDefault()?.TypeKey ?? "other";
        }

        private static string BuildColorBar(string color) => (color ?? "").ToLowerInvariant() switch
        {
            "#1da1f2" => "linear-gradient(90deg,#1da1f2,#00bcf2)",
            "#b05cfc" => "linear-gradient(90deg,#b05cfc,#7a2dd6)",
            "#16c60c" => "linear-gradient(90deg,#16c60c,#0a8a07)",
            "#f7cc1a" => "linear-gradient(90deg,#f7cc1a,#c99800)",
            "#e74856" => "linear-gradient(90deg,#e74856,#c50f1f)",
            "#ff8c00" => "linear-gradient(90deg,#ff8c00,#ff5e00)",
            _ => $"linear-gradient(90deg,{color},#00bcf2)"
        };

        private static bool DeadlinePassed(string? deadline)
        {
            if (string.IsNullOrWhiteSpace(deadline)) return false;
            return DateTime.TryParse(deadline, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed) && parsed < DateTime.Now;
        }

        private async Task<List<FormType>> EnsureFormTypesAsync(int organizationId)
        {
            var formTypes = await _db.FormTypes.Where(t => t.OrganizationId == organizationId).OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToListAsync();
            if (!formTypes.Any())
                return formTypes;

            var changed = false;
            for (var i = 0; i < formTypes.Count; i++)
            {
                var type = formTypes[i];
                if (type.SortOrder != i + 1) { type.SortOrder = i + 1; changed = true; }
                if (string.IsNullOrWhiteSpace(type.TypeKey)) { type.TypeKey = $"type-{type.Id}"; changed = true; }
                var normalizedIcon = NormalizeTypeIcon(type.Icon);
                if (type.Icon != normalizedIcon) { type.Icon = normalizedIcon; changed = true; }
                var normalizedColor = NormalizeTypeColor(type.Color);
                if (!string.Equals(type.Color, normalizedColor, StringComparison.OrdinalIgnoreCase)) { type.Color = normalizedColor; changed = true; }
            }

            if (changed) await _db.SaveChangesAsync();
            return await _db.FormTypes.Where(t => t.OrganizationId == organizationId).OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToListAsync();
        }

        // Права текущего участника: все роли + индивидуальные права (считаются в LoadOrgContextAsync по данным из базы).
        private List<string> _perms = new();

        private List<string> ResolvePermissions(List<OrgRole> roles, string userRole) => _perms;

        private async Task<(Organization? org, List<OrgRole> roles, List<FormType> formTypes, string orgCode, int userId, bool isAdmin, string userRole)> LoadOrgContextAsync()
        {
            var orgCode = User.FindFirst("OrgCode")?.Value ?? "";
            var userId = GetUserId();
            var isAdmin = User.FindFirst("IsAdmin")?.Value == "True";
            var userRole = NormalizePossiblyBrokenText(User.FindFirst("Role")?.Value ?? "");
            if (string.IsNullOrWhiteSpace(orgCode)) return (null, new(), new(), orgCode, userId, isAdmin, userRole);

            var org = await _db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == orgCode);
            if (org == null) return (null, new(), new(), orgCode, userId, isAdmin, userRole);

            var roles = await _db.OrgRoles.Where(r => r.OrganizationId == org.Id).OrderBy(r => r.SortOrder).ThenBy(r => r.Id).ToListAsync();
            var meUser = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId && u.OrgCode == orgCode);
            _perms = meUser == null ? new List<string>() : OrgMembership.ForUser(roles, meUser);
            if (meUser != null) isAdmin = meUser.IsAdmin || org.OwnerId == meUser.Id;
            var formTypes = await EnsureFormTypesAsync(org.Id);
            return (org, roles, formTypes, orgCode, userId, isAdmin, userRole);
        }

        private void ApplyShellViewBag(Organization? org, bool isAdmin, string userRole, bool canManageForms, List<FormType> formTypes)
        {
            ViewBag.OrgName = org?.Name ?? "";
            ViewBag.UserName = NormalizePossiblyBrokenText(User.FindFirst("FullName")?.Value ?? "");
            ViewBag.UserRole = userRole;
            ViewBag.IsAdmin = isAdmin;
            ViewBag.HasOrg = org != null;
            ViewBag.CanManageForms = canManageForms;
            ViewBag.FormTypes = formTypes;
        }

        private IActionResult RedirectToLocalOrIndex(string? returnUrl)
        {
            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl)) return Redirect(returnUrl);
            return RedirectToAction("Index");
        }

        public async Task<IActionResult> Index(string status = "all", string type = "all")
        {
            var (org, roles, formTypes, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (type != "all" && !formTypes.Any(t => string.Equals(t.TypeKey, type, StringComparison.OrdinalIgnoreCase))) type = "all";

            var allForms = await _db.Forms.Include(f => f.CreatedBy).Include(f => f.Responses).Where(f => f.OrganizationId == org.Id).OrderByDescending(f => f.IsActive).ThenByDescending(f => f.CreatedAt).ToListAsync();
            var filteredForms = allForms.AsEnumerable();
            if (status == "active") filteredForms = filteredForms.Where(f => f.IsActive);
            else if (status == "closed") filteredForms = filteredForms.Where(f => !f.IsActive);
            else if (status == "mine") filteredForms = filteredForms.Where(f => f.CreatedById == userId);
            if (type != "all") filteredForms = filteredForms.Where(f => string.Equals(f.Type, type, StringComparison.OrdinalIgnoreCase));

            ViewBag.Forms = filteredForms.ToList();
            ViewBag.AllForms = allForms;
            ViewBag.FilterStatus = status;
            ViewBag.FilterType = type;
            ViewBag.TypeReturnUrl = $"{Request.Path}{Request.QueryString}";
            ApplyShellViewBag(org, isAdmin, userRole, canManageForms, formTypes);
            return View();
        }

        public async Task<IActionResult> Edit(int? id)
        {
            var (org, roles, formTypes, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (!canManageForms) return RedirectToAction("Index");

            Form form;
            if (id.HasValue)
            {
                form = await _db.Forms.FirstOrDefaultAsync(f => f.Id == id.Value && f.OrganizationId == org.Id) ?? new Form();
                if (form.Id == 0) return RedirectToAction("Index");
                form.Type = ResolveFormTypeKey(form.Type, formTypes);
            }
            else
            {
                form = new Form
                {
                    Title = "",
                    Description = "",
                    Type = formTypes.FirstOrDefault()?.TypeKey ?? "other",
                    Color = "#1da1f2",
                    ColorBar = BuildColorBar("#1da1f2"),
                    IsActive = true,
                    SettingsJson = JsonSerializer.Serialize(new FormSettingsItem(), FormJsonOptions),
                    QuestionsJson = JsonSerializer.Serialize(DefaultQuestions(), FormJsonOptions),
                    CreatedById = userId,
                    OrganizationId = org.Id
                };
            }

            ViewBag.Form = form;
            ViewBag.QuestionsJson = JsonSerializer.Serialize(ParseQuestions(form.QuestionsJson), FormJsonOptions);
            ViewBag.SettingsJson = JsonSerializer.Serialize(ParseSettings(form.SettingsJson), FormJsonOptions);
            ViewBag.TypeReturnUrl = Request.Path;
            ApplyShellViewBag(org, isAdmin, userRole, canManageForms, formTypes);
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> Save(int? id, string title, string description, string type, string color, bool isActive, bool allowAnonymous, bool singleResponse, string? deadline, string questionsJson)
        {
            var (org, roles, formTypes, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (!canManageForms) return RedirectToAction("Index");

            var normalizedType = ResolveFormTypeKey(type, formTypes);
            var normalizedColor = NormalizeTypeColor(color);
            var questions = ParseQuestions(questionsJson);
            var settings = new FormSettingsItem { AllowAnonymous = allowAnonymous, SingleResponse = singleResponse, Deadline = (deadline ?? "").Trim() };

            Form form;
            if (id.HasValue)
            {
                form = await _db.Forms.FirstOrDefaultAsync(f => f.Id == id.Value && f.OrganizationId == org.Id) ?? new Form();
                if (form.Id == 0) return RedirectToAction("Index");
            }
            else
            {
                form = new Form { CreatedById = userId, OrganizationId = org.Id, CreatedAt = DateTime.Now };
                _db.Forms.Add(form);
            }

            form.Title = (title ?? "").Trim();
            form.Description = (description ?? "").Trim();
            form.Type = normalizedType;
            form.Color = normalizedColor;
            form.ColorBar = BuildColorBar(normalizedColor);
            form.IsActive = isActive;
            form.SettingsJson = JsonSerializer.Serialize(settings, FormJsonOptions);
            form.QuestionsJson = JsonSerializer.Serialize(questions, FormJsonOptions);
            if (string.IsNullOrWhiteSpace(form.Title)) form.Title = "Новая форма";

            _db.Logs.Add(new Log { Action = id.HasValue ? "EDIT_FORM" : "CREATE_FORM", Details = $"title=\"{form.Title}\" type=\"{form.Type}\"", UserId = userId });
            await _db.SaveChangesAsync();
            return RedirectToAction("Index", new { type = normalizedType });
        }

        [HttpPost]
        public async Task<IActionResult> Delete(int id)
        {
            var (org, roles, _, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (!canManageForms) return RedirectToAction("Index");

            var form = await _db.Forms.Include(f => f.Responses).FirstOrDefaultAsync(f => f.Id == id && f.OrganizationId == org.Id);
            if (form != null)
            {
                _db.FormResponses.RemoveRange(form.Responses);
                _db.Forms.Remove(form);
                _db.Logs.Add(new Log { Action = "DELETE_FORM", Details = $"id={id}", UserId = userId });
                await _db.SaveChangesAsync();
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> CreateType(string name, string? icon, string? color, string? returnUrl)
        {
            var (org, roles, formTypes, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (!canManageForms) return RedirectToAction("Index");

            var trimmedName = NormalizePossiblyBrokenText(name).Trim();
            if (string.IsNullOrWhiteSpace(trimmedName)) return RedirectToLocalOrIndex(returnUrl);

            _db.FormTypes.Add(new FormType
            {
                TypeKey = $"type-{Guid.NewGuid():N}",
                Name = trimmedName,
                Icon = NormalizeTypeIcon(icon),
                Color = NormalizeTypeColor(color),
                SortOrder = formTypes.Count + 1,
                OrganizationId = org.Id
            });

            _db.Logs.Add(new Log { Action = "CREATE_FORM_TYPE", Details = trimmedName, UserId = userId });
            await _db.SaveChangesAsync();
            return RedirectToLocalOrIndex(returnUrl);
        }

        [HttpPost]
        public async Task<IActionResult> UpdateType(int id, string name, string? icon, string? color, string? returnUrl)
        {
            var (org, roles, _, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (!canManageForms) return RedirectToAction("Index");

            var type = await _db.FormTypes.FirstOrDefaultAsync(t => t.Id == id && t.OrganizationId == org.Id);
            if (type == null) return RedirectToLocalOrIndex(returnUrl);

            var trimmedName = NormalizePossiblyBrokenText(name).Trim();
            if (!string.IsNullOrWhiteSpace(trimmedName)) type.Name = trimmedName;
            type.Icon = NormalizeTypeIcon(icon);
            type.Color = NormalizeTypeColor(color);

            _db.Logs.Add(new Log { Action = "UPDATE_FORM_TYPE", Details = $"id={id}", UserId = userId });
            await _db.SaveChangesAsync();
            return RedirectToLocalOrIndex(returnUrl);
        }

        [HttpPost]
        public async Task<IActionResult> MoveType(int id, string direction, string? returnUrl)
        {
            var (org, roles, formTypes, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (!canManageForms) return RedirectToAction("Index");

            var ordered = formTypes.OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
            var index = ordered.FindIndex(t => t.Id == id);
            if (index < 0) return RedirectToLocalOrIndex(returnUrl);

            var targetIndex = string.Equals(direction, "up", StringComparison.OrdinalIgnoreCase) ? index - 1 : index + 1;
            if (targetIndex < 0 || targetIndex >= ordered.Count) return RedirectToLocalOrIndex(returnUrl);

            (ordered[index].SortOrder, ordered[targetIndex].SortOrder) = (ordered[targetIndex].SortOrder, ordered[index].SortOrder);
            _db.Logs.Add(new Log { Action = "MOVE_FORM_TYPE", Details = $"id={id} direction={direction}", UserId = userId });
            await _db.SaveChangesAsync();
            return RedirectToLocalOrIndex(returnUrl);
        }

        [HttpPost]
        public async Task<IActionResult> DeleteType(int id, string? returnUrl)
        {
            var (org, roles, formTypes, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (!canManageForms) return RedirectToAction("Index");

            var ordered = formTypes.OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
            var type = ordered.FirstOrDefault(t => t.Id == id);
            if (type == null || ordered.Count <= 1) return RedirectToLocalOrIndex(returnUrl);

            var fallback = ordered.FirstOrDefault(t => t.Id != id && string.Equals(t.TypeKey, "other", StringComparison.OrdinalIgnoreCase)) ?? ordered.First(t => t.Id != id);
            var affectedForms = await _db.Forms.Where(f => f.OrganizationId == org.Id && f.Type == type.TypeKey).ToListAsync();
            foreach (var form in affectedForms) form.Type = fallback.TypeKey;

            _db.FormTypes.Remove(type);
            _db.Logs.Add(new Log { Action = "DELETE_FORM_TYPE", Details = $"id={id}", UserId = userId });
            await _db.SaveChangesAsync();

            var remainingTypes = await _db.FormTypes.Where(t => t.OrganizationId == org.Id).OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToListAsync();
            for (var i = 0; i < remainingTypes.Count; i++) remainingTypes[i].SortOrder = i + 1;
            await _db.SaveChangesAsync();
            return RedirectToLocalOrIndex(returnUrl);
        }

        public async Task<IActionResult> Fill(int id)
        {
            var (org, roles, formTypes, _, userId, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var form = await _db.Forms.Include(f => f.CreatedBy).Include(f => f.Responses).FirstOrDefaultAsync(f => f.Id == id && f.OrganizationId == org.Id);
            if (form == null) return RedirectToAction("Index");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            var settings = ParseSettings(form.SettingsJson);
            var existing = form.Responses.FirstOrDefault(r => r.UserId == userId);

            ViewBag.Form = form;
            ViewBag.FormType = formTypes.FirstOrDefault(t => string.Equals(t.TypeKey, form.Type, StringComparison.OrdinalIgnoreCase));
            ViewBag.Questions = ParseQuestions(form.QuestionsJson);
            ViewBag.Settings = settings;
            ViewBag.ExistingAnswersJson = JsonSerializer.Serialize(ParseAnswers(existing?.AnswersJson));
            ViewBag.HasExistingResponse = existing != null;
            ViewBag.FormClosed = !form.IsActive || DeadlinePassed(settings.Deadline);
            ViewBag.ResponseCount = form.Responses.Count;
            ViewBag.FormError = TempData["FormError"]?.ToString() ?? "";
            ApplyShellViewBag(org, isAdmin, userRole, canManageForms, formTypes);
            return View();
        }

        [HttpPost]
        public async Task<IActionResult> Submit(int id, string answersJson)
        {
            var (org, _, _, _, userId, _, _) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var form = await _db.Forms.Include(f => f.Responses).FirstOrDefaultAsync(f => f.Id == id && f.OrganizationId == org.Id);
            if (form == null) return RedirectToAction("Index");

            var settings = ParseSettings(form.SettingsJson);
            if (!form.IsActive || DeadlinePassed(settings.Deadline)) return RedirectToAction("Fill", new { id });

            var questions = ParseQuestions(form.QuestionsJson);
            var answers = ParseAnswers(answersJson);
            if (questions.Where(q => q.Required).Any(q => !HasAnswer(answers, q)))
            {
                TempData["FormError"] = "Заполни все обязательные поля.";
                return RedirectToAction("Fill", new { id });
            }

            var normalizedAnswersJson = JsonSerializer.Serialize(answers);
            var existing = form.Responses.FirstOrDefault(r => r.UserId == userId);
            if (settings.SingleResponse)
            {
                if (existing == null)
                {
                    existing = new FormResponse { FormId = form.Id, UserId = userId, CreatedAt = DateTime.Now };
                    _db.FormResponses.Add(existing);
                }
                existing.AnswersJson = normalizedAnswersJson;
                existing.CreatedAt = DateTime.Now;
            }
            else
            {
                _db.FormResponses.Add(new FormResponse { FormId = form.Id, UserId = userId, AnswersJson = normalizedAnswersJson, CreatedAt = DateTime.Now });
            }

            _db.Logs.Add(new Log { Action = "SUBMIT_FORM", Details = $"form={id}", UserId = userId });
            await _db.SaveChangesAsync();
            return RedirectToAction("Fill", new { id });
        }

        public async Task<IActionResult> Responses(int id)
        {
            var (org, roles, formTypes, _, _, isAdmin, userRole) = await LoadOrgContextAsync();
            if (org == null) return RedirectToAction("Index", "Dashboard");

            var permissions = ResolvePermissions(roles, userRole);
            var canManageForms = isAdmin || HasPermission(permissions, "Создавать формы");
            if (!canManageForms) return RedirectToAction("Index");

            var form = await _db.Forms.Include(f => f.Responses).ThenInclude(r => r.User).FirstOrDefaultAsync(f => f.Id == id && f.OrganizationId == org.Id);
            if (form == null) return RedirectToAction("Index");

            ViewBag.Form = form;
            ViewBag.FormType = formTypes.FirstOrDefault(t => string.Equals(t.TypeKey, form.Type, StringComparison.OrdinalIgnoreCase));
            ViewBag.Questions = ParseQuestions(form.QuestionsJson);
            ViewBag.Settings = ParseSettings(form.SettingsJson);
            ApplyShellViewBag(org, isAdmin, userRole, canManageForms, formTypes);
            return View();
        }

        private int GetUserId()
        {
            var claim = User.FindFirst(ClaimTypes.NameIdentifier);
            return claim != null ? int.Parse(claim.Value) : 0;
        }
    }
}
