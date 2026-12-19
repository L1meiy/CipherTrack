using System.Globalization;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers
{
    public sealed class MeetingItem
    {
        public OrgMeeting Meeting { get; init; } = new();
        public string DepartmentName { get; init; } = "Вся команда";
        public string CreatorName { get; init; } = "";
        public bool CanEdit { get; init; }
        public DateTime EndsAt => Meeting.StartsAt.AddMinutes(Meeting.DurationMinutes);
    }

    public sealed class CalendarIndexModel
    {
        public DateTime WeekStart { get; set; }
        public DateTime Today { get; set; }
        public List<MeetingItem> Meetings { get; set; } = new();
        public List<OrgDepartment> Departments { get; set; } = new();
        public int OpenId { get; set; }
        public int FirstHour { get; set; } = 8;
        public int LastHour { get; set; } = 19;
        public DateTime WeekEnd => WeekStart.AddDays(6);
    }

    /// <summary>Календарь организации: встречи на неделю. Создавать может любой участник, менять — автор, админ и роль «Управлять задачами».</summary>
    public class CalendarController : WorkspaceBase
    {
        public const int MaxTitle = 120, MaxDescription = 2000, MaxPlace = 300, MaxPerOrg = 2000;
        public static readonly int[] Durations = { 15, 30, 45, 60, 90, 120, 180, 240 };

        public CalendarController(AppDbContext db) : base(db) { }
        protected override string Area => "Calendar";
        protected override string HomeUrl => "/Calendar/Index";

        public static DateTime MondayOf(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

        public async Task<IActionResult> Index(string? d, int open = 0)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();

            var today = UserTime.Now.Date;
            var day = DateTime.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ? parsed : today;
            var start = MondayOf(day);
            var end = start.AddDays(7);

            var model = new CalendarIndexModel
            {
                WeekStart = start,
                Today = today,
                Departments = await DepartmentsAsync(ctx.Org.Id),
                OpenId = open,
            };
            model.Meetings = await ItemsAsync(ctx, start, end, model.Departments);
            if (model.Meetings.Count > 0)
            {
                model.FirstHour = Math.Min(8, model.Meetings.Min(m => m.Meeting.StartsAt.Hour));
                model.LastHour = Math.Max(19, model.Meetings.Max(m => Math.Min(23, m.EndsAt.Date > m.Meeting.StartsAt.Date ? 23 : m.EndsAt.Hour + (m.EndsAt.Minute > 0 ? 1 : 0))));
            }
            return View(model);
        }

        private async Task<List<MeetingItem>> ItemsAsync(WsCtx ctx, DateTime from, DateTime to, List<OrgDepartment> departments)
        {
            var rows = await Db.OrgMeetings.AsNoTracking()
                .Where(m => m.OrganizationId == ctx.Org.Id && m.StartsAt >= from && m.StartsAt < to)
                .OrderBy(m => m.StartsAt).ToListAsync();
            var creatorIds = rows.Select(r => r.CreatedById).Distinct().ToList();
            var creators = await Db.Users.AsNoTracking().Where(u => creatorIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Name, u.Login }).ToDictionaryAsync(u => u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Login : u.Name);
            var canManage = ctx.Can("Управлять задачами");
            return rows.Select(m => new MeetingItem
            {
                Meeting = m,
                DepartmentName = m.DepartmentId is int dep ? departments.FirstOrDefault(x => x.Id == dep)?.Name ?? "Вся команда" : "Вся команда",
                CreatorName = creators.TryGetValue(m.CreatedById, out var n) ? n : "",
                CanEdit = canManage || m.CreatedById == ctx.Me.Id,
            }).ToList();
        }

        /// <summary>Ближайшие встречи для дашборда: сегодняшние, начиная с текущего часа, и следующие.</summary>
        public static async Task<List<OrgMeeting>> UpcomingAsync(AppDbContext db, int orgId, int take)
        {
            var now = UserTime.Now;
            var from = now.Date;
            var rows = await db.OrgMeetings.AsNoTracking()
                .Where(m => m.OrganizationId == orgId && m.StartsAt >= from)
                .OrderBy(m => m.StartsAt).Take(take * 3).ToListAsync();
            // Уже закончившиеся сегодняшние встречи не показываем.
            return rows.Where(m => m.StartsAt.AddMinutes(m.DurationMinutes) > now).Take(take).ToList();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(int id, string? title, string? date, string? time, int duration, string? place,
                                              int? departmentId, string? description, string? color, string? back)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();

            var cleanTitle = (title ?? "").Trim();
            if (cleanTitle.Length == 0) return Fail("Назовите встречу", back);
            if (cleanTitle.Length > MaxTitle) return Fail($"Название — не больше {MaxTitle} символов", back);
            var cleanDesc = (description ?? "").Trim();
            if (cleanDesc.Length > MaxDescription) cleanDesc = cleanDesc[..MaxDescription];
            var cleanPlace = (place ?? "").Trim();
            if (cleanPlace.Length > MaxPlace) cleanPlace = cleanPlace[..MaxPlace];
            if (!DateTime.TryParseExact($"{date} {time}", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startsAt))
                return Fail("Укажите дату и время встречи", back);
            if (!Durations.Contains(duration)) duration = 60;
            if (departmentId is int dep && !await Db.OrgDepartments.AnyAsync(d => d.Id == dep && d.OrganizationId == ctx.Org.Id))
                departmentId = null;

            OrgMeeting? meeting;
            if (id > 0)
            {
                meeting = await Db.OrgMeetings.FirstOrDefaultAsync(m => m.Id == id && m.OrganizationId == ctx.Org.Id);
                if (meeting == null) return Fail("Встреча не найдена — возможно, её удалили", back);
                if (meeting.CreatedById != ctx.Me.Id && !ctx.Can("Управлять задачами"))
                    return Fail("Менять встречу может её автор или роль с правом «Управлять задачами»", back);
            }
            else
            {
                if (await Db.OrgMeetings.CountAsync(m => m.OrganizationId == ctx.Org.Id) >= MaxPerOrg)
                    return Fail("В календаре слишком много встреч — удалите старые", back);
                meeting = new OrgMeeting { OrganizationId = ctx.Org.Id, CreatedById = ctx.Me.Id, CreatedAt = DateTime.Now };
                Db.OrgMeetings.Add(meeting);
            }

            meeting.Title = cleanTitle;
            meeting.Description = cleanDesc;
            meeting.Place = cleanPlace;
            meeting.StartsAt = startsAt;
            meeting.DurationMinutes = duration;
            meeting.DepartmentId = departmentId;
            meeting.Color = SafeColor(color);
            Log(ctx, id > 0 ? "MEETING_EDIT" : "MEETING_ADD", $"org={ctx.Org.Id} «{cleanTitle}» {startsAt:dd.MM HH:mm}");
            await Db.SaveChangesAsync();

            return Done(id > 0 ? "Встреча обновлена" : $"Встреча «{cleanTitle}» добавлена на {startsAt.ToString("d MMMM, HH:mm", new CultureInfo("ru-RU"))}",
                $"/Calendar/Index?d={startsAt:yyyy-MM-dd}");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id, string? back)
        {
            var ctx = await ContextAsync();
            if (ctx == null) return NoOrg();
            var meeting = await Db.OrgMeetings.FirstOrDefaultAsync(m => m.Id == id && m.OrganizationId == ctx.Org.Id);
            if (meeting == null) return Fail("Встреча уже удалена", back);
            if (meeting.CreatedById != ctx.Me.Id && !ctx.Can("Управлять задачами"))
                return Fail("Удалить встречу может её автор или роль с правом «Управлять задачами»", back);
            Db.OrgMeetings.Remove(meeting);
            Log(ctx, "MEETING_DELETE", $"org={ctx.Org.Id} «{meeting.Title}»");
            await Db.SaveChangesAsync();
            return Done("Встреча удалена", back);
        }
    }
}
