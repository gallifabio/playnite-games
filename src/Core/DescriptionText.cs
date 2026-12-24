using System.Net;
using System.Text.RegularExpressions;

namespace LibraryHtmlExporter.Core
{
    /// <summary>Turns the HTML descriptions of Playnite into short plain text.</summary>
    public static class DescriptionText
    {
        public const int MaxLength = 1200;

        public static string FromHtml(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            var text = Regex.Replace(html, @"<(script|style)\b.*?</\1\s*>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"<li\b[^>]*>", "\n• ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<br\s*/?>|</?(p|div|h\d|ul|ol|li|tr|blockquote)\b[^>]*>", "\n", RegexOptions.IgnoreCase);
            text = WebUtility.HtmlDecode(Regex.Replace(text, @"<[^>]+>", string.Empty));
            text = Regex.Replace(text, @"[^\S\n]+", " ");
            text = Regex.Replace(text, @"\s*\n\s*", "\n");
            text = Regex.Replace(text, @"•\s*(\n|$)", string.Empty).Trim();
            return text.Length == 0 ? null : Shorten(text);
        }

        private static string Shorten(string text)
        {
            if (text.Length <= MaxLength)
            {
                return text;
            }

            // Prefer the end of a line or sentence, then of a word.
            var part = text.Substring(0, MaxLength);
            var end = Regex.Match(part, @"[.!?…](?=\s)|\n", RegexOptions.RightToLeft);
            if (end.Success && end.Index > MaxLength / 2)
            {
                return part.Substring(0, end.Index + 1).TrimEnd() + "\n…";
            }

            var space = part.LastIndexOf(' ');
            return part.Substring(0, space > MaxLength / 2 ? space : MaxLength - 1).TrimEnd() + "…";
        }
    }
}
