using System;
using System.ComponentModel.Design;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;

namespace Snipper.VisualStudio
{
    /// <summary>The Extensions > Snipper menu; the IDs match SnipperCommands.vsct.</summary>
    internal static class SnipperMenuCommands
    {
        public static readonly Guid CommandSet = new Guid("3c0f6d2e-8b1a-4f57-9e2d-6a4b1c7e9f30");
        public const int ScaffoldConstructor = 0x0100;
        public const int ScaffoldProperty = 0x0101;
        public const int ImplementInterface = 0x0102;
        public const int RunCommand = 0x0103;
        public const int EditUserSnippets = 0x0104;

        public const string UserSnippetsFileName = "snippets.toml";

        private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);

        private const string UserSnippetsTemplate =
@"# Your C# snippets. Snipper reads every *.toml file in this folder; saved changes apply to the next completion.
# A rule with the same type and trigger as a built-in one replaces it.
#
# type = ""prefix""   — typed on its own:          ctor<Tab>
# type = ""postfix""  — typed after an expression: users.dbg<Tab>, $receiver is the expression
# type = ""surround"" — a code action on a selection, $selection is the selected text
# type = ""command""  — Snipper.RunCommand <trigger> in the Command Window
# Fields: ${1:default}, $2, and $0 for the final caret position.

# [[rules]]
# type    = ""prefix""
# trigger = ""cw""
# label   = ""Console.WriteLine""
# body    = ""Console.WriteLine(${1:value});$0""

# [[rules]]
# type    = ""postfix""
# trigger = ""dbg""
# label   = ""debug print""
# body    = ""System.Diagnostics.Debug.WriteLine($receiver);""
";

        public static async Task InitializeAsync(SnipperPackage package)
        {
            if (!(await package.GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands))
            {
                return;
            }
            AddCommandSnippet(commands, package, ScaffoldConstructor, SnipperCommands.ScaffoldConstructorId);
            AddCommandSnippet(commands, package, ScaffoldProperty, SnipperCommands.ScaffoldPropertyId);
            AddCommandSnippet(commands, package, ImplementInterface, SnipperCommands.ImplementInterfaceId);

            var runCommand = new OleMenuCommand(
                (sender, args) => Run(package, cancellation => RunCommandSnippetAsync(package, args, cancellation)),
                new CommandID(CommandSet, RunCommand));
            runCommand.ParametersDescription = "$";
            commands.AddCommand(runCommand);

            commands.AddCommand(new OleMenuCommand(
                (sender, args) => Run(package, cancellation => EditUserSnippetsAsync(package, cancellation)),
                new CommandID(CommandSet, EditUserSnippets)));
        }

        private static void AddCommandSnippet(OleMenuCommandService commands, SnipperPackage package, int id, string snipperCommandId)
        {
            commands.AddCommand(new OleMenuCommand(
                (sender, args) => Run(package, cancellation => InsertCommandSnippetAsync(package, snipperCommandId, cancellation)),
                new CommandID(CommandSet, id)));
        }

        private static void Run(SnipperPackage package, Func<CancellationToken, Task> action)
        {
            package.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await action(package.DisposalToken);
                }
                catch (Exception exception) when (!(exception is OperationCanceledException))
                {
                    await SnipperLog.WriteAsync("Snipper command failed: " + exception.Message);
                }
            }).FileAndForget("snipper/command");
        }

        private static async Task RunCommandSnippetAsync(SnipperPackage package, EventArgs args, CancellationToken cancellationToken)
        {
            var trigger = (args as OleMenuCmdEventArgs)?.InValue as string;
            if (string.IsNullOrWhiteSpace(trigger))
            {
                await SnipperLog.WriteAsync("Run command snippet: pass the trigger of a command rule, for example Snipper.RunCommand scaffoldConstructor.");
                return;
            }
            await InsertCommandSnippetAsync(package, "snipper." + trigger!.Trim(), cancellationToken);
        }

        private static async Task InsertCommandSnippetAsync(SnipperPackage package, string snipperCommandId, CancellationToken cancellationToken)
        {
            var target = await package.GetCaretTargetAsync(cancellationToken);
            if (target is null)
            {
                await SnipperLog.WriteAsync("Open a C# file to insert " + snipperCommandId + ".");
                return;
            }
            var settings = await SnipperPackage.GetSettingsAsync(cancellationToken);
            await TaskScheduler.Default;
            var serverPath = SnipperBinaryLocator.Resolve(settings.ServerPath);
            if (serverPath is null)
            {
                await SnipperLog.WriteAsync("snipper-lsp.exe was not found: set its path in Tools > Options > Snipper.");
                return;
            }

            string? body;
            using (var process = SnipperProcess.Start(serverPath))
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(CommandTimeout);
                try
                {
                    // WithCancellation: a request already sent may otherwise wait for an answer that never comes.
                    body = await SnipperLspRpc.ExecuteCommandAsync(
                        process.StandardOutput.BaseStream,
                        process.StandardInput.BaseStream,
                        snipperCommandId,
                        settings.UserSnippetsFolder,
                        deadline.Token).WithCancellation(deadline.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    await SnipperLog.WriteAsync("snipper-lsp did not answer " + snipperCommandId + " in time.");
                    return;
                }
                finally
                {
                    StopQuietly(process);
                }
            }

            if (string.IsNullOrEmpty(body))
            {
                await SnipperLog.WriteAsync("No command rule " + snipperCommandId + " in the built-in or user snippets.");
                return;
            }
            await target.InsertAsync(body!);
        }

        private static void StopQuietly(System.Diagnostics.Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is System.ComponentModel.Win32Exception)
            {
            }
        }

        private static async Task EditUserSnippetsAsync(SnipperPackage package, CancellationToken cancellationToken)
        {
            var settings = await SnipperPackage.GetSettingsAsync(cancellationToken);
            await TaskScheduler.Default;
            var file = EnsureUserSnippetsFile(settings.UserSnippetsFolder);
            await package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            VsShellUtilities.OpenDocument(package, file);
        }

        /// <summary>Returns <c>&lt;folder&gt;\csharp\snippets.toml</c>, creating it with commented examples when missing.</summary>
        public static string EnsureUserSnippetsFile(string userSnippetsFolder)
        {
            var folder = Path.Combine(userSnippetsFolder, "csharp");
            var file = Path.Combine(folder, UserSnippetsFileName);
            if (!File.Exists(file))
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(file, UserSnippetsTemplate);
            }
            return file;
        }
    }
}
