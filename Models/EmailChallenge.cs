using System.ComponentModel.DataAnnotations;

namespace CipherTrack.Models;

public sealed class EmailChallenge
{
    [Key] public string Email { get; set; } = "";
    public string Ticket { get; set; } = "";
    public string Payload { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime SentAt { get; set; }
    public DateTime ExpiresAt { get; set; }
}
