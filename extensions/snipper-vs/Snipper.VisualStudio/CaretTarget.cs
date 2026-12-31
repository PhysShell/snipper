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

        public CaretTarget(IVsTextView view, ITextBuffer buffer, ITrackingPoint caret)
        {
            this.view = view;
            this.buffer = buffer;
            this.caret = caret;
        }

        public async Task InsertAsync(string lspBody)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var point = caret.GetPoint(buffer.CurrentSnapshot);
            var line = point.GetContainingLine();
            await TabstopInserter.InsertAsync(view, line.LineNumber, point.Position - line.Start.Position, lspBody);
        }
    }
}
