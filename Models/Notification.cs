namespace CipherTrack.Models;

/// <summary>Запись колокольчика: остаётся в истории, даже если человек был не в сети.</summary>
public sealed class Notification
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int OrganizationId { get; set; }
    /// <summary>task | due | mention | reply</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public string Url { get; set; } = "";
    public int? TaskId { get; set; }
    public int? ChannelId { get; set; }
    public int? MessageId { get; set; }
    /// <summary>Корень треда, если событие произошло в треде.</summary>
    public int? ThreadId { get; set; }
    /// <summary>Напоминания о сроке: уникальный ключ не даёт напомнить дважды даже после перезапуска.</summary>
    public string? OnceKey { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>Реакция на сообщение. Emoji — символ или «:имя:» из набора организации.</summary>
public sealed class MessageReaction
{
    public int Id { get; set; }
    public int MessageId { get; set; }
    public int UserId { get; set; }
    public string Emoji { get; set; } = "";
}
