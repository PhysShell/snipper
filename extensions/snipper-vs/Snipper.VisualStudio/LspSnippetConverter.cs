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
        public static string ToPlainText(string lspBody)
        {
            var parsed = Parse(lspBody);
            var sb = new StringBuilder();
            foreach (var token in parsed.Tokens)
            {
                if (token.Kind == TokenKind.Literal)
                {
                    sb.Append(token.Text);
                }
                else if (token.Kind == TokenKind.Field)
                {
                    sb.Append(parsed.Defaults[token.Text]);
                }
            }
            return sb.ToString();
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

        // The LSP snippet syntax this converter supports: \\, \$, \}, ${N:label}, ${N}, $N; any other $ is literal.
        private static readonly Regex SnippetTokenRegex =
            new(@"\\([\\$}])|\$\{(\d+):((?:\\.|[^\\}])*)\}|\$\{(\d+)\}|\$(\d+)", RegexOptions.Compiled);

        private static readonly Regex LabelEscapeRegex = new(@"\\([\\$}])", RegexOptions.Compiled);

        private static readonly char[] DelimiterCandidates = { '$', '~', '`', '§', '¤', '\u2063' };

        private static readonly string[] ReservedIds = { "end", "selected" };

        /// <summary>
        /// Converts an LSP snippet body to a VS XML snippet document. Fields are declared in
        /// tab order (first occurrence); a field number used again mirrors the first one, and
        /// its default is the first label given for that number anywhere in the body.
        /// When the body has a literal <c>$</c>, another delimiter is declared for the fields.
        /// </summary>
        public static string ToVsSnippetXml(string lspBody, string title = "Snipper")
        {
            var parsed = Parse(lspBody);
            var fieldIds = new Dictionary<string, string>();
            var taken = new HashSet<string>(ReservedIds, StringComparer.OrdinalIgnoreCase);
            var ordered = new List<(string id, string label)>();
            foreach (var token in parsed.Tokens.Where(t => t.Kind == TokenKind.Field))
            {
                var number = token.Text;
                if (fieldIds.ContainsKey(number))
                {
                    continue;
                }
                var label = parsed.Defaults[number];
                var id = UniqueId(SanitizeId(label, number), number, taken);
                taken.Add(id);
                fieldIds[number] = id;
                ordered.Add((id, label));
            }

            var literalText = string.Concat(parsed.Tokens.Where(t => t.Kind == TokenKind.Literal).Select(t => t.Text));
            var delimiter = ChooseDelimiter(literalText);
            var body = new StringBuilder();
            foreach (var token in parsed.Tokens)
            {
                switch (token.Kind)
                {
                    case TokenKind.Literal:
                        body.Append(token.Text);
                        break;
                    case TokenKind.Field:
                        body.Append(delimiter).Append(fieldIds[token.Text]).Append(delimiter);
                        break;
                    default:
                        body.Append(delimiter).Append("end").Append(delimiter);
                        break;
                }
            }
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
            sb.Append(body.ToString().Replace("]]>", "]]]]><![CDATA[>"));
            sb.AppendLine("]]></Code>");
            sb.AppendLine("    </Snippet>");
            sb.AppendLine("  </CodeSnippet>");
            sb.AppendLine("</CodeSnippets>");

            return sb.ToString();
        }

        private static string UniqueId(string id, string number, ISet<string> taken)
        {
            if (!taken.Contains(id))
            {
                return id;
            }
            var candidate = id + number;
            var suffix = 2;
            while (taken.Contains(candidate))
            {
                candidate = id + number + "_" + suffix;
                suffix++;
            }
            return candidate;
        }

        private static char ChooseDelimiter(string literalText)
        {
            foreach (var candidate in DelimiterCandidates)
            {
                if (literalText.IndexOf(candidate) < 0)
                {
                    return candidate;
                }
            }
            for (var candidate = '\uE000'; candidate <= '\uF8FF'; candidate++)
            {
                if (literalText.IndexOf(candidate) < 0)
                {
                    return candidate;
                }
            }
            throw new ArgumentException("The snippet uses every private-use character, so no field delimiter is left.", nameof(literalText));
        }

        private enum TokenKind
        {
            Literal,
            Field,
            End,
        }

        /// <summary>A literal text, a field (Text is its number) or the final caret position.</summary>
        private readonly struct Token
        {
            public Token(TokenKind kind, string text)
            {
                Kind = kind;
                Text = text;
            }

            public TokenKind Kind { get; }

            public string Text { get; }
        }

        private sealed class ParsedSnippet
        {
            public List<Token> Tokens { get; } = new List<Token>();

            /// <summary>Default text per field number: the first non-empty label given for it.</summary>
            public Dictionary<string, string> Defaults { get; } = new Dictionary<string, string>();
        }

        private static ParsedSnippet Parse(string lspBody)
        {
            var parsed = new ParsedSnippet();
            var position = 0;
            foreach (Match match in SnippetTokenRegex.Matches(lspBody))
            {
                AddLiteral(parsed, lspBody.Substring(position, match.Index - position));
                position = match.Index + match.Length;

                if (match.Groups[1].Success)
                {
                    AddLiteral(parsed, match.Groups[1].Value);
                    continue;
                }
                var number = match.Groups[2].Success ? match.Groups[2].Value
                    : match.Groups[4].Success ? match.Groups[4].Value
                    : match.Groups[5].Value;
                if (number == "0")
                {
                    parsed.Tokens.Add(new Token(TokenKind.End, string.Empty));
                    continue;
                }
                var label = match.Groups[3].Success ? LabelEscapeRegex.Replace(match.Groups[3].Value, "$1") : string.Empty;
                if (!parsed.Defaults.TryGetValue(number, out var known) || (known.Length == 0 && label.Length > 0))
                {
                    parsed.Defaults[number] = label;
                }
                parsed.Tokens.Add(new Token(TokenKind.Field, number));
            }
            AddLiteral(parsed, lspBody.Substring(position));
            return parsed;
        }

        private static void AddLiteral(ParsedSnippet parsed, string text)
        {
            if (text.Length > 0)
            {
                parsed.Tokens.Add(new Token(TokenKind.Literal, text));
            }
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
