using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Snipper.VisualStudio
{
    /// <summary>A snipper-lsp completion item: replace from (StartLine, StartCharacter) to the caret with the snippet NewText.</summary>
    internal sealed class LspCompletion
    {
        public LspCompletion(string label, string filterText, string newText, int startLine, int startCharacter)
        {
            Label = label;
            FilterText = filterText;
            NewText = newText;
            StartLine = startLine;
            StartCharacter = startCharacter;
        }

        public string Label { get; }

        public string FilterText { get; }

        public string NewText { get; }

        public int StartLine { get; }

        public int StartCharacter { get; }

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
                var line = (int?)start?["line"];
                var character = (int?)start?["character"];
                if (label is null || newText is null || line is null || character is null || line < 0 || character < 0)
                {
                    continue;
                }
                completions.Add(new LspCompletion(label, (string?)item["filterText"] ?? label, newText, line.Value, character.Value));
            }
            return completions;
        }
    }
}
