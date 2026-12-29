namespace CipherTrack.Models;

/// <summary>
/// Членство человека в организации: их может быть несколько. Это основной источник прав.
/// Одноимённые поля User — копия членства в той организации, которая открыта сейчас (см. Services/Memberships).
/// </summary>
public class OrgMember
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public int OrganizationId { get; set; }
    public Organization? Organization { get; set; }
    public bool IsAdmin { get; set; }
    public string Role { get; set; } = "";
    public string RolesJson { get; set; } = "[]";
    public string ExtraPermsJson { get; set; } = "[]";
    public int? DepartmentId { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.Now;
    /// <summary>Когда человек последний раз открывал организацию: после выхода из одной откроется последняя из остальных.</summary>
    public DateTime OpenedAt { get; set; } = DateTime.Now;
}
