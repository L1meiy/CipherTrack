namespace CipherTrack.Models;

public class OrgImage
{
    public int Id { get; set; }
    public int OrganizationId { get; set; }
    public int Slot { get; set; } // 0 — обложка, 1…32 — эмодзи.
    public string Name { get; set; } = "";
    public string Mime { get; set; } = "";
    public byte[] Data { get; set; } = [];
}
