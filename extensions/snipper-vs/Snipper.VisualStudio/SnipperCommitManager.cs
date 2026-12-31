using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Threading;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;

namespace Snipper.VisualStudio
{
    [Export(typeof(IAsyncCompletionCommitManagerProvider))]
    [Name("Snipper completion commit manager")]
    [ContentType("CSharp")]
    [Order(Before = "Roslyn Completion Commit Manager")]
    internal sealed class SnipperCommitManagerProvider : IAsyncCompletionCommitManagerProvider
    {
        [Import]
        internal IVsEditorAdaptersFactoryService Adapters { get; set; } = null!;

        public IAsyncCompletionCommitManager GetOrCreate(ITextView textView) =>
            textView.Properties.GetOrCreateSingletonProperty(() => new SnipperCommitManager(Adapters));
    }

    /// <summary>Commits a Snipper item with Tab or Enter as a Visual Studio snippet, so its tabstops become fields.</summary>
    internal sealed class SnipperCommitManager : IAsyncCompletionCommitManager
    {
        private readonly IVsEditorAdaptersFactoryService adapters;

        public SnipperCommitManager(IVsEditorAdaptersFactoryService adapters)
        {
            this.adapters = adapters;
        }

        public IEnumerable<char> PotentialCommitCharacters => new char[0];

        public bool ShouldCommitCompletion(IAsyncCompletionSession session, SnapshotPoint location, char typedChar, CancellationToken token) => false;

        public CommitResult TryCommit(IAsyncCompletionSession session, ITextBuffer buffer, CompletionItem item, char typedChar, CancellationToken token)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!item.Properties.TryGetProperty(typeof(SnipperEdit), out SnipperEdit edit))
            {
                return CommitResult.Unhandled;
            }
            if (typedChar != '\t' && typedChar != '\n' && typedChar != '\0')
            {
                return CommitResult.Unhandled;
            }
            if (!(adapters.GetBufferAdapter(buffer) is IVsExpansion expansion))
            {
                return CommitResult.Unhandled;
            }

            var snapshot = buffer.CurrentSnapshot;
            var start = edit.Start.GetPoint(snapshot);
            var end = session.ApplicableToSpan.GetEndPoint(snapshot);
            if (end < start)
            {
                end = start;
            }
            var afterDelete = buffer.Delete(new Span(start, end - start));
            var insertAt = edit.Start.GetPoint(afterDelete);
            var line = afterDelete.GetLineFromPosition(insertAt.Position);
            var snippet = LspSnippetConverter.IndentContinuationLines(edit.NewText, LeadingWhitespace(line.GetText()));
            if (!TabstopInserter.InsertSpecificSnippet(expansion, line.LineNumber, insertAt.Position - line.Start.Position, snippet))
            {
                buffer.Insert(insertAt.Position, LspSnippetConverter.ToPlainText(snippet));
            }
            return CommitResult.Handled;
        }

        private static string LeadingWhitespace(string lineText)
        {
            var length = 0;
            while (length < lineText.Length && char.IsWhiteSpace(lineText[length]))
            {
                length++;
            }
            return lineText.Substring(0, length);
        }
    }
}
