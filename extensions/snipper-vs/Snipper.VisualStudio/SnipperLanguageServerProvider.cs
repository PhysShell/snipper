using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;

namespace Snipper.VisualStudio
{
    /// <summary>
    /// Registers snipper-lsp as a language server for C# files using the stable VSSDK
    /// ILanguageClient API. This path coexists correctly with Roslyn: VS merges snippet
    /// completions with Roslyn's IntelliSense rather than routing requests exclusively
    /// to snipper-lsp (which the preview LanguageServerProvider API was doing).
    /// </summary>
    [ContentType("CSharp")]
    [Export(typeof(ILanguageClient))]
    internal sealed class SnipperLanguageClient : ILanguageClient
    {
        public string Name => "Snipper";
        public IEnumerable<string>? ConfigurationSections => null;
        // Completion comes from SnipperCompletionSource; this client keeps code actions and commands.
        public object? InitializationOptions => new { completion = false, userSnippetsDir = userSnippetsFolder };
        public IEnumerable<string>? FilesToWatch => null;
        public bool ShowNotificationOnInitializeFailed => false;

        public event AsyncEventHandler<EventArgs>? StartAsync;
#pragma warning disable CS0067 // ILanguageClient requires StopAsync; VS subscribes through the interface.
        public event AsyncEventHandler<EventArgs>? StopAsync;
#pragma warning restore CS0067

        private string userSnippetsFolder = SnipperSettings.DefaultUserSnippetsFolder;

        public async Task<Connection?> ActivateAsync(CancellationToken token)
        {
            var settings = await SnipperPackage.GetSettingsAsync(token);
            userSnippetsFolder = settings.UserSnippetsFolder;
            await TaskScheduler.Default;

            var serverPath = SnipperBinaryLocator.Resolve(settings.ServerPath);
            if (serverPath is null)
                return null;

            var process = SnipperProcess.Start(serverPath);
            return new Connection(
                process.StandardOutput.BaseStream,
                process.StandardInput.BaseStream);
        }

        public Task OnLoadedAsync() =>
            StartAsync?.InvokeAsync(this, EventArgs.Empty) ?? Task.CompletedTask;

        public Task OnServerInitializedAsync() => Task.CompletedTask;

        public Task<InitializationFailureContext?> OnServerInitializeFailedAsync(
            ILanguageClientInitializationInfo initializationState) =>
            Task.FromResult<InitializationFailureContext?>(null);
    }
}
