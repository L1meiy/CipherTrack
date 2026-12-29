using CipherTrack.Controllers;
using CipherTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services;

/// <summary>
/// Человек может состоять в нескольких организациях. Членство хранится в OrgMember, а поля User
/// (OrgCode, IsAdmin, Role…) — копия для той организации, которая открыта сейчас. Копию обновляют
/// <see cref="Open"/> при переключении и проверка сессии на каждом запросе (<see cref="RefreshAsync"/>),
/// поэтому права всегда меняются в OrgMember, а не в User.
/// </summary>
public static class Memberships
{
    public const int MaxTotal = 50, MaxOwned = 10;

    /// <summary>
    /// Участники организации: профиль и роль именно в ней, какая бы организация ни была открыта у человека.
    /// Администратор платформы в режиме просмотра участником не считается. Объекты только для чтения.
    /// </summary>
    public static IQueryable<User> Members(this AppDbContext db, int orgId) =>
        db.OrgMembers.AsNoTracking().Where(m => m.OrganizationId == orgId).Select(m => new User
        {
            Id = m.UserId,
            Name = m.User!.Name,
            Login = m.User.Login,
            Email = m.User.Email,
            AvatarUrl = m.User.AvatarUrl,
            BannerColor = m.User.BannerColor,
            Status = m.User.Status,
            StatusUntil = m.User.StatusUntil,
            PresenceMode = m.User.PresenceMode,
            IsPlatformAdmin = m.User.IsPlatformAdmin,
            IsBanned = m.User.IsBanned,
            ProUntil = m.User.ProUntil,
            NameStyle = m.User.NameStyle,
            TimeZone = m.User.TimeZone,
            CreatedAt = m.User.CreatedAt,
            IsAdmin = m.IsAdmin,
            Role = m.Role,
            RolesJson = m.RolesJson,
            ExtraPermsJson = m.ExtraPermsJson,
            DepartmentId = m.DepartmentId,
        });

    public static Task<OrgMember?> FindAsync(AppDbContext db, int userId, int orgId, CancellationToken ct = default) =>
        db.OrgMembers.FirstOrDefaultAsync(m => m.UserId == userId && m.OrganizationId == orgId, ct);

    /// <summary>Открывает организацию: права этого членства копируются в профиль.</summary>
    public static void Open(User user, Organization org, OrgMember member)
    {
        user.OrgCode = org.InviteCode;
        user.IsAdmin = member.IsAdmin;
        user.Role = member.Role;
        user.RolesJson = member.RolesJson;
        user.ExtraPermsJson = member.ExtraPermsJson;
        user.DepartmentId = member.DepartmentId;
        user.PlatformHomeJson = "";
        member.OpenedAt = DateTime.Now;
    }

    /// <summary>Открывает последнюю из остальных организаций человека; нет других — профиль без организации.</summary>
    public static async Task<Organization?> OpenLastAsync(AppDbContext db, User user, int exceptOrgId = 0)
    {
        var next = await db.OrgMembers.Include(m => m.Organization)
            .Where(m => m.UserId == user.Id && m.OrganizationId != exceptOrgId)
            .OrderByDescending(m => m.OpenedAt).ThenByDescending(m => m.Id)
            .FirstOrDefaultAsync();
        user.PlatformHomeJson = "";
        if (next?.Organization == null)
        {
            OrgMembership.ClearMembership(user);
            return null;
        }
        Open(user, next.Organization, next);
        return next.Organization;
    }

    /// <summary>
    /// Делает человека участником с ролью по умолчанию. open — сразу открыть организацию; если у человека
    /// не открыта никакая, она откроется в любом случае. Возвращает причину отказа или null.
    /// Вызывать внутри транзакции: при отказе её нужно откатить.
    /// </summary>
    public static async Task<string?> JoinAsync(AppDbContext db, User user, Organization org, bool open)
    {
        if (await BlockReasonAsync(db, user, org.Id) is string blocked) return blocked;

        var role = await OrgMembership.DefaultRoleAsync(db, org);
        var member = new OrgMember
        {
            UserId = user.Id, OrganizationId = org.Id, Role = role,
            RolesJson = role.Length > 0 ? System.Text.Json.JsonSerializer.Serialize(new[] { role }) : "[]",
        };
        db.OrgMembers.Add(member);
        var inspecting = !string.IsNullOrWhiteSpace(user.PlatformHomeJson);
        if (!inspecting && (open || string.IsNullOrWhiteSpace(user.OrgCode))) Open(user, org, member);
        db.Logs.Add(new Log { Action = "JOIN_ORG", Details = $"org={org.Id}", UserId = user.Id, OrganizationId = org.Id });
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            // Два одновременных вступления: второе упёрлось в уникальную пару «человек — организация».
            db.ChangeTracker.Clear();
            return $"Вы уже состоите в «{org.Name}»";
        }

        await db.OrgJoinRequests.Where(r => r.UserId == user.Id && r.OrganizationId == org.Id && r.Status == "pending")
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, "approved").SetProperty(r => r.ReviewedAt, (DateTime?)DateTime.Now));
        return null;
    }

    /// <summary>Почему человек не может вступить в эту организацию (0 — в любую); null — может.</summary>
    public static async Task<string?> BlockReasonAsync(AppDbContext db, User user, int orgId = 0)
    {
        if (user.IsBanned) return "Аккаунт заблокирован";
        var mine = await db.OrgMembers.AsNoTracking().Where(m => m.UserId == user.Id).Select(m => m.OrganizationId).ToListAsync();
        if (mine.Contains(orgId)) return "Вы уже состоите в этой организации";
        return mine.Count >= MaxTotal ? $"Можно состоять не больше чем в {MaxTotal} организациях. Сначала выйдите из какой-нибудь" : null;
    }

    /// <summary>Почему нельзя создать ещё одну организацию; null — можно.</summary>
    public static async Task<string?> CreateBlockReasonAsync(AppDbContext db, User user)
    {
        if (await BlockReasonAsync(db, user) is string blocked) return blocked;
        return await db.Organizations.CountAsync(o => o.OwnerId == user.Id) >= MaxOwned
            ? $"У одного человека может быть не больше {MaxOwned} своих организаций" : null;
    }

    /// <summary>
    /// Убирает человека из организации. Если она была открыта, открывается последняя из остальных.
    /// SaveChanges делает вызывающий код.
    /// </summary>
    public static async Task RemoveAsync(AppDbContext db, User user, Organization org)
    {
        var member = await FindAsync(db, user.Id, org.Id);
        if (member != null) db.OrgMembers.Remove(member);
        await db.OrgDepartments.Where(d => d.OrganizationId == org.Id && d.HeadId == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.HeadId, (int?)null));

        // Админ платформы смотрит чужую организацию: меняется только то, куда он вернётся.
        if (!string.IsNullOrWhiteSpace(user.PlatformHomeJson))
        {
            if (PlatformHome.Parse(user.PlatformHomeJson)?.OrgCode == org.InviteCode)
                user.PlatformHomeJson = new PlatformHome().ToJson();
            return;
        }
        if (user.OrgCode == org.InviteCode) await OpenLastAsync(db, user, org.Id);
    }

    /// <summary>
    /// Возврат в свою организацию: у администратора платформы — туда, откуда он ушёл смотреть чужую,
    /// у остальных (организацию удалили) — в последнюю из оставшихся.
    /// </summary>
    public static async Task LeaveInspectionAsync(AppDbContext db, User user, PlatformHome? home, int exceptOrgId = 0)
    {
        var org = string.IsNullOrWhiteSpace(home?.OrgCode) ? null
            : await db.Organizations.FirstOrDefaultAsync(o => o.InviteCode == home.OrgCode && o.Id != exceptOrgId);
        var member = org == null ? null : await FindAsync(db, user.Id, org.Id);
        if (org != null && member != null) Open(user, org, member);
        else await OpenLastAsync(db, user, exceptOrgId);
    }

    /// <summary>
    /// Права открытой организации могли измениться (выдали роль, исключили, удалили организацию).
    /// Приводит копию в профиле к OrgMember. Вызывается, когда проверка сессии нашла расхождение.
    /// </summary>
    public static async Task<User?> RefreshAsync(AppDbContext db, int userId)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null || !string.IsNullOrWhiteSpace(user.PlatformHomeJson) || string.IsNullOrWhiteSpace(user.OrgCode)) return user;
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.InviteCode == user.OrgCode);
        var member = org == null ? null : await FindAsync(db, userId, org.Id);
        if (org != null && member == null && org.OwnerId == userId)
        {
            // Владелец без записи о членстве — организацию создала прошлая версия во время обновления сервера.
            member = new OrgMember { UserId = userId, OrganizationId = org.Id, IsAdmin = true, Role = user.Role, RolesJson = user.RolesJson, ExtraPermsJson = user.ExtraPermsJson, DepartmentId = user.DepartmentId };
            db.OrgMembers.Add(member);
        }
        if (org != null && member != null) Open(user, org, member);
        else await OpenLastAsync(db, user);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); } // соседний запрос успел сделать то же самое
        return user;
    }

    /// <summary>Членства из прошлых версий, где организация у человека была одна и хранилась в профиле.</summary>
    public static void Backfill(AppDbContext db)
    {
        db.Database.ExecuteSqlRaw("""
            INSERT INTO "OrgMembers" ("UserId", "OrganizationId", "IsAdmin", "Role", "RolesJson", "ExtraPermsJson", "DepartmentId", "JoinedAt", "OpenedAt")
            SELECT u."Id", o."Id", u."IsAdmin", u."Role", u."RolesJson", u."ExtraPermsJson", u."DepartmentId", u."CreatedAt", u."CreatedAt"
            FROM "Users" u JOIN "Organizations" o ON o."InviteCode" = u."OrgCode"
            WHERE u."PlatformHomeJson" = '' AND NOT EXISTS (
                SELECT 1 FROM "OrgMembers" m WHERE m."UserId" = u."Id" AND m."OrganizationId" = o."Id")
            """);

        // Администраторы платформы, которые сейчас смотрят чужую организацию: их собственное членство лежит в снимке.
        foreach (var user in db.Users.AsNoTracking().Where(u => u.PlatformHomeJson != "").ToList())
        {
            var home = PlatformHome.Parse(user.PlatformHomeJson);
            var org = string.IsNullOrWhiteSpace(home?.OrgCode) ? null : db.Organizations.AsNoTracking().FirstOrDefault(o => o.InviteCode == home.OrgCode);
            if (home == null || org == null || db.OrgMembers.Any(m => m.UserId == user.Id && m.OrganizationId == org.Id)) continue;
            db.OrgMembers.Add(new OrgMember
            {
                UserId = user.Id, OrganizationId = org.Id, IsAdmin = home.IsAdmin, Role = home.Role ?? "",
                RolesJson = string.IsNullOrWhiteSpace(home.RolesJson) ? "[]" : home.RolesJson,
            });
        }
        db.SaveChanges();
    }
}
