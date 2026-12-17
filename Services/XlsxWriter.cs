using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace CipherTrack.Services
{
    /// <summary>
    /// Минимальный генератор .xlsx без сторонних библиотек: несколько листов, жирная шапка,
    /// числа как числа (Excel сам посчитает суммы), ширина колонок, закреплённая первая строка.
    /// </summary>
    public sealed class XlsxWriter
    {
        /// <summary>Денежное значение: в Excel будет число с двумя знаками после запятой.</summary>
        public readonly record struct Money(decimal Value);

        private sealed class Sheet
        {
            public string Name = "";
            public List<object?[]> Rows = new();
            public double[] Widths = Array.Empty<double>();
            public bool Header;
        }

        private readonly List<Sheet> _sheets = new();

        /// <summary>Лист с шапкой (первая строка жирная и закреплена).</summary>
        public void AddTable(string name, string[] header, IEnumerable<object?[]> rows, double[]? widths = null)
        {
            var sheet = new Sheet { Name = SafeName(name), Header = true };
            sheet.Rows.Add(header.Cast<object?>().ToArray());
            sheet.Rows.AddRange(rows);
            sheet.Widths = widths ?? header.Select(h => Math.Max(12, h.Length + 4.0)).ToArray();
            _sheets.Add(sheet);
        }

        /// <summary>Лист «ключ — значение» без шапки.</summary>
        public void AddPairs(string name, IEnumerable<object?[]> rows, double[]? widths = null)
        {
            var sheet = new Sheet { Name = SafeName(name), Header = false };
            sheet.Rows.AddRange(rows);
            sheet.Widths = widths ?? new[] { 34.0, 22.0, 22.0 };
            _sheets.Add(sheet);
        }

        private string SafeName(string name)
        {
            var clean = new string(name.Where(c => "[]:*?/\\".IndexOf(c) < 0).ToArray()).Trim();
            if (clean.Length == 0) clean = "Лист";
            if (clean.Length > 31) clean = clean[..31];
            var result = clean;
            for (var i = 2; _sheets.Any(s => s.Name == result); i++) result = $"{clean[..Math.Min(clean.Length, 28)]} {i}";
            return result;
        }

        public byte[] Build()
        {
            if (_sheets.Count == 0) AddPairs("Лист", Array.Empty<object?[]>());
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                Put(zip, "[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                    "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                    string.Concat(_sheets.Select((_, i) => $"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>")) +
                    "</Types>");
                Put(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                    "</Relationships>");
                Put(zip, "xl/workbook.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>" +
                    string.Concat(_sheets.Select((s, i) => $"<sheet name=\"{Esc(s.Name)}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>")) +
                    "</sheets></workbook>");
                Put(zip, "xl/_rels/workbook.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    string.Concat(_sheets.Select((_, i) => $"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>")) +
                    $"<Relationship Id=\"rId{_sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                    "</Relationships>");
                // Стили: 0 — обычный, 1 — шапка, 2 — деньги, 3 — целое, 4 — дата-время, 5 — дата, 6 — проценты.
                Put(zip, "xl/styles.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                    "<numFmts count=\"3\"><numFmt numFmtId=\"164\" formatCode=\"#,##0.00\"/><numFmt numFmtId=\"165\" formatCode=\"dd.mm.yyyy hh:mm\"/><numFmt numFmtId=\"166\" formatCode=\"dd.mm.yyyy\"/></numFmts>" +
                    "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font></fonts>" +
                    "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
                    "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1757AC\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
                    "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                    "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                    "<cellXfs count=\"7\">" +
                    "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                    "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
                    "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
                    "<xf numFmtId=\"1\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
                    "<xf numFmtId=\"165\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
                    "<xf numFmtId=\"166\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
                    "<xf numFmtId=\"9\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
                    "</cellXfs></styleSheet>");
                for (var i = 0; i < _sheets.Count; i++) Put(zip, $"xl/worksheets/sheet{i + 1}.xml", SheetXml(_sheets[i]));
            }
            return ms.ToArray();
        }

        private static string SheetXml(Sheet s)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            if (s.Header && s.Rows.Count > 1)
                sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
            if (s.Widths.Length > 0)
            {
                sb.Append("<cols>");
                for (var c = 0; c < s.Widths.Length; c++)
                    sb.Append(CultureInfo.InvariantCulture, $"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{s.Widths[c]:0.##}\" customWidth=\"1\"/>");
                sb.Append("</cols>");
            }
            sb.Append("<sheetData>");
            for (var r = 0; r < s.Rows.Count; r++)
            {
                sb.Append($"<row r=\"{r + 1}\">");
                var row = s.Rows[r];
                for (var c = 0; c < row.Length; c++)
                {
                    var v = row[c];
                    if (v == null) continue;
                    var refName = Col(c) + (r + 1);
                    var header = s.Header && r == 0;
                    switch (v)
                    {
                        case Money m:
                            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{refName}\" s=\"2\"><v>{m.Value}</v></c>");
                            break;
                        case decimal d:
                            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{refName}\" s=\"2\"><v>{d}</v></c>");
                            break;
                        case int or long:
                            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{refName}\" s=\"3\"><v>{v}</v></c>");
                            break;
                        case double dbl:
                            // Доля 0..1 — показываем процентом.
                            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{refName}\" s=\"6\"><v>{dbl}</v></c>");
                            break;
                        case DateTime dt:
                            var serial = dt.ToOADate();
                            var style = dt.TimeOfDay == TimeSpan.Zero ? 5 : 4;
                            sb.Append(CultureInfo.InvariantCulture, $"<c r=\"{refName}\" s=\"{style}\"><v>{serial}</v></c>");
                            break;
                        default:
                            var text = Clean(v.ToString() ?? "");
                            sb.Append($"<c r=\"{refName}\" t=\"inlineStr\"{(header ? " s=\"1\"" : "")}><is><t xml:space=\"preserve\">{Esc(text)}</t></is></c>");
                            break;
                    }
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData>");
            if (s.Header && s.Rows.Count > 1 && s.Rows[0].Length > 0)
                sb.Append($"<autoFilter ref=\"A1:{Col(s.Rows[0].Length - 1)}{s.Rows.Count}\"/>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        /// <summary>Убирает управляющие символы, недопустимые в XML. Строки в xlsx хранятся как текст и формулами не становятся.</summary>
        private static string Clean(string text)
        {
            var cleaned = new string(text.Where(ch => ch == '\t' || ch == '\n' || ch >= ' ').ToArray());
            if (cleaned.Length > 32000) cleaned = cleaned[..32000];
            return cleaned;
        }

        private static string Col(int index)
        {
            var name = "";
            index++;
            while (index > 0) { var m = (index - 1) % 26; name = (char)('A' + m) + name; index = (index - 1) / 26; }
            return name;
        }

        private static string Esc(string s) => SecurityElement.Escape(s) ?? "";

        private static void Put(ZipArchive zip, string path, string content)
        {
            var entry = zip.CreateEntry(path, CompressionLevel.Fastest);
            using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            w.Write(content);
        }
    }
}
