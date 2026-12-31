using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Threading;
using Newtonsoft.Json.Linq;
using StreamJsonRpc;

namespace Snipper.VisualStudio
{
    /// <summary>
    /// The snipper-lsp process that serves the in-process completion source. Started on first use,
    /// restarted after it exits, stops answering, or when the server path or user snippets folder changes.
    /// </summary>
    internal sealed class SnipperServer
    {
        public static SnipperServer Instance { get; } = new SnipperServer();

        private static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, int> documentVersions = new Dictionary<string, int>(StringComparer.Ordinal);
        private Process? process;
        private JsonRpc? rpc;
        private readonly object lifetimeLock = new object();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private SnipperSettings? startedWith;
        private SnipperSettings? reportedMissingFor;
        private Task? abandonedRequest;
        private DateTime abandonedAt;

        /// <summary>
        /// Sends the whole document and asks for completion at a zero-based line and UTF-16 column.
        /// Returns null when no server could be started, it went away or it did not answer in time.
        /// </summary>
        public async Task<JToken?> CompletionAsync(SnipperSettings settings, string uri, string text, int line, int character, CancellationToken cancellationToken)
        {
            JToken? result = null;
            string? problem = null;
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (abandonedRequest is { IsCompleted: false } && DateTime.UtcNow - abandonedAt > RequestTimeout)
                {
                    problem = "snipper-lsp did not answer a cancelled request in time; it was restarted.";
                    Stop();
                }
                var connection = await EnsureStartedAsync(settings).ConfigureAwait(false);
                if (connection is null)
                {
                    problem = ReportMissingOnce(settings);
                }
                else
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    deadline.CancelAfter(RequestTimeout);
                    await SendDocumentAsync(connection, uri, text).WithCancellation(deadline.Token).ConfigureAwait(false);
                    var request = connection.InvokeWithParameterObjectAsync<JToken?>(
                        "textDocument/completion",
                        new { textDocument = new { uri }, position = new { line, character } },
                        deadline.Token);
                    try
                    {
                        // WithCancellation: a request already sent may otherwise wait for an answer that never comes.
                        result = await request.WithCancellation(deadline.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // The editor gave up; a server that never answers is caught by a later request.
                        // The oldest unanswered request is kept, so new cancellations do not hide it.
                        if (abandonedRequest is null || abandonedRequest.IsCompleted)
                        {
                            abandonedRequest = request;
                            abandonedAt = DateTime.UtcNow;
                        }
                        throw;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                problem = "snipper-lsp did not answer in time; it will be restarted.";
                Stop();
            }
            catch (RemoteInvocationException exception)
            {
                problem = "snipper-lsp failed to complete: " + exception.Message;
            }
            catch (Exception exception) when (IsConnectionFailure(exception))
            {
                problem = "snipper-lsp connection lost: " + exception.Message;
                Stop();
            }
            finally
            {
                gate.Release();
            }

            if (problem != null)
            {
                await SnipperLog.WriteAsync(problem).ConfigureAwait(false);
            }
            return result;
        }

        /// <summary>Forgets a document whose last view closed, so neither side keeps its text.</summary>
        public async Task CloseDocumentAsync(string uri)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!documentVersions.Remove(uri) || rpc is null)
                {
                    return;
                }
                using var deadline = new CancellationTokenSource(RequestTimeout);
                await rpc.NotifyWithParameterObjectAsync("textDocument/didClose", new { textDocument = new { uri } })
                    .WithCancellation(deadline.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException || IsConnectionFailure(exception))
            {
                Stop();
            }
            finally
            {
                gate.Release();
            }
        }

        /// <summary>Ends the server for good, also one still starting; called when Visual Studio unloads the package.</summary>
        public void Shutdown()
        {
            JsonRpc? stoppedConnection;
            Process? stoppedProcess;
            lock (lifetimeLock)
            {
                lifetime.Cancel();
                stoppedConnection = rpc;
                stoppedProcess = process;
            }
            stoppedConnection?.Dispose();
            if (stoppedProcess != null)
            {
                KillQuietly(stoppedProcess);
            }
        }

        /// <summary>Ends the server process; the next request starts a new one. Call only while holding the gate.</summary>
        private void Stop()
        {
            documentVersions.Clear();
            startedWith = null;
            abandonedRequest = null;
            JsonRpc? stoppedConnection;
            Process? stoppedProcess;
            lock (lifetimeLock)
            {
                stoppedConnection = rpc;
                stoppedProcess = process;
                rpc = null;
                process = null;
            }
            stoppedConnection?.Dispose();
            if (stoppedProcess != null)
            {
                KillQuietly(stoppedProcess);
                stoppedProcess.Dispose();
            }
        }

        /// <summary>Routes the server's window/logMessage and window/showMessage notifications to <paramref name="write"/>.</summary>
        internal static void AddServerMessageHandlers(JsonRpc connection, Func<string, Task> write)
        {
            connection.AddLocalRpcMethod("window/logMessage", new Func<JToken, Task>(message => write((string?)message["message"] ?? message.ToString())));
            connection.AddLocalRpcMethod("window/showMessage", new Func<JToken, Task>(message => write((string?)message["message"] ?? message.ToString())));
        }

        private async Task SendDocumentAsync(JsonRpc connection, string uri, string text)
        {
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
        }

        private async Task<JsonRpc?> EnsureStartedAsync(SnipperSettings settings)
        {
            if (rpc != null && process != null && !process.HasExited && settings.Equals(startedWith))
            {
                return rpc;
            }
            Stop();
            if (lifetime.IsCancellationRequested)
            {
                return null;
            }

            var serverPath = SnipperBinaryLocator.Resolve(settings.ServerPath);
            if (serverPath is null)
            {
                return null;
            }

            var started = SnipperProcess.Start(serverPath);
            JsonRpc? connection = null;
            try
            {
                connection = new JsonRpc(new HeaderDelimitedMessageHandler(
                    started.StandardInput.BaseStream, started.StandardOutput.BaseStream, new JsonMessageFormatter()));
                AddServerMessageHandlers(connection, SnipperLog.WriteAsync);
                connection.StartListening();

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(InitializeTimeout);
                await connection.InvokeWithParameterObjectAsync<JToken>("initialize", new
                {
                    processId = Process.GetCurrentProcess().Id,
                    rootUri = (string?)null,
                    capabilities = new { },
                    initializationOptions = new { userSnippetsDir = settings.UserSnippetsFolder },
                }, timeout.Token).WithCancellation(timeout.Token).ConfigureAwait(false);
                await connection.NotifyWithParameterObjectAsync("initialized", new { })
                    .WithCancellation(timeout.Token).ConfigureAwait(false);
            }
            catch
            {
                connection?.Dispose();
                KillQuietly(started);
                started.Dispose();
                throw;
            }

            var published = false;
            lock (lifetimeLock)
            {
                if (!lifetime.IsCancellationRequested)
                {
                    process = started;
                    rpc = connection;
                    published = true;
                }
            }
            if (!published)
            {
                connection.Dispose();
                KillQuietly(started);
                started.Dispose();
                return null;
            }
            startedWith = settings;
            reportedMissingFor = null;
            return connection;
        }

        private string? ReportMissingOnce(SnipperSettings settings)
        {
            if (settings.Equals(reportedMissingFor))
            {
                return null;
            }
            reportedMissingFor = settings;
            return "snipper-lsp.exe was not found: set its path in Tools > Options > Snipper.";
        }

        private static bool IsConnectionFailure(Exception exception) =>
            exception is ConnectionLostException
            || exception is ObjectDisposedException
            || exception is IOException
            || exception is Win32Exception;

        private static void KillQuietly(Process target)
        {
            try
            {
                if (!target.HasExited)
                {
                    target.Kill();
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException || exception is Win32Exception)
            {
            }
        }
    }
}
