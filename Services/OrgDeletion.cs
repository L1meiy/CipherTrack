using CipherTrack.Controllers;
using CipherTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services
{
    /// <summary>Полное удаление организации со всеми её данными. У участников открывается другая их организация, если она есть.</summary>
    public static class OrgDeletion
    {
        /// <summary>
        /// Удаляет организацию, её каналы, сообщения, фото из чатов, роли, формы, финансы, заявки, токены и подписки.
        /// Вызывать внутри транзакции; SaveChanges выполняет сам. Возвращает число участников удалённой организации.
        /// </summary>
        public static async Task<int> DeleteAsync(AppDbContext db, Organization org)
        {
            var id = org.Id;
            var code = org.InviteCode;

            var channelIds = await db.Channels.Where(c => c.OrganizationId == id).Select(c => c.Id).ToListAsync();
            if (channelIds.Count > 0)
            {
                await db.StoredFiles.Where(f => f.ChannelId != null && channelIds.Contains(f.ChannelId.Value)).ExecuteDeleteAsync();
                await db.ChannelReads.Where(r => channelIds.Contains(r.ChannelId)).ExecuteDeleteAsync();
            }
            await db.MessageReactions.Where(r => db.ChatMessages.Any(m => m.Id == r.MessageId && m.Channel!.OrganizationId == id)).ExecuteDeleteAsync();
            await db.Notifications.Where(n => n.OrganizationId == id).ExecuteDeleteAsync();
            await db.ChatMessages.Where(x => x.Channel!.OrganizationId == id).ExecuteDeleteAsync();
            await db.Channels.Where(c => c.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgRoles.Where(r => r.OrganizationId == id).ExecuteDeleteAsync();
            await db.FormResponses.Where(r => r.Form!.OrganizationId == id).ExecuteDeleteAsync();
            await db.Forms.Where(f => f.OrganizationId == id).ExecuteDeleteAsync();
            await db.FormTypes.Where(f => f.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgTransactions.Where(t => t.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgJoinRequests.Where(r => r.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgAccessTokens.Where(t => t.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgSubscriptions.Where(s => s.OrganizationId == id).ExecuteDeleteAsync();
            await db.Payments.Where(p => p.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgTasks.Where(t => t.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgProjects.Where(p => p.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgDepartments.Where(d => d.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgMeetings.Where(m => m.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgImages.Where(i => i.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgDocuments.Where(d => d.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgBudgets.Where(b => b.OrganizationId == id).ExecuteDeleteAsync();
            await db.OrgSheetCells.Where(c => db.OrgSheets.Any(s => s.Id == c.SheetId && s.OrganizationId == id)).ExecuteDeleteAsync();
            await db.OrgSheets.Where(s => s.OrganizationId == id).ExecuteDeleteAsync();
            // Журнал остаётся у авторов и у администрации платформы, но организации больше нет.
            await db.Logs.Where(l => l.OrganizationId == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.OrganizationId, (int?)null));
            var memberCount = await db.OrgMembers.Where(m => m.OrganizationId == id).ExecuteDeleteAsync();

            // У кого была открыта эта организация, откроется последняя из остальных. Админы платформы, которые пришли
            // сюда с просмотром, вернутся в свою; чей «дом» был здесь — потеряют его.
            var affected = await db.Users.Where(u => u.OrgCode == code || u.PlatformHomeJson != "").ToListAsync();
            foreach (var u in affected)
            {
                var home = PlatformHome.Parse(u.PlatformHomeJson);
                if (u.OrgCode == code) await Memberships.LeaveInspectionAsync(db, u, home, id);
                else if (home?.OrgCode == code) u.PlatformHomeJson = new PlatformHome().ToJson();
            }

            db.Organizations.Remove(org);
            await db.SaveChangesAsync();
            return memberCount;
        }
    }
}
