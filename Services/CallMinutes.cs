namespace CipherTrack.Services;

// Черновик доступен только текущему составу комнаты. Согласие относится к конкретной версии текста.
internal sealed class MinuteDraft
{
    internal Guid Version { get; } = Guid.NewGuid();
    internal string Notes { get; init; } = "";
    internal HashSet<string> Votes { get; } = new();
    internal bool Pending { get; set; }
    internal string Result { get; set; } = "";
}

public sealed partial class CallService
{
    public sealed record MinuteView(Guid Version, string Notes, string[] Votes, int Total, bool Pending, string Result);
    public sealed record MinuteUpdate(string[] Recipients, MinuteView View, bool Generate = false);

    private static MinuteUpdate Snapshot(CallRoom room, bool generate = false)
    {
        var d = room.Minutes;
        return new(room.Peers.Select(p => p.ConnId).ToArray(),
            new(d.Version, d.Notes, d.Votes.ToArray(), room.Peers.Count, d.Pending, d.Result), generate);
    }

    public MinuteUpdate? Minutes(int channelId, string connection, string action, Guid version, string? notes)
    {
        lock (_lock)
        {
            if (!_connRoom.TryGetValue(connection, out var ch) || ch != channelId || !_rooms.TryGetValue(ch, out var room)) return null;
            var d = room.Minutes;
            if (action == "read") return Snapshot(room);
            if (d.Version != version || d.Pending) return null;
            if (action == "edit" && notes != null && notes.Length <= 12000)
            {
                room.Minutes = new() { Notes = notes.Trim() };
                return Snapshot(room);
            }
            if (d.Notes.Length == 0 || d.Result.Length > 0) return null;
            switch (action)
            {
                case "agree": d.Votes.Add(connection); break;
                case "withdraw": d.Votes.Remove(connection); break;
                case "generate" when room.Peers.Count >= 2 && room.Peers.All(p => d.Votes.Contains(p.ConnId)):
                    d.Pending = true;
                    return Snapshot(room, true);
                default: return null;
            }
            return Snapshot(room);
        }
    }

    public MinuteUpdate? FinishMinutes(int channelId, Guid version, string result)
    {
        lock (_lock)
        {
            if (!_rooms.TryGetValue(channelId, out var room) || room.Minutes.Version != version) return null;
            room.Minutes.Pending = false;
            room.Minutes.Result = result;
            return Snapshot(room);
        }
    }
}
