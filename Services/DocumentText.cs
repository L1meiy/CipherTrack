using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace CipherTrack.Services;

public static class DocumentText
{
    public static bool Supports(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".txt" or ".md" or ".csv" or ".json" or ".docx" or ".pdf";

    public static string Read(byte[] bytes, string name, string question)
    {
        const int limit = 500000;
        var chunks = new List<(string Label, string Text)>();
        void Add(string text, string label)
        {
            for (int i = 0; i < text.Length; i += 1200)
            {
                var part = text.Substring(i, Math.Min(1250, text.Length - i)).Trim();
                if (part.Length > 0) chunks.Add((label.Length > 0 ? label : $"Фрагмент {chunks.Count + 1}", part));
            }
        }
        try
        {
            using var stream = new MemoryStream(bytes, false);
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".pdf":
                    using (var pdf = PdfDocument.Open(stream))
                    {
                        int remaining = limit;
                        for (int i = 1; i <= Math.Min(120, pdf.NumberOfPages) && remaining > 0; i++)
                        {
                            var page = ContentOrderTextExtractor.GetText(pdf.GetPage(i));
                            Add(AiService.Clip(page, remaining), $"Страница {i}");
                            remaining -= page.Length;
                        }
                    }
                    break;
                case ".docx":
                    using (var zip = new ZipArchive(stream))
                    {
                        var entry = zip.GetEntry("word/document.xml");
                        if (entry == null || entry.Length > 16000000) return "";
                        using var xml = entry.Open();
                        using var reader = XmlReader.Create(xml, new XmlReaderSettings
                            { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16000000 });
                        var text = new StringBuilder();
                        while (text.Length < limit && reader.Read())
                        {
                            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t") text.Append(reader.ReadString());
                            if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "p") text.AppendLine();
                        }
                        Add(AiService.Clip(text.ToString(),limit), "");
                    }
                    break;
                default:
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
                    {
                        var buffer = new char[Math.Min(limit, bytes.Length)];
                        var value = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
                        if (value.Contains('\0')) return "";
                        Add(value, "");
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return ""; }

        var words = Regex.Matches(question, @"[\p{L}\d]{3,}").Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToList();
        // При длинном документе выбираем фрагменты по совпадениям с вопросом и возвращаем исходный порядок.
        var best = chunks.Select((part,i) => new { part, i, score = words.Count(w => part.Text.Contains(w, StringComparison.OrdinalIgnoreCase)) })
            .OrderByDescending(x => x.score).ThenBy(x => x.i).Take(16).OrderBy(x => x.i);
        return string.Join("\n", best.Select(x => $"{x.part.Label}: {x.part.Text}"));
    }
}
