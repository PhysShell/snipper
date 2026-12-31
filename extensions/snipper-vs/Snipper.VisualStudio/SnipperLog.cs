using System;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Snipper.VisualStudio
{
    /// <summary>The "Snipper" pane of the Output window; created when the package loads.</summary>
    internal static class SnipperLog
    {
        private static readonly Guid PaneGuid = new Guid("5b6f0c3e-7a1d-4c55-9a0e-3f1d2b8c4e71");
        private static IVsOutputWindowPane? pane;

        public static void Initialize(IVsOutputWindow output)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var guid = PaneGuid;
            output.CreatePane(ref guid, "Snipper", 1, 0);
            output.GetPane(ref guid, out pane);
        }

        public static async Task WriteAsync(string message)
        {
            if (pane is null)
            {
                return;
            }
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            pane.OutputStringThreadSafe(DateTime.Now.ToString("HH:mm:ss ") + message + Environment.NewLine);
        }
    }
}