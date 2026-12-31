using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.TextManager.Interop;

namespace Snipper.VisualStudio
{
    /// <summary>A code editor and the caret position at the time of a command, kept in place across later edits.</summary>
    internal sealed class CaretTarget
    {
        private readonly IVsTextView view;
        private readonly ITextBuffer buffer;
        private readonly ITrackingPoint caret;
        private readonly int virtualSpaces;

        /// <param name="virtualSpaces">How far past the end of its line the caret was, in virtual space.</param>
        public CaretTarget(IVsTextView view, ITextBuffer buffer, ITrackingPoint caret, int virtualSpaces)
        {
            this.view = view;
            this.buffer = buffer;
            this.caret = caret;
            this.virtualSpaces = virtualSpaces;
        }

        public async Task InsertAsync(string lspBody)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var point = caret.GetPoint(buffer.CurrentSnapshot);
            if (virtualSpaces > 0 && point == point.GetContainingLine().End)
            {
                // shortcut: fills virtual space with spaces even where the editor indents with tabs; use IEditorOperations if that matters.
                var filled = buffer.Insert(point.Position, new string(' ', virtualSpaces));
                if (filled != point.Snapshot)
                {
                    point = new SnapshotPoint(filled, point.Position + virtualSpaces);
                }
            }
            var line = point.GetContainingLine();
            await TabstopInserter.InsertAsync(view, line.LineNumber, point.Position - line.Start.Position, lspBody);
        }
    }
}
