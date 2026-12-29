using CipherTrack.Controllers;
using CipherTrack.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Hubs
{
    // Таблицы: группа "sheet-{id}" — открытые редакторы. Сами изменения рассылает TablesController.Save.
    public partial class ChatHub
    {
        public static string SheetGroup(int sheetId) => $"sheet-{sheetId}";

        /// <summary>Подписаться на изменения таблицы. Возвращает номер последней правки, чтобы страница догнала пропущенное; -1 — нет доступа.</summary>
        public async Task<int> SheetJoin(int id)
        {
            var sheet = await _chat.Db.OrgSheets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id);
            var access = sheet == null ? null : await _chat.OrgAccessAsync(UserId, sheet.OrganizationId);
            if (sheet == null || access == null || !SheetRights.Of(sheet, access).View) return -1;

            var name = string.IsNullOrWhiteSpace(access.User.Name) ? access.User.Login : access.User.Name;
            var before = _sheets.Enter(new SheetRooms.Seat(Context.ConnectionId, id, UserId, name, access.User.AvatarUrl ?? ""));
            if (before != 0)
            {
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, SheetGroup(before));
                await SheetPeopleAsync(before);
            }
            await Groups.AddToGroupAsync(Context.ConnectionId, SheetGroup(id));
            await SheetPeopleAsync(id);
            // После подписки: правка, сохранённая, пока мы входили, уже видна в номере.
            return await _chat.Db.OrgSheets.Where(s => s.Id == id).Select(s => s.Rev).FirstOrDefaultAsync();
        }

        /// <summary>Коллеги видят, на какой ячейке стоит человек.</summary>
        public async Task SheetCursor(int row, int col)
        {
            var id = _sheets.Move(Context.ConnectionId, row, col);
            if (id != 0) await Clients.OthersInGroup(SheetGroup(id)).SendAsync("sheetCursor", new { id, conn = Context.ConnectionId, row, col });
        }

        private Task SheetPeopleAsync(int id) =>
            Clients.Group(SheetGroup(id)).SendAsync("sheetPeople", new { id, people = _sheets.People(id) });
    }
}
