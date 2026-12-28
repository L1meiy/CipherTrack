using System.Security.Claims;
using CipherTrack.Models;
using CipherTrack.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Controllers;

/// <summary>Колокольчик: история задач, упоминаний и ответов текущей организации.</summary>
[Authorize]
public sealed class NotificationsController(AppDbContext db, ChatService chat) : Controller
{
    private const int Shown = 50;
    private int UserId => int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : 0;

    /// <summary>Записи человека в его нынешней организации: после выхода из неё старые не показываются.</summary>
    public static IQueryable<Notification> Mine(AppDbContext db, int userId) =>
        from n in db.Notifications
        join u in db.Users on n.UserId equals u.Id
        join o in db.Organizations on n.OrganizationId equals o.Id
        where n.UserId == userId && u.OrgCode == o.InviteCode
        select n;

    [HttpGet]
    public async Task<IActionResult> Count() => Json(new { unread = await Mine(db, UserId).CountAsync(n => !n.IsRead) });

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var items = await Mine(db, UserId).AsNoTracking().OrderByDescending(n => n.Id).Take(Shown).ToListAsync();
        if (items.Any(n => n.ChannelId != null))
        {
            // Доступ к каналу могли забрать — тогда и текст из него больше не показываем.
            var access = await chat.GetAccessAsync(UserId);
            var visible = access == null ? new HashSet<int>() : (await chat.GetVisibleChannelsAsync(access))
                .Concat(await chat.GetDirectChannelsAsync(access)).Select(c => c.Id).ToHashSet();
            var hidden = items.Where(n => n.ChannelId is int c && !visible.Contains(c)).Select(n => n.Id).ToList();
            if (hidden.Count > 0)
            {
                await db.Notifications.Where(n => hidden.Contains(n.Id)).ExecuteDeleteAsync();
                items.RemoveAll(n => hidden.Contains(n.Id));
            }
        }
        return Json(new
        {
            unread = await Mine(db, UserId).CountAsync(n => !n.IsRead),
            items = items.Select(n => new { n.Id, n.Kind, n.Title, n.Text, n.Url, n.IsRead, at = UserTime.Iso(n.CreatedAt) })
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
