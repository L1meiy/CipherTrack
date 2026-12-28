using CipherTrack.Controllers;
using CipherTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services
{
    /// <summary>Полное удаление организации со всеми её данными. Участники остаются без организации.</summary>
    public static class OrgDeletion
    {
        /// <summary>
        /// Удаляет организацию, её каналы, сообщения, фото из чатов, роли, формы, финансы, заявки, токены и подписки.
        /// Вызывать внутри транзакции; SaveChanges выполняет сам. Возвращает число участников, оставшихся без организации.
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

            // Участники остаются без организации; админы платформы, чей «дом» был здесь, теряют снимок этой организации.
            var affected = await db.Users.Where(u => u.OrgCode == code || u.PlatformHomeJson != "").ToListAsync();
            var memberCount = affected.Count(u => u.OrgCode == code);
            foreach (var u in affected)
            {
                var home = PlatformHome.Parse(u.PlatformHomeJson);
                var homeChanged = false;
                if (home != null && home.OrgCode == code)
                {
                    home = new PlatformHome();
                    homeChanged = true;
                }
                if (u.OrgCode == code)
                {
                    if (home != null && !string.IsNullOrWhiteSpace(home.OrgCode))
                    {
                        u.OrgCode = home.OrgCode;
                        u.IsAdmin = home.IsAdmin;
                        u.Role = home.Role ?? "";
                        u.RolesJson = string.IsNullOrWhiteSpace(home.RolesJson) ? "[]" : home.RolesJson;
                    }
                    else
                    {
                        OrgMembership.ClearMembership(u);
                    }
                    u.PlatformHomeJson = "";
                }
                else if (homeChanged)
                {
                    u.PlatformHomeJson = home!.ToJson();
                }
            }

            db.Organizations.Remove(org);
            await db.SaveChangesAsync();
            return memberCount;
        }
    }
}
