using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Core.Imaging;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;

namespace Snipper.VisualStudio
{
    /// <summary>
    /// Offers snipper-lsp completions next to Roslyn's. Visual Studio shows the language client's
    /// completion items in C# only when no other source offers any, so Snipper needs its own source.
    /// </summary>
    [Export(typeof(IAsyncCompletionSourceProvider))]
    [Name("Snipper completion source")]
    [ContentType("CSharp")]
    internal sealed class SnipperCompletionSourceProvider : IAsyncCompletionSourceProvider
    {
        [Import]
        internal ITextDocumentFactoryService DocumentFactory { get; set; } = null!;

        public IAsyncCompletionSource GetOrCreate(ITextView textView) =>
            textView.Properties.GetOrCreateSingletonProperty(() => new SnipperCompletionSource(textView, DocumentFactory));
    }

    internal sealed class SnipperCompletionSource : IAsyncCompletionSource
    {
        private static readonly ImageElement Icon = new ImageElement(new ImageId(KnownImageIds.ImageCatalogGuid, KnownImageIds.Snippet), "Snipper");
        private readonly ITextDocumentFactoryService documentFactory;
        private readonly HashSet<string> sentDocuments = new HashSet<string>(StringComparer.Ordinal);

        public SnipperCompletionSource(ITextView textView, ITextDocumentFactoryService documentFactory)
        {
            this.documentFactory = documentFactory;
            textView.Closed += OnViewClosed;
        }

        public CompletionStartData InitializeCompletion(CompletionTrigger trigger, SnapshotPoint triggerLocation, CancellationToken token)
        {
            if (!Participates(trigger))
            {
                return CompletionStartData.DoesNotParticipateInCompletion;
            }
            var start = triggerLocation;
            while (start.Position > 0 && IsWordCharacter((start - 1).GetChar()))
            {
                start -= 1;
            }
            return new CompletionStartData(CompletionParticipation.ProvidesItems, new SnapshotSpan(start, triggerLocation));
        }

        public async Task<CompletionContext> GetCompletionContextAsync(IAsyncCompletionSession session, CompletionTrigger trigger, SnapshotPoint triggerLocation, SnapshotSpan applicableToSpan, CancellationToken token)
        {
            var snapshot = triggerLocation.Snapshot;
            if (!documentFactory.TryGetTextDocument(snapshot.TextBuffer, out var document)
                || !Uri.TryCreate(document.FilePath, UriKind.Absolute, out var documentUri))
            {
                return CompletionContext.Empty;
            }

            var settings = await SnipperPackage.GetSettingsAsync(token);
            await TaskScheduler.Default;
            var uri = documentUri.AbsoluteUri;
            lock (sentDocuments)
            {
                sentDocuments.Add(uri);
            }
            var caretLine = snapshot.GetLineFromPosition(triggerLocation.Position);
            var result = await SnipperServer.Instance.CompletionAsync(
                settings,
                uri,
                snapshot.GetText(),
                caretLine.LineNumber,
                triggerLocation.Position - caretLine.Start.Position,
                token).ConfigureAwait(false);

            var items = LspCompletion.FromResult(result)
                .Select(completion => ToItem(completion, snapshot, triggerLocation))
                .Where(item => item != null)
                .Select(item => item!)
                .ToImmutableArray();
            return items.IsEmpty ? CompletionContext.Empty : new CompletionContext(items);
        }

        public Task<object> GetDescriptionAsync(IAsyncCompletionSession session, CompletionItem item, CancellationToken token)
        {
            var edit = item.Properties.TryGetProperty(typeof(SnipperEdit), out SnipperEdit snipperEdit) ? snipperEdit : null;
            return Task.FromResult<object>(edit is null ? string.Empty : LspSnippetConverter.ToPlainText(edit.NewText));
        }

        private CompletionItem? ToItem(LspCompletion completion, ITextSnapshot snapshot, SnapshotPoint caret)
        {
            if (completion.StartLine >= snapshot.LineCount)
            {
                return null;
            }
            var line = snapshot.GetLineFromLineNumber(completion.StartLine);
            if (completion.StartCharacter > line.Length || line.Start.Position + completion.StartCharacter > caret.Position)
            {
                return null;
            }
            var start = new SnapshotPoint(snapshot, line.Start.Position + completion.StartCharacter);
            if (completion.EndLine >= snapshot.LineCount)
            {
                return null;
            }
            var endLine = snapshot.GetLineFromLineNumber(completion.EndLine);
            if (completion.EndCharacter > endLine.Length)
            {
                return null;
            }
            var end = new SnapshotPoint(snapshot, endLine.Start.Position + completion.EndCharacter);
            if (end < start)
            {
                return null;
            }

            // Committing with anything but Tab or Enter falls back to the default commit, which then leaves the trigger as typed.
            var item = new CompletionItem(
                completion.Label,
                this,
                Icon,
                ImmutableArray<CompletionFilter>.Empty,
                "Snipper",
                completion.FilterText,
                completion.FilterText,
                completion.FilterText,
                ImmutableArray<ImageElement>.Empty);
            // The end moves right as the trigger is typed further, so it still covers it at commit.
            var snipperEdit = new SnipperEdit(
                snapshot.CreateTrackingPoint(start, PointTrackingMode.Negative),
                snapshot.CreateTrackingPoint(end, PointTrackingMode.Positive),
                completion.NewText);
            item.Properties.AddProperty(typeof(SnipperEdit), snipperEdit);
            return item;
        }

        private static bool Participates(CompletionTrigger trigger)
        {
            switch (trigger.Reason)
            {
                case CompletionTriggerReason.Invoke:
                case CompletionTriggerReason.InvokeAndCommitIfUnique:
                    return true;
                case CompletionTriggerReason.Insertion:
                    return IsWordCharacter(trigger.Character) || trigger.Character == '.';
                default:
                    return false;
            }
        }

        private void OnViewClosed(object sender, EventArgs e)
        {
            ((ITextView)sender).Closed -= OnViewClosed;
            string[] closed;
            lock (sentDocuments)
            {
                closed = sentDocuments.ToArray();
                sentDocuments.Clear();
            }
            foreach (var uri in closed)
            {
                SnipperServer.Instance.CloseDocumentAsync(uri).Forget();
            }
        }

        private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>The text a Snipper item replaces and the LSP snippet that replaces it.</summary>
    internal sealed class SnipperEdit
    {
        public SnipperEdit(ITrackingPoint start, ITrackingPoint end, string newText)
        {
            Start = start;
            End = end;
            NewText = newText;
        }

        public ITrackingPoint Start { get; }

        public ITrackingPoint End { get; }

        public string NewText { get; }
    }
}
