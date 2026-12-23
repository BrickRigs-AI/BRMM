using System;
using System.Text.RegularExpressions;

namespace BRMM_EXPER.Models
{
    /// <summary>
    /// Converts raw HTML &lt;img&gt; tags embedded in mod descriptions into native
    /// Markdown image syntax (![alt](src)) so Markdown.Avalonia can render them
    /// reliably through its well-tested markdown image pipeline.
    /// </summary>
    public static class MarkdownImageHelper
    {
        private static readonly Regex ImgTagRegex = new(
            @"<img\b[^>]*/?>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SrcAttrRegex = new(
            """src\s*=\s*(["'])(.*?)\1""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AltAttrRegex = new(
            """alt\s*=\s*(["'])(.*?)\1""",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Replaces every HTML &lt;img&gt; tag with Markdown image syntax.
        /// Returns the input unchanged when it is null or empty.
        /// </summary>
        public static string? ToMarkdownImages(string? description)
        {
            if (string.IsNullOrWhiteSpace(description))
                return description;

            return ImgTagRegex.Replace(description, match =>
            {
                string tag = match.Value;

                Match srcMatch = SrcAttrRegex.Match(tag);
                if (!srcMatch.Success)
                    return string.Empty;

                string src = srcMatch.Groups[2].Value.Trim();
                if (string.IsNullOrEmpty(src))
                    return string.Empty;

                string alt = AltAttrRegex.Match(tag) is Match altMatch && altMatch.Success
                    ? EscapeAlt(altMatch.Groups[2].Value)
                    : string.Empty;

                // Wrap URLs containing spaces or parentheses so Markdown keeps them intact.
                if (src.Contains(' ') || (src.Contains('(') && src.Contains(')')))
                    src = $"<{src}>";

                return $"![{alt}]({src})";
            });
        }

        private static string EscapeAlt(string alt)
        {
            return alt.Replace("[", "\\[").Replace("]", "\\]").Trim();
        }
    }
}