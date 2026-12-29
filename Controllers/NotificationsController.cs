using System.Security.Claims;
using CipherTrack.Hubs;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers;

/// <summary>Колокольчик: история задач, упоминаний и ответов из всех организаций человека.</summary>
[Authorize]
public sealed class NotificationsController(AppDbContext db, ChatService chat) : Controller
{
    private const int Shown = 50;
    private int UserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

    /// <summary>Записи из организаций, где человек состоит сейчас: после выхода старые не показываются.</summary>
    public static IQueryable<Notification> Mine(AppDbContext db, int userId) =>
        db.Notifications.Where(n => n.UserId == userId && db.OrgMembers.Any(m => m.UserId == userId && m.OrganizationId == n.OrganizationId));

    [HttpGet]
    public async Task<IActionResult> Count() => Json(new { unread = await Mine(db, UserId).CountAsync(n => !n.IsRead) });

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var items = await Mine(db, UserId).AsNoTracking().OrderByDescending(n => n.Id).Take(Shown).ToListAsync();
        foreach (var org in items.Where(n => n.ChannelId != null).GroupBy(n => n.OrganizationId).ToList())
        {
            // Доступ к каналу могли забрать — тогда и текст из него больше не показываем.
            var access = await chat.OrgAccessAsync(UserId, org.Key);
            var visible = access == null ? new HashSet<int>() : (await chat.GetVisibleChannelsAsync(access))
                .Concat(await chat.GetDirectChannelsAsync(access)).Select(c => c.Id).ToHashSet();
            var hidden = org.Where(n => !visible.Contains(n.ChannelId!.Value)).Select(n => n.Id).ToList();
            if (hidden.Count > 0)
            {
                await db.Notifications.Where(n => hidden.Contains(n.Id)).ExecuteDeleteAsync();
                items.RemoveAll(n => hidden.Contains(n.Id));
            }
        }
        // Запись из другой организации подписана её названием, а ссылка сначала откроет эту организацию.
        var open = HttpContext.Items[OrgSwitch.ItemKey] as int? ?? 0;
        var others = items.Select(n => n.OrganizationId).Where(id => id != open).Distinct().ToList();
        var names = others.Count == 0 ? new() : await db.Organizations.AsNoTracking().Where(o => others.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name);
        return Json(new
        {
            unread = await Mine(db, UserId).CountAsync(n => !n.IsRead),
            items = items.Select(n => new
            {
                n.Id, n.Kind, n.Title, n.Text, n.IsRead, at = UserTime.Iso(n.CreatedAt),
                org = names.GetValueOrDefault(n.OrganizationId, ""),
                url = names.ContainsKey(n.OrganizationId) ? OrgSwitch.Link(n.OrganizationId, n.Url) : n.Url
            })
        });
    }

    /// <summary>Отметить прочитанным: одно (id) или все (id = 0).</summary>
    [HttpPost]
    public async Task<IActionResult> Read(int id)
    {
        var me = UserId;
        await db.Notifications.Where(n => n.UserId == me && !n.IsRead && (id == 0 || n.Id == id))
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true));
        return await Count();
    }
}
