using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Snipper.VisualStudio
{
    /// <summary>A snipper-lsp completion item: replace (StartLine, StartCharacter)–(EndLine, EndCharacter) with the snippet NewText.</summary>
    internal sealed class LspCompletion
    {
        public LspCompletion(string label, string filterText, string newText, int startLine, int startCharacter, int endLine, int endCharacter)
        {
            Label = label;
            FilterText = filterText;
            NewText = newText;
            StartLine = startLine;
            StartCharacter = startCharacter;
            EndLine = endLine;
            EndCharacter = endCharacter;
        }

        public string Label { get; }

        public string FilterText { get; }

        public string NewText { get; }

        public int StartLine { get; }

        public int StartCharacter { get; }

        public int EndLine { get; }

        public int EndCharacter { get; }

        /// <summary>Reads a textDocument/completion result; items without a label or text edit are left out.</summary>
        public static List<LspCompletion> FromResult(JToken? result)
        {
            var completions = new List<LspCompletion>();
            var items = result is JObject list ? list["items"] as JArray : result as JArray;
            if (items is null)
            {
                return completions;
            }
            foreach (var item in items)
            {
                var label = (string?)item["label"];
                var edit = item["textEdit"];
                var newText = (string?)edit?["newText"];
                var start = edit?["range"]?["start"];
                var end = edit?["range"]?["end"];
                var line = (int?)start?["line"];
                var character = (int?)start?["character"];
                var endLine = (int?)end?["line"];
                var endCharacter = (int?)end?["character"];
                if (label is null || newText is null || line is null || character is null || endLine is null || endCharacter is null)
                {
                    continue;
                }
                if (line < 0 || character < 0 || endCharacter < 0 || endLine < line || (endLine == line && endCharacter < character))
                {
                    continue;
                }
                completions.Add(new LspCompletion(label, (string?)item["filterText"] ?? label, newText, line.Value, character.Value, endLine.Value, endCharacter.Value));
            }
            return completions;
        }
    }
}
