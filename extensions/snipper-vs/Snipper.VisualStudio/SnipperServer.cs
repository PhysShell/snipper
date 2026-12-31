using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using StreamJsonRpc;

namespace Snipper.VisualStudio
{
    /// <summary>
    /// The snipper-lsp process that serves the in-process completion source. Started on first use,
    /// restarted after it exits or when the server path or user snippets folder changes.
    /// </summary>
    internal sealed class SnipperServer
    {
        public static SnipperServer Instance { get; } = new SnipperServer();

        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, int> documentVersions = new Dictionary<string, int>(StringComparer.Ordinal);
        private Process? process;
        private JsonRpc? rpc;
        private SnipperSettings? startedWith;

        /// <summary>
        /// Sends the whole document and asks for completion at a zero-based line and UTF-16 column.
        /// Returns null when no server could be started or the server went away.
        /// </summary>
        public async Task<JToken?> CompletionAsync(SnipperSettings settings, string uri, string text, int line, int character, CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var connection = await EnsureStartedAsync(settings, cancellationToken).ConfigureAwait(false);
                if (connection is null)
                {
                    return null;
                }

                if (documentVersions.TryGetValue(uri, out var version))
                {
                    documentVersions[uri] = version + 1;
                    await connection.NotifyWithParameterObjectAsync("textDocument/didChange", new
                    {
                        textDocument = new { uri, version = version + 1 },
                        contentChanges = new[] { new { text } },
                    }).ConfigureAwait(false);
                }
                else
                {
                    documentVersions[uri] = 1;
                    await connection.NotifyWithParameterObjectAsync("textDocument/didOpen", new
                    {
                        textDocument = new { uri, languageId = "csharp", version = 1, text },
                    }).ConfigureAwait(false);
                }

                return await connection.InvokeWithParameterObjectAsync<JToken?>(
                    "textDocument/completion",
                    new { textDocument = new { uri }, position = new { line, character } },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ConnectionLostException || exception is ObjectDisposedException || exception is IOException)
            {
                await SnipperLog.WriteAsync("snipper-lsp connection lost: " + exception.Message).ConfigureAwait(false);
                Stop();
                return null;
            }
            finally
            {
                gate.Release();
            }
        }

        private async Task<JsonRpc?> EnsureStartedAsync(SnipperSettings settings, CancellationToken cancellationToken)
        {
            if (rpc != null && process != null && !process.HasExited && settings.Equals(startedWith))
            {
                return rpc;
            }
            Stop();

            var serverPath = SnipperBinaryLocator.Resolve(settings.ServerPath);
            if (serverPath is null)
            {
                await SnipperLog.WriteAsync("snipper-lsp.exe was not found: set its path in Tools > Options > Snipper.").ConfigureAwait(false);
                return null;
            }

            var started = SnipperProcess.Start(serverPath);
            var connection = new JsonRpc(new HeaderDelimitedMessageHandler(
                started.StandardInput.BaseStream, started.StandardOutput.BaseStream, new JsonMessageFormatter()));
            connection.AddLocalRpcMethod("window/logMessage", new Func<JToken, Task>(message => SnipperLog.WriteAsync((string?)message["message"] ?? message.ToString())));
            connection.AddLocalRpcMethod("window/showMessage", new Func<JToken, Task>(message => SnipperLog.WriteAsync((string?)message["message"] ?? message.ToString())));
            connection.StartListening();

            await connection.InvokeWithParameterObjectAsync<JToken>("initialize", new
            {
                processId = Process.GetCurrentProcess().Id,
                rootUri = (string?)null,
                capabilities = new { },
                initializationOptions = new { userSnippetsDir = settings.UserSnippetsFolder },
            }, cancellationToken).ConfigureAwait(false);
            await connection.NotifyWithParameterObjectAsync("initialized", new { }).ConfigureAwait(false);

            process = started;
            rpc = connection;
            startedWith = settings;
            return connection;
        }

        private void Stop()
        {
            documentVersions.Clear();
            startedWith = null;
            try
            {
                rpc?.Dispose();
                if (process != null && !process.HasExited)
                {
                    process.Kill();
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is System.ComponentModel.Win32Exception)
            {
            }
            process?.Dispose();
            rpc = null;
            process = null;
        }
    }
}
