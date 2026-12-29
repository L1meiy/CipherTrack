using System.Collections.Concurrent;

namespace CipherTrack.Services;

/// <summary>
/// Кто сейчас открыл таблицу и на какой ячейке стоит. Хранится в памяти сервера:
/// после перезапуска страницы входят заново сами.
/// </summary>
public sealed class SheetRooms
{
    public sealed record Seat(string ConnId, int SheetId, int UserId, string Name, string Avatar, int Row = 0, int Col = 0);

    private readonly ConcurrentDictionary<string, Seat> _seats = new();

    /// <summary>Возвращает таблицу, которую это окно держало открытой до сих пор (0 — никакой).</summary>
    public int Enter(Seat seat)
    {
        var before = Leave(seat.ConnId);
        _seats[seat.ConnId] = seat;
        return before == seat.SheetId ? 0 : before;
    }

    public int Leave(string connId) => _seats.TryRemove(connId, out var seat) ? seat.SheetId : 0;

    /// <summary>Окно перешло на другую ячейку; 0 — оно не в таблице.</summary>
    public int Move(string connId, int row, int col)
    {
        if (!_seats.TryGetValue(connId, out var seat)) return 0;
        _seats.TryUpdate(connId, seat with { Row = row, Col = col }, seat);
        return seat.SheetId;
    }

    public List<Seat> Seats(int sheetId) => _seats.Values.Where(s => s.SheetId == sheetId).OrderBy(s => s.UserId).ThenBy(s => s.ConnId).ToList();
    public object People(int sheetId) => Seats(sheetId).Select(s => new { conn = s.ConnId, userId = s.UserId, name = s.Name, avatar = s.Avatar, row = s.Row, col = s.Col }).ToList();
}
