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
            var end = edit.End.GetPoint(snapshot);
            if (end < start)
            {
                end = start;
            }
            var startLine = snapshot.GetLineFromPosition(start);
            var endLine = snapshot.GetLineFromPosition(end);
            var snippet = LspSnippetConverter.IndentContinuationLines(edit.NewText, LspSnippetConverter.LeadingWhitespace(startLine.GetText()));
            var replaced = new TextSpan
            {
                iStartLine = startLine.LineNumber,
                iStartIndex = start.Position - startLine.Start.Position,
                iEndLine = endLine.LineNumber,
                iEndIndex = end.Position - endLine.Start.Position,
            };
            if (!TabstopInserter.InsertSpecificSnippet(expansion, replaced, snippet))
            {
                buffer.Replace(new Span(start, end - start), LspSnippetConverter.ToPlainText(snippet));
            }
            return CommitResult.Handled;
        }
    }
}
