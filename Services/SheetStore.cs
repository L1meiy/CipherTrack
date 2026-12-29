using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CipherTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace CipherTrack.Services;

/// <summary>Ячейка в запросе: номер строки, номер столбца, значение, оформление. Пустые значение и оформление — очистить.</summary>
public sealed record SheetCellEdit(int Row, int Col, string Value, string Style);

/// <summary>Итог сохранения: новый номер правки и контрольная сумма порядка — либо причина отказа.</summary>
public sealed record SheetSaved(int Rev, int Checksum, string? Error = null);

/// <summary>Хранение таблиц организации. Формулы считает браузер, сервер хранит их как есть.</summary>
public static partial class SheetStore
{
    public const int MaxSheets = 200, MaxCells = 40_000, MaxValue = 4000, MaxName = 80;
    public const int MaxSize = 2_000_000;
    /// <summary>Сколько знаков во всех таблицах организации. База у сервера общая и небольшая.</summary>
    public const long MaxOrgSize = 20_000_000;
    /// <summary>Правок в одном запросе: столько не наберёт ни один человек, но разбор такого запроса серверу ещё по силам.</summary>
    private const int MaxOps = 5000, MaxEdits = 200_000;
    private const int Chunk = 400;
    private static readonly string TooManyCells = $"В таблице может быть не больше {MaxCells / 1000} 000 заполненных ячеек";

    // Правки одной таблицы идут по очереди; разные таблицы почти всегда попадают на разные замки.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    [GeneratedRegex("^[a-z0-9;₽$€£₴₸¥]{0,60}$")]
    private static partial Regex StylePattern();

    public static string CleanName(string? name)
    {
        // Невидимые знаки направления текста перевернули бы соседние слова в списке.
        var clean = Regex.Replace(Regex.Replace(name ?? "", @"[\u200B\u200E\u200F\u202A-\u202E\u2060-\u2069\uFEFF]", ""), @"[\p{Cc}\s]+", " ").Trim();
        return Cut(clean, MaxName);
    }

    /// <summary>Первые знаки строки; эмодзи на границе не делится пополам — половинку база не примет.</summary>
    public static string Cut(string text, int max) =>
        text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)].TrimEnd();

    /// <summary>Разбирает [[строка, столбец, значение, оформление], …]. Повтор одной ячейки — остаётся последнее.</summary>
    public static List<SheetCellEdit> ReadCells(JsonElement cells)
    {
        if (cells.GetArrayLength() > MaxEdits) throw new SheetLimitException("Слишком много изменений за один раз");
        var edits = new Dictionary<(int, int), SheetCellEdit>();
        foreach (var c in cells.EnumerateArray())
        {
            var value = (c[2].GetString() ?? "").Replace("\0", "");
            var style = c[3].GetString() ?? "";
            if (value.Length > MaxValue) throw new SheetLimitException($"В одной ячейке может быть не больше {MaxValue} знаков");
            if (!StylePattern().IsMatch(style)) throw new FormatException("Unknown cell style");
            edits[(c[0].GetInt32(), c[1].GetInt32())] = new SheetCellEdit(c[0].GetInt32(), c[1].GetInt32(), value, style);
        }
        return edits.Values.ToList();
    }

    public static async Task<SheetSaved> SaveAsync(AppDbContext db, int sheetId, int userId, JsonElement ops, List<SheetCellEdit> cells)
    {
        var gate = Gates[sheetId % Gates.Length];
        await gate.WaitAsync();
        try
        {
            for (var attempt = 0; attempt < 5; attempt++)
                if (await TrySaveAsync(db, sheetId, userId, ops, cells) is SheetSaved saved) return saved;
            return new SheetSaved(0, 0, "Таблицу сейчас меняют с другого сервера. Повторите через минуту");
        }
        finally { gate.Release(); }
    }

    /// <summary>null — между чтением и записью таблицу изменил другой процесс (так бывает при обновлении сервера), нужно повторить.</summary>
    private static async Task<SheetSaved?> TrySaveAsync(AppDbContext db, int sheetId, int userId, JsonElement ops, List<SheetCellEdit> cells)
    {
        var sheet = await db.OrgSheets.AsNoTracking().Where(s => s.Id == sheetId)
            .Select(s => new { s.OrganizationId, s.Rev, s.LayoutJson, s.Size }).FirstOrDefaultAsync();
        if (sheet == null) return new SheetSaved(0, 0, "Таблицу удалили");

        var layout = SheetLayout.Parse(sheet.LayoutJson);
        var moved = ops.GetArrayLength() > 0;
        if (ops.GetArrayLength() > MaxOps) return new SheetSaved(0, 0, "Слишком много изменений за один раз");
        if (moved && layout.Apply(ops) is string refusal) return new SheetSaved(0, 0, refusal);
        var rows = layout.Rows.ToHashSet();
        var cols = layout.Cols.Select(c => c.Id).ToHashSet();

        await using var tx = await db.Database.BeginTransactionAsync();
        var now = DateTime.Now;
        // Первая команда берёт строку таблицы под замок: чужая правка или удаление дождутся конца.
        var taken = await db.OrgSheets.Where(s => s.Id == sheetId && s.Rev == sheet.Rev).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.Rev, s => s.Rev + 1).SetProperty(s => s.UpdatedById, userId).SetProperty(s => s.UpdatedAt, now));
        if (taken == 0) return null;

        // Именно List: Contains у массива C# превращает в операцию со Span, которую EF перевести не может.
        foreach (var gone in layout.GoneRows.Chunk(1000).Select(part => part.ToList()))
            await db.OrgSheetCells.Where(c => c.SheetId == sheetId && gone.Contains(c.RowId)).ExecuteDeleteAsync();
        var goneCols = layout.GoneCols.ToList();
        if (goneCols.Count > 0)
            await db.OrgSheetCells.Where(c => c.SheetId == sheetId && goneCols.Contains(c.ColId)).ExecuteDeleteAsync();

        // Ячейку удалённой коллегой строки сохранять некуда.
        await WriteAsync(db, sheetId, cells.Where(c => rows.Contains(c.Row) && cols.Contains(c.Col)));

        var total = await db.OrgSheetCells.Where(c => c.SheetId == sheetId).GroupBy(_ => 1)
            .Select(g => new { Cells = g.Count(), Size = g.Sum(c => c.Value.Length + c.Style.Length) }).FirstOrDefaultAsync();
        var (count, size) = (total?.Cells ?? 0, total?.Size ?? 0);
        if (count > MaxCells) return new SheetSaved(0, 0, TooManyCells);
        if (size > sheet.Size && await SizeRefusalAsync(db, sheet.OrganizationId, sheetId, size) is string full) return new SheetSaved(0, 0, full);
        var json = layout.ToJson();
        var row = db.OrgSheets.Where(s => s.Id == sheetId);
        if (moved) await row.ExecuteUpdateAsync(u => u.SetProperty(s => s.Cells, count).SetProperty(s => s.Size, size).SetProperty(s => s.LayoutJson, json));
        else await row.ExecuteUpdateAsync(u => u.SetProperty(s => s.Cells, count).SetProperty(s => s.Size, size));
        await tx.CommitAsync();
        return new SheetSaved(sheet.Rev + 1, layout.Checksum());
    }

    /// <summary>Новая таблица с готовым содержимым: пустая, из шаблона, из файла Excel. Возвращает отказ или id.</summary>
    public static async Task<(int Id, string? Error)> CreateAsync(AppDbContext db, int orgId, int userId, string name, string access, SheetLayout layout, List<SheetCellEdit> cells)
    {
        var rows = layout.Rows.ToHashSet();
        var cols = layout.Cols.Select(c => c.Id).ToHashSet();
        cells = cells.Where(c => rows.Contains(c.Row) && cols.Contains(c.Col) && (c.Value.Length > 0 || c.Style.Length > 0)).ToList();
        if (cells.Count > MaxCells) return (0, TooManyCells);
        if (await db.OrgSheets.CountAsync(s => s.OrganizationId == orgId) >= MaxSheets) return (0, $"В организации может быть не больше {MaxSheets} таблиц. Удалите ненужные");
        var size = cells.Sum(c => c.Value.Length + c.Style.Length);
        if (await SizeRefusalAsync(db, orgId, 0, size) is string full) return (0, full);

        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync() : null;
        var sheet = new OrgSheet
        {
            OrganizationId = orgId, Name = name, Access = access, LayoutJson = layout.ToJson(), Rev = 1,
            Cells = cells.Count, Size = size, CreatedById = userId, UpdatedById = userId,
        };
        db.OrgSheets.Add(sheet);
        await db.SaveChangesAsync();
        await WriteAsync(db, sheet.Id, cells);
        if (tx != null) await tx.CommitAsync();
        return (sheet.Id, null);
    }

    public static async Task DeleteAsync(AppDbContext db, int sheetId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.OrgSheets.Where(s => s.Id == sheetId).ExecuteDeleteAsync();
        await db.OrgSheetCells.Where(c => c.SheetId == sheetId).ExecuteDeleteAsync();
        await tx.CommitAsync();
    }

    private static async Task<string?> SizeRefusalAsync(AppDbContext db, int orgId, int sheetId, int size)
    {
        if (size > MaxSize) return "В таблице слишком много текста. Разделите её на несколько";
        var others = await db.OrgSheets.Where(s => s.OrganizationId == orgId && s.Id != sheetId).SumAsync(s => (long)s.Size);
        return others + size > MaxOrgSize ? "В таблицах организации закончилось место. Удалите ненужные" : null;
    }

    private static async Task WriteAsync(AppDbContext db, int sheetId, IEnumerable<SheetCellEdit> cells)
    {
        var byKind = cells.ToLookup(c => c.Value.Length == 0 && c.Style.Length == 0);
        foreach (var part in byKind[true].Chunk(Chunk))
        {
            var sql = new StringBuilder($"DELETE FROM \"OrgSheetCells\" WHERE \"SheetId\" = {sheetId} AND (\"RowId\", \"ColId\") IN (VALUES ");
            sql.AppendJoin(',', part.Select(c => $"({c.Row},{c.Col})")).Append(')');
            await db.Database.ExecuteSqlRawAsync(sql.ToString());
        }
        foreach (var part in byKind[false].Chunk(Chunk))
        {
            var sql = new StringBuilder("INSERT INTO \"OrgSheetCells\" (\"SheetId\", \"RowId\", \"ColId\", \"Value\", \"Style\") VALUES ");
            sql.AppendJoin(',', part.Select((c, i) => $"({sheetId},{c.Row},{c.Col},{{{i * 2}}},{{{i * 2 + 1}}})"));
            sql.Append(" ON CONFLICT (\"SheetId\", \"RowId\", \"ColId\") DO UPDATE SET \"Value\" = excluded.\"Value\", \"Style\" = excluded.\"Style\"");
            await db.Database.ExecuteSqlRawAsync(sql.ToString(), part.SelectMany(c => new object[] { c.Value, c.Style }));
        }
    }
}

/// <summary>Понятная человеку причина, по которой данные не помещаются в таблицу.</summary>
public sealed class SheetLimitException(string message) : Exception(message);
