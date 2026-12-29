namespace CipherTrack.Models;

/// <summary>Таблица организации с формулами (раздел «Таблицы»).</summary>
public class OrgSheet
{
    public int Id { get; set; }
    public int OrganizationId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>edit — правит вся команда | view — команда смотрит | private — видят автор и администраторы.</summary>
    public string Access { get; set; } = "edit";
    /// <summary>Порядок и ширина строк и столбцов, см. <see cref="CipherTrack.Services.SheetLayout"/>.</summary>
    public string LayoutJson { get; set; } = "";
    /// <summary>Номер правки: по нему браузер понимает, что не пропустил чужих изменений.</summary>
    public int Rev { get; set; }
    /// <summary>Заполненных ячеек и знаков в них — для списка таблиц и лимитов.</summary>
    public int Cells { get; set; }
    public int Size { get; set; }
    public int CreatedById { get; set; }
    public int UpdatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>Непустая ячейка: то, что ввёл человек (число, текст или формула), и её оформление.</summary>
public class OrgSheetCell
{
    public int SheetId { get; set; }
    public int RowId { get; set; }
    public int ColId { get; set; }
    public string Value { get; set; } = "";
    public string Style { get; set; } = "";
}
