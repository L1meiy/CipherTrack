using CipherTrack.Hubs;
using CipherTrack.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services;

/// <summary>
/// Напоминания о сроках задач: накануне и в сам день, утром по часам человека. Исполнителю, а если его нет — автору.
/// Бесплатный сервер засыпает, поэтому первая проверка идёт сразу после запуска: пропущенное за сегодня догоняется.
/// </summary>
public sealed class TaskReminders(IServiceScopeFactory scopes, IConfiguration config, IWebHostEnvironment env, ILogger<TaskReminders> log) : BackgroundService
{
    public const int MorningHour = 9;
    private const int KeepDays = 60;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var every = env.IsDevelopment() && int.TryParse(config["REMINDER_SECONDS"], out var s) && s > 0
            ? TimeSpan.FromSeconds(s) : TimeSpan.FromMinutes(30);
        await Task.Delay(every < TimeSpan.FromSeconds(5) ? every : TimeSpan.FromSeconds(5), stoppingToken);
        using var timer = new PeriodicTimer(every);
        do
        {
            try { await RunAsync(DateTime.UtcNow, stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Task reminders failed"); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static TimeZoneInfo ZoneOf(string saved)
    {
        if (UserTime.FindZone(saved) is TimeZoneInfo zone) return zone;
        // Пояс ещё не известен: на своём компьютере — местный, на сервере в UTC — московский.
        return TimeZoneInfo.Local.BaseUtcOffset != TimeSpan.Zero ? TimeZoneInfo.Local : UserTime.FindZone("Europe/Moscow") ?? TimeZoneInfo.Local;
    }

    private async Task RunAsync(DateTime utcNow, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var hub = scope.ServiceProvider.GetRequiredService<IHubContext<ChatHub>>();

        var old = DateTime.Now.AddDays(-KeepDays);
        await db.Notifications.Where(n => n.CreatedAt < old).ExecuteDeleteAsync(ct);

        // Запас в сутки с обеих сторон: у людей в разных поясах «сегодня» разное.
        var from = DateTime.SpecifyKind(utcNow.Date.AddDays(-1), DateTimeKind.Unspecified);
        var to = from.AddDays(4);
        var due = await (
            from t in db.OrgTasks.AsNoTracking()
            join o in db.Organizations.AsNoTracking() on t.OrganizationId equals o.Id
            join u in db.Users.AsNoTracking() on t.AssigneeId ?? t.CreatedById equals u.Id
            where t.Status != "done" && t.DueAt != null && t.DueAt >= @from && t.DueAt < to
                && !u.IsBanned && db.OrgMembers.Any(m => m.UserId == u.Id && m.OrganizationId == o.Id)
            select new { t.Id, t.Title, t.OrganizationId, Org = o.Name, DueAt = t.DueAt!.Value, UserId = u.Id, u.TimeZone }).ToListAsync(ct);

        var plan = new List<Notification>();
        foreach (var t in due)
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, ZoneOf(t.TimeZone));
            var days = (t.DueAt.Date - local.Date).Days;
            if (local.Hour < MorningHour || days is not (0 or 1)) continue;
            plan.Add(new Notification
            {
                UserId = t.UserId, OrganizationId = t.OrganizationId, Kind = "due", TaskId = t.Id,
                Title = days == 0 ? "Срок задачи — сегодня" : "Срок задачи — завтра", Text = t.Title,
                Url = $"/Tasks/Index?open={t.Id}", OnceKey = $"due:{t.Id}:{t.UserId}:{t.DueAt:yyyyMMdd}:{days}",
            });
        }
        if (plan.Count == 0) return;
        var keys = plan.Select(n => n.OnceKey).ToList();
        var sent = (await db.Notifications.AsNoTracking().Where(n => keys.Contains(n.OnceKey)).Select(n => n.OnceKey).ToListAsync(ct)).ToHashSet();
        var orgNames = due.GroupBy(t => t.OrganizationId).ToDictionary(g => g.Key, g => g.First().Org);
        foreach (var n in plan.Where(n => !sent.Contains(n.OnceKey)))
        {
            db.Notifications.Add(n);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { db.ChangeTracker.Clear(); continue; } // вторая копия сервера успела раньше
            var user = hub.Clients.Group(ChatHub.UserGroup(n.UserId));
            await user.SendAsync("task", new { title = n.Title, text = n.Text, url = n.Url, orgId = n.OrganizationId, org = orgNames[n.OrganizationId] }, ct);
            await user.SendAsync("bell", ct);
        }
    }
}
