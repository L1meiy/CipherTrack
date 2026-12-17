using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;

namespace CipherTrack.Services
{
    /// <summary>
    /// Простая безопасная разметка для объявлений и поддержки:
    /// **жирный**, `код`, строки «- пункт» — список, «1. пункт» — нумерованный, «# Заголовок», ссылки http(s).
    /// Весь текст сначала экранируется, поэтому HTML из текста не выполняется.
    /// </summary>
    public static class RichText
    {
        private static readonly Regex Bold = new(@"\*\*(.+?)\*\*", RegexOptions.Compiled);
        private static readonly Regex Code = new(@"`([^`]+?)`", RegexOptions.Compiled);
        private static readonly Regex Url = new(@"https?://[^\s<]+", RegexOptions.Compiled);
        private static readonly Regex Bullet = new(@"^\s*[-*•]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex Numbered = new(@"^\s*\d{1,3}[.)]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex Heading = new(@"^\s*(#{1,3})\s+(.*)$", RegexOptions.Compiled);

        public static IHtmlContent Render(string? text)
        {
            var sb = new StringBuilder();
            var para = new List<string>();
            string? list = null; // "ul" | "ol"

            void FlushPara()
            {
                if (para.Count == 0) return;
                sb.Append("<p>").Append(string.Join("<br>", para)).Append("</p>");
                para.Clear();
            }
            void CloseList()
            {
                if (list == null) return;
                sb.Append("</").Append(list).Append('>');
                list = null;
            }
            void OpenList(string kind)
            {
                if (list == kind) return;
                CloseList();
                sb.Append('<').Append(kind).Append('>');
                list = kind;
            }

            foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.Trim().Length == 0) { FlushPara(); CloseList(); continue; }

                Match m;
                if ((m = Heading.Match(line)).Success)
                {
                    FlushPara(); CloseList();
                    var tag = m.Groups[1].Value.Length == 1 ? "h3" : "h4";
                    sb.Append('<').Append(tag).Append('>').Append(Inline(m.Groups[2].Value)).Append("</").Append(tag).Append('>');
                }
                else if ((m = Bullet.Match(line)).Success)
                {
                    FlushPara(); OpenList("ul");
                    sb.Append("<li>").Append(Inline(m.Groups[1].Value)).Append("</li>");
                }
                else if ((m = Numbered.Match(line)).Success)
                {
                    FlushPara(); OpenList("ol");
                    sb.Append("<li>").Append(Inline(m.Groups[1].Value)).Append("</li>");
                }
                else
                {
                    CloseList();
                    para.Add(Inline(line));
                }
            }
            FlushPara(); CloseList();
            return new HtmlString(sb.ToString());
        }

        /// <summary>Короткий текст без разметки — для баннеров и превью.</summary>
        public static string Plain(string? text, int max)
        {
            var s = Regex.Replace(text ?? "", @"\*\*|`|^\s*#{1,3}\s+", "", RegexOptions.Multiline);
            s = Regex.Replace(s, @"^\s*[-*•]\s+", "• ", RegexOptions.Multiline);
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > max ? s.Substring(0, max).TrimEnd() + "…" : s;
        }

        private static string Inline(string line)
        {
            var s = WebUtility.HtmlEncode(line);
            s = Code.Replace(s, "<code>$1</code>");
            s = Bold.Replace(s, "<b>$1</b>");
            s = Url.Replace(s, m =>
            {
                var url = m.Value;
                var tail = "";
                while (url.Length > 0 && ".,;:!?)".Contains(url[^1])) { tail = url[^1] + tail; url = url[..^1]; }
                return $"<a href=\"{url}\" target=\"_blank\" rel=\"noopener noreferrer\">{url}</a>{tail}";
            });
            return s;
        }
    }
}
