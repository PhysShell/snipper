using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace Snipper.VisualStudio
{
    internal static class LspSnippetConverter
    {
        // Matches ${1:label} — numbered placeholders with labels
        private static readonly Regex PlaceholderRegex =
            new(@"\$\{(\d+):([^}]+)\}", RegexOptions.Compiled);

        // Matches $0 — final cursor position
        private static readonly Regex FinalCursorRegex =
            new(@"\$0", RegexOptions.Compiled);

        private static readonly Regex TabstopReferenceRegex =
            new(@"\$\d+", RegexOptions.Compiled);

        public static string ToPlainText(string lspBody)
        {
            var body = PlaceholderRegex.Replace(lspBody, m => m.Groups[2].Value);
            body = FinalCursorRegex.Replace(body, string.Empty);
            return TabstopReferenceRegex.Replace(body, string.Empty);
        }

        /// <summary>Starts every line after the first with <paramref name="indent"/>, so a multi-line body lines up with the line it is inserted into.</summary>
        public static string IndentContinuationLines(string text, string indent)
        {
            if (indent.Length == 0)
            {
                return text;
            }
            return text.Replace("\n", "\n" + indent);
        }

        public static string LeadingWhitespace(string lineText)
        {
            var length = 0;
            while (length < lineText.Length && char.IsWhiteSpace(lineText[length]))
            {
                length++;
            }
            return lineText.Substring(0, length);
        }

        // One pass over the LSP snippet syntax this converter supports: \$, ${N:label}, ${N}, $N and a lone $.
        private static readonly Regex SnippetTokenRegex =
            new(@"\\\$|\$\{(\d+):([^}]*)\}|\$\{(\d+)\}|\$(\d+)|\$", RegexOptions.Compiled);

        private static readonly char[] DelimiterCandidates = { '$', '~', '`', '§', '¤', '\u2063' };

        /// <summary>
        /// Converts an LSP snippet body to a VS XML snippet document. Fields are declared in
        /// tab order (first occurrence); a field number used again mirrors the first one.
        /// When the body has a literal <c>$</c>, another delimiter is declared for the fields.
        /// </summary>
        public static string ToVsSnippetXml(string lspBody, string title = "Snipper")
        {
            var fieldIds = new Dictionary<string, string>();
            var ordered = new List<(string id, string label)>();
            var parts = new List<(bool isField, string text)>();

            var position = 0;
            foreach (Match match in SnippetTokenRegex.Matches(lspBody))
            {
                parts.Add((false, lspBody.Substring(position, match.Index - position)));
                position = match.Index + match.Length;

                var number = match.Groups[1].Success ? match.Groups[1].Value
                    : match.Groups[3].Success ? match.Groups[3].Value
                    : match.Groups[4].Value;
                if (number.Length == 0)
                {
                    parts.Add((false, "$"));
                    continue;
                }
                if (number == "0")
                {
                    parts.Add((true, "end"));
                    continue;
                }
                if (!fieldIds.TryGetValue(number, out var id))
                {
                    var label = match.Groups[2].Success ? match.Groups[2].Value : string.Empty;
                    id = UniqueId(SanitizeId(label, number), number, fieldIds.Values);
                    fieldIds[number] = id;
                    ordered.Add((id, label));
                }
                parts.Add((true, id));
            }
            parts.Add((false, lspBody.Substring(position)));

            var literalText = string.Concat(parts.Where(p => !p.isField).Select(p => p.text));
            var delimiter = DelimiterCandidates.First(c => literalText.IndexOf(c) < 0);
            var body = string.Concat(parts.Select(p => p.isField ? delimiter + p.text + delimiter : p.text));

            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
            sb.AppendLine("<CodeSnippets xmlns=\"http://schemas.microsoft.com/VisualStudio/2005/CodeSnippet\">");
            sb.AppendLine("  <CodeSnippet Format=\"1.0.0\">");
            sb.AppendLine("    <Header>");
            sb.AppendLine($"      <Title>{SecurityElement.Escape(title)}</Title>");
            sb.AppendLine("      <Shortcut></Shortcut>");
            sb.AppendLine("    </Header>");
            sb.AppendLine("    <Snippet>");

            if (ordered.Count > 0)
            {
                sb.AppendLine("      <Declarations>");
                foreach (var (id, label) in ordered)
                {
                    sb.AppendLine("        <Literal>");
                    sb.AppendLine($"          <ID>{SecurityElement.Escape(id)}</ID>");
                    sb.AppendLine($"          <Default>{SecurityElement.Escape(label)}</Default>");
                    sb.AppendLine("        </Literal>");
                }
                sb.AppendLine("      </Declarations>");
            }

            var delimiterAttribute = delimiter == '$' ? string.Empty : $" Delimiter=\"{delimiter}\"";
            sb.Append($"      <Code Language=\"CSharp\"{delimiterAttribute}><![CDATA[");
            sb.Append(body.Replace("]]>", "]]]]><![CDATA[>"));
            sb.AppendLine("]]></Code>");
            sb.AppendLine("    </Snippet>");
            sb.AppendLine("  </CodeSnippet>");
            sb.AppendLine("</CodeSnippets>");

            return sb.ToString();
        }

        private static string UniqueId(string id, string number, IEnumerable<string> taken)
        {
            return taken.Contains(id) ? id + number : id;
        }
        private static string SanitizeId(string label, string fallbackNum)
        {
            // VS snippet IDs must be valid XML NCNames; strip non-alphanumeric chars.
            var sb = new StringBuilder();
            foreach (var c in label)
            {
                if (char.IsLetterOrDigit(c) || c == '_')
                    sb.Append(c);
            }
            var result = sb.ToString();
            return result.Length > 0 ? result : $"field{fallbackNum}";
        }
    }
}
