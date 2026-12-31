using System;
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
            textView.Properties.GetOrCreateSingletonProperty(() => new SnipperCompletionSource(DocumentFactory));
    }

    internal sealed class SnipperCompletionSource : IAsyncCompletionSource
    {
        private static readonly ImageElement Icon = new ImageElement(new ImageId(KnownImageIds.ImageCatalogGuid, KnownImageIds.Snippet), "Snipper");
        private readonly ITextDocumentFactoryService documentFactory;

        public SnipperCompletionSource(ITextDocumentFactoryService documentFactory)
        {
            this.documentFactory = documentFactory;
        }

        public CompletionStartData InitializeCompletion(CompletionTrigger trigger, SnapshotPoint triggerLocation, CancellationToken token)
        {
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
            if (!documentFactory.TryGetTextDocument(snapshot.TextBuffer, out var document) || string.IsNullOrEmpty(document.FilePath))
            {
                return CompletionContext.Empty;
            }

            var settings = await SnipperPackage.GetSettingsAsync(token);
            var caretLine = snapshot.GetLineFromPosition(triggerLocation.Position);
            var result = await SnipperServer.Instance.CompletionAsync(
                settings,
                new Uri(document.FilePath).AbsoluteUri,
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
            item.Properties.AddProperty(typeof(SnipperEdit), new SnipperEdit(snapshot.CreateTrackingPoint(start, PointTrackingMode.Negative), completion.NewText));
            return item;
        }

        private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>Where a Snipper item's replacement starts and the LSP snippet that replaces it.</summary>
    internal sealed class SnipperEdit
    {
        public SnipperEdit(ITrackingPoint start, string newText)
        {
            Start = start;
            NewText = newText;
        }

        public ITrackingPoint Start { get; }

        public string NewText { get; }
    }
}
