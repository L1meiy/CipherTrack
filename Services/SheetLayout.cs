using System.Text.Json;

namespace CipherTrack.Services;

/// <summary>
/// Порядок строк и столбцов таблицы: {"rows":[id…],"cols":[[id,ширина]…],"fr":закреплено строк,"fc":закреплено столбцов}.
/// Номера у строк и столбцов постоянные, поэтому вставка строки не сбивает правку, которую в это время делает коллега.
/// Браузер присылает не готовый порядок, а действия; те же правила повторяет applyOp в wwwroot/js/formula.js.
/// </summary>
public sealed class SheetLayout
{
    public const int MaxRows = 5000, MaxCols = 100, MinWidth = 40, MaxWidth = 600, DefaultWidth = 110, MaxFrozenRows = 20, MaxFrozenCols = 10;

    public List<int> Rows { get; private set; } = new();
    public List<(int Id, int Width)> Cols { get; private set; } = new();
    public int FrozenRows { get; private set; }
    public int FrozenCols { get; private set; }
    /// <summary>Что удаляли действия Apply — даже если то же действие потом вернуло строку: её ячейки начинаются с чистого листа.</summary>
    public HashSet<int> GoneRows { get; } = new();
    public HashSet<int> GoneCols { get; } = new();

    /// <summary>Новая таблица: строки 1…rows и столбцы 1…widths.Count.</summary>
    public static SheetLayout New(int rows, IReadOnlyList<int> widths, int frozenRows = 0, int frozenCols = 0)
    {
        var layout = new SheetLayout
        {
            Rows = Enumerable.Range(1, Math.Clamp(rows, 1, MaxRows)).ToList(),
            Cols = widths.Take(MaxCols).Select((w, i) => (i + 1, Clamp(w))).ToList(),
        };
        if (layout.Cols.Count == 0) layout.Cols.Add((1, DefaultWidth));
        layout.Freeze(frozenRows, frozenCols);
        return layout;
    }

    public static SheetLayout Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new SheetLayout
        {
            Rows = Ids(root.GetProperty("rows")),
            Cols = Columns(root.GetProperty("cols")),
            FrozenRows = root.GetProperty("fr").GetInt32(),
            FrozenCols = root.GetProperty("fc").GetInt32(),
        };
    }

    public string ToJson() => JsonSerializer.Serialize(new { rows = Rows, cols = Cols.Select(c => new[] { c.Id, c.Width }), fr = FrozenRows, fc = FrozenCols });

    /// <summary>Контрольная сумма: браузер сверяет её со своей и перечитывает таблицу, если порядок разошёлся.</summary>
    public int Checksum()
    {
        unchecked
        {
            var hash = 2166136261;
            void Mix(int value) => hash = (hash ^ (uint)value) * 16777619;
            Mix(Rows.Count);
            foreach (var row in Rows) Mix(row);
            foreach (var (id, width) in Cols) { Mix(id); Mix(width); }
            Mix(FrozenRows);
            Mix(FrozenCols);
            return (int)hash;
        }
    }

    /// <summary>
    /// Выполняет действия по порядку. Возвращает причину отказа (лимиты) или null.
    /// Непонятные данные — FormatException: их присылает не наша страница.
    /// </summary>
    public string? Apply(JsonElement ops)
    {
        foreach (var op in ops.EnumerateArray())
        {
            switch (op[0].GetString())
            {
                case "ir": // вставить строки [_, перед какой (0 — в конец), [номера]]
                {
                    var fresh = Ids(op[2]).Except(Rows).ToList();
                    if (Rows.Count + fresh.Count > MaxRows) return $"В таблице может быть не больше {MaxRows} строк";
                    var at = Rows.IndexOf(op[1].GetInt32());
                    if (at < 0) at = Rows.Count;
                    Rows.InsertRange(at, fresh);
                    if (at < FrozenRows) FrozenRows += fresh.Count;
                    break;
                }
                case "ic": // вставить столбцы [_, перед каким, [[номер, ширина]]]
                {
                    var known = Cols.Select(c => c.Id).ToHashSet();
                    var fresh = Columns(op[2]).Where(c => known.Add(c.Id)).ToList();
                    if (Cols.Count + fresh.Count > MaxCols) return $"В таблице может быть не больше {MaxCols} столбцов";
                    var before = op[1].GetInt32();
                    var at = Cols.FindIndex(c => c.Id == before);
                    if (at < 0) at = Cols.Count;
                    Cols.InsertRange(at, fresh);
                    if (at < FrozenCols) FrozenCols += fresh.Count;
                    break;
                }
                case "dr": // удалить строки
                {
                    var gone = Ids(op[1]).ToHashSet();
                    FrozenRows -= Rows.Take(FrozenRows).Count(gone.Contains);
                    GoneRows.UnionWith(Rows.Where(gone.Contains));
                    Rows.RemoveAll(gone.Contains);
                    break;
                }
                case "dc": // удалить столбцы
                {
                    var gone = Ids(op[1]).ToHashSet();
                    FrozenCols -= Cols.Take(FrozenCols).Count(c => gone.Contains(c.Id));
                    GoneCols.UnionWith(Cols.Select(c => c.Id).Where(gone.Contains));
                    Cols.RemoveAll(c => gone.Contains(c.Id));
                    break;
                }
                case "w": // ширина столбца
                {
                    var id = op[1].GetInt32();
                    var at = Cols.FindIndex(c => c.Id == id);
                    if (at >= 0) Cols[at] = (id, Clamp(op[2].GetInt32()));
                    break;
                }
                case "fz": // закрепить первые строки и столбцы
                    Freeze(op[1].GetInt32(), op[2].GetInt32());
                    break;
                case "or": // новый порядок перечисленных строк на тех же местах
                {
                    var places = Rows.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
                    var ids = Ids(op[1]).Where(places.ContainsKey).ToList();
                    var slots = ids.Select(id => places[id]).Order().ToList();
                    for (var i = 0; i < ids.Count; i++) Rows[slots[i]] = ids[i];
                    break;
                }
                default:
                    throw new FormatException("Unknown sheet operation");
            }
            FrozenRows = Math.Min(FrozenRows, Rows.Count);
            FrozenCols = Math.Min(FrozenCols, Cols.Count);
        }
        return Rows.Count == 0 || Cols.Count == 0 ? "В таблице должна остаться хотя бы одна строка и один столбец" : null;
    }

    private void Freeze(int rows, int cols)
    {
        FrozenRows = Math.Clamp(rows, 0, Math.Min(MaxFrozenRows, Rows.Count));
        FrozenCols = Math.Clamp(cols, 0, Math.Min(MaxFrozenCols, Cols.Count));
    }

    private static int Clamp(int width) => Math.Clamp(width, MinWidth, MaxWidth);
    private static List<int> Ids(JsonElement list) => list.EnumerateArray().Select(x => x.GetInt32()).Where(id => id > 0).Distinct().ToList();
    private static List<(int Id, int Width)> Columns(JsonElement list) =>
        list.EnumerateArray().Select(c => (Id: c[0].GetInt32(), Clamp(c[1].GetInt32()))).Where(c => c.Id > 0).ToList();
}
