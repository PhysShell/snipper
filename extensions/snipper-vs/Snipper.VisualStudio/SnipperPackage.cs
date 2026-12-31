using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.TextManager.Interop;

namespace Snipper.VisualStudio
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [ProvideOptionPage(typeof(SnipperOptionsPage), "Snipper", "General", 0, 0, true)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
#if DEBUG
    [ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
#endif
    [Guid(PackageGuidString)]
    public sealed class SnipperPackage : AsyncPackage
    {
        public const string PackageGuidString = "a1b2c3d4-e5f6-7890-abcd-ef1234567890";

        public static SnipperPackage? Instance { get; private set; }

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            options = GetOptions();
            if (await GetServiceAsync(typeof(SVsOutputWindow)) is IVsOutputWindow output)
            {
                SnipperLog.Initialize(output);
            }
            Instance = this;
            await SnipperMenuCommands.InitializeAsync(this);
        }

        private SnipperOptionsPage? options;

        /// <summary>
        /// The current options; loads the package first when nothing has loaded it yet
        /// (it loads itself at startup only in Debug builds).
        /// </summary>
        internal static async Task<SnipperSettings> GetSettingsAsync(CancellationToken cancellationToken)
        {
            var mainThread = ThreadHelper.JoinableTaskFactory;
            if (Instance is null && mainThread != null)
            {
                await mainThread.SwitchToMainThreadAsync(cancellationToken);
                var services = AsyncServiceProvider.GlobalProvider;
                if (services != null && await services.GetServiceAsync(typeof(SVsShell)) is IVsShell7 shell)
                {
                    var guid = new Guid(PackageGuidString);
                    await shell.LoadPackageAsync(ref guid);
                }
            }
            var current = Instance?.options;
            return new SnipperSettings(current?.ServerPath, current?.UserSnippetsFolder);
        }

        public SnipperOptionsPage GetOptions() =>
            (SnipperOptionsPage)GetDialogPage(typeof(SnipperOptionsPage));

        /// <summary>
        /// The caret in the code editor the user worked in last, even when focus is elsewhere
        /// (for example in the Command Window); null when no code editor is open.
        /// </summary>
        internal async Task<CaretTarget?> GetCaretTargetAsync(CancellationToken cancellationToken)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (await GetServiceAsync(typeof(SVsTextManager)) is not IVsTextManager2 textManager
                || await GetServiceAsync(typeof(SComponentModel)) is not IComponentModel componentModel)
                return null;

            textManager.GetActiveView2(0, null, (uint)_VIEWFRAMETYPE.vftCodeWindow, out IVsTextView? view);
            if (view is null)
                return null;

            var textView = componentModel.GetService<IVsEditorAdaptersFactoryService>().GetWpfTextView(view);
            if (textView is null)
                return null;

            var caret = textView.Caret.Position.VirtualBufferPosition;
            var position = caret.Position;
            var tracking = position.Snapshot.CreateTrackingPoint(position, PointTrackingMode.Negative);
            return new CaretTarget(view, position.Snapshot.TextBuffer, tracking, caret.VirtualSpaces);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SnipperServer.Instance.Shutdown();
            }
            base.Dispose(disposing);
        }
    }
}
