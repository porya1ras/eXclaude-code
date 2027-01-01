using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Language.StandardClassification;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace StudioBridge
{
    /// <summary>A problem that the editor underlines.</summary>
    internal sealed class EditorProblem
    {
        internal SnapshotSpan Span { get; set; }
        internal string Message { get; set; }
        internal string Path { get; set; }
        internal int Line { get; set; }
    }

    /// <summary>Finds the underlined problems and the files of an editor.</summary>
    [Export]
    internal sealed class EditorProblems
    {
        [Import]
        internal IViewTagAggregatorFactoryService Taggers = null;

        [Import]
        internal ITextDocumentFactoryService Documents = null;

        /// <summary>The problem at the point or, if none is there, the first one in the span.</summary>
        internal EditorProblem Find(ITextView view, SnapshotSpan span, SnapshotPoint? point = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (view.IsClosed) return null;
            var found = new List<(SnapshotSpan Span, string Message)>();
            foreach (var tag in Tags(view).GetTags(span))
            {
                // Suggestions are not problems. The editor marks them with dots.
                if (tag.Tag.ErrorType == PredefinedErrorTypeNames.Suggestion || tag.Tag.ErrorType == PredefinedErrorTypeNames.HintedSuggestion) continue;
                string message = Regex.Replace(PlainText(tag.Tag.ToolTipContent), @"\s+", " ").Trim();
                if (message.Length == 0) continue;
                foreach (var place in tag.Span.GetSpans(span.Snapshot)) found.Add((place, message));
            }
            if (found.Count == 0) return null;
            var first = found.FirstOrDefault(item => point != null && (item.Span.Contains(point.Value) || item.Span.End == point.Value));
            if (first.Message == null) first = found.OrderBy(item => item.Span.Start.Position).First();
            return Place(view, first.Span.Start, out string path, out int line)
                ? new EditorProblem { Span = first.Span, Message = first.Message, Path = path, Line = line } : null;
        }

        /// <summary>The file and line of a point. The editor can show a projection of the file, as it does for Razor pages.</summary>
        internal bool Place(ITextView view, SnapshotPoint point, out string path, out int line)
        {
            path = null;
            line = 0;
            var buffer = view.TextDataModel.DocumentBuffer;
            if (!Documents.TryGetTextDocument(buffer, out var document) || !System.IO.Path.IsPathRooted(document.FilePath)) return false;
            var inFile = point.Snapshot.TextBuffer == buffer ? point : view.BufferGraph.MapDownToBuffer(point, PointTrackingMode.Positive, buffer, PositionAffinity.Successor);
            if (inFile == null) return false;
            path = document.FilePath;
            line = inFile.Value.GetContainingLine().LineNumber + 1;
            return true;
        }

        private ITagAggregator<IErrorTag> Tags(ITextView view) => view.Properties.GetOrCreateSingletonProperty(typeof(EditorProblems), () =>
        {
            var tags = Taggers.CreateTagAggregator<IErrorTag>(view);
            view.Closed += (s, e) => tags.Dispose();
            return tags;
        });

        private static string PlainText(object content) =>
            content is string text ? text
            : content is ClassifiedTextElement line ? string.Concat(line.Runs.Select(run => run.Text))
            : content is ContainerElement box ? string.Join(" ", box.Elements.Select(PlainText)) : "";
    }

    // ---- Light bulb ----

    [Export(typeof(ISuggestedActionsSourceProvider))]
    [Name("eXclaude code")]
    [ContentType("code")]
    internal sealed class ProblemActionsProvider : ISuggestedActionsSourceProvider
    {
        [Import]
        internal EditorProblems Problems = null;

        public ISuggestedActionsSource CreateSuggestedActionsSource(ITextView view, ITextBuffer buffer) =>
            view == null || buffer != view.TextDataModel.DocumentBuffer ? null : new ProblemActions(Problems, view);
    }

    /// <summary>Offers help with the problem at the caret, next to the fixes of the language.</summary>
    internal sealed class ProblemActions : ISuggestedActionsSource
    {
        private readonly EditorProblems problems;
        private readonly ITextView view;

        internal ProblemActions(EditorProblems problems, ITextView view)
        {
            this.problems = problems;
            this.view = view;
        }

        // The editor asks again by itself when the caret or the problems change.
        public event EventHandler<EventArgs> SuggestedActionsChanged { add { } remove { } }

        public async Task<bool> HasSuggestedActionsAsync(ISuggestedActionCategorySet categories, SnapshotSpan range, CancellationToken token)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            return Find(range) != null;
        }

        public IEnumerable<SuggestedActionSet> GetSuggestedActions(ISuggestedActionCategorySet categories, SnapshotSpan range, CancellationToken token)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var problem = Find(range);
            if (problem == null) return Enumerable.Empty<SuggestedActionSet>();
            return new[]
            {
                new SuggestedActionSet(PredefinedSuggestedActionCategoryNames.CodeFix, new[]
                {
                    new ProblemAction("Fix with eXclaude code", problem, true), new ProblemAction("Explain with eXclaude code", problem, false)
                }, null, SuggestedActionSetPriority.Low, problem.Span)
            };
        }

        private EditorProblem Find(SnapshotSpan range)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (view.IsClosed) return null;
            var caret = view.Caret.Position.BufferPosition;
            return problems.Find(view, range, caret.Snapshot == range.Snapshot ? caret : (SnapshotPoint?)null);
        }

        public bool TryGetTelemetryId(out Guid id)
        {
            id = Guid.Empty;
            return false;
        }

        public void Dispose() { }
    }

    internal sealed class ProblemAction : ISuggestedAction
    {
        private readonly EditorProblem problem;
        private readonly bool fix;

        internal ProblemAction(string name, EditorProblem problem, bool fix)
        {
            DisplayText = name;
            this.problem = problem;
            this.fix = fix;
        }

        public string DisplayText { get; }
        public ImageMoniker IconMoniker => default;
        public string IconAutomationText => null;
        public string InputGestureText => null;
        public bool HasActionSets => false;
        public bool HasPreview => false;
        public Task<IEnumerable<SuggestedActionSet>> GetActionSetsAsync(CancellationToken token) => Task.FromResult<IEnumerable<SuggestedActionSet>>(null);
        public Task<object> GetPreviewAsync(CancellationToken token) => Task.FromResult<object>(null);

        public void Invoke(CancellationToken token)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            BridgePackage.Ask(() => Questions.Error(problem.Path, problem.Line, problem.Message, fix));
        }

        public bool TryGetTelemetryId(out Guid id)
        {
            id = Guid.Empty;
            return false;
        }

        public void Dispose() { }
    }

    // ---- Tooltips ----

    [Export(typeof(IAsyncQuickInfoSourceProvider))]
    [Name("eXclaude code")]
    [Order(After = "RoslynQuickInfoProvider")]
    [ContentType("code")]
    internal sealed class TooltipLinksProvider : IAsyncQuickInfoSourceProvider
    {
        [Import]
        internal EditorProblems Problems = null;

        [Import]
        internal ITextStructureNavigatorSelectorService Navigators = null;

        [Import]
        internal IViewClassifierAggregatorService Classifiers = null;

        public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer buffer) => new TooltipLinks(this, buffer);
    }

    /// <summary>Adds links to the tooltips of problems and of names in code.</summary>
    internal sealed class TooltipLinks : IAsyncQuickInfoSource
    {
        private readonly TooltipLinksProvider services;
        private readonly ITextBuffer buffer;

        internal TooltipLinks(TooltipLinksProvider services, ITextBuffer buffer)
        {
            this.services = services;
            this.buffer = buffer;
        }

        public async Task<QuickInfoItem> GetQuickInfoItemAsync(IAsyncQuickInfoSession session, CancellationToken token)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(token);
            var view = session.TextView;
            // With a projection, each of its buffers asks.
            if (view.IsClosed || buffer != view.TextDataModel.DocumentBuffer) return null;
            var trigger = session.GetTriggerPoint(buffer.CurrentSnapshot);
            if (trigger == null) return null;
            var point = trigger.Value;

            var here = new SnapshotSpan(point, Math.Min(1, point.Snapshot.Length - point.Position));
            var problem = services.Problems.Find(view, here, point);
            if (problem != null)
            {
                return Item(problem.Span, new ClassifiedTextElement(
                    Link(session, "Fix with eXclaude code", () => Questions.Error(problem.Path, problem.Line, problem.Message, true)),
                    new ClassifiedTextRun(PredefinedClassificationTypeNames.Text, "   "),
                    Link(session, "Explain", () => Questions.Error(problem.Path, problem.Line, problem.Message, false))));
            }

            // While debugging, this place belongs to the value of the variable.
            if (KnownUIContexts.DebuggingContext.IsActive || point.Position == point.Snapshot.Length) return null;
            var word = services.Navigators.GetTextStructureNavigator(buffer).GetExtentOfWord(point);
            if (!word.IsSignificant || !IsName(view, word.Span) || !services.Problems.Place(view, point, out string path, out int line)) return null;
            string name = word.Span.GetText();
            return Item(word.Span, new ClassifiedTextElement(Link(session, "Describe with eXclaude code", () => Questions.Symbol(path, line, name))));
        }

        private bool IsName(ITextView view, SnapshotSpan word) => services.Classifiers.GetClassifier(view).GetClassificationSpans(word)
            .Any(item => item.Span.Contains(word) && (item.ClassificationType.IsOfType(PredefinedClassificationTypeNames.Identifier) ||
                // The names that Roslyn tells apart, such as "method name". Those of XML comments have a dash.
                Regex.IsMatch(item.ClassificationType.Classification, "^[a-z ]+ name$")));

        private static QuickInfoItem Item(SnapshotSpan span, object content) =>
            new QuickInfoItem(span.Snapshot.CreateTrackingSpan(span, SpanTrackingMode.EdgeInclusive), content);

        private static ClassifiedTextRun Link(IAsyncQuickInfoSession session, string text, Func<Question> question) =>
            new ClassifiedTextRun(PredefinedClassificationTypeNames.Text, text, () =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                _ = session.DismissAsync();
                BridgePackage.Ask(question);
            });

        public void Dispose() { }
    }

    // ---- Data tips ----

    /// <summary>Notes which expression the mouse rested on last. The debugger does not tell for which one it shows a data tip.</summary>
    [Export(typeof(IWpfTextViewCreationListener))]
    [ContentType("code")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class HoverTracker : IWpfTextViewCreationListener
    {
        internal static string Expression { get; private set; }

        public void TextViewCreated(IWpfTextView view) => view.MouseHover += (s, e) =>
        {
            var line = view.TextSnapshot.GetLineFromPosition(e.Position);
            string found = ExpressionAt(line.GetText(), e.Position - line.Start.Position);
            if (found != null) Expression = found;
        };

        /// <summary>The name at the column with what it belongs to, such as "order.Customer" when the column is in "Customer".</summary>
        internal static string ExpressionAt(string line, int column)
        {
            foreach (Match match in Regex.Matches(line, @"[\w@$]+(?:\s*(?:\?\.|\.|->|::)\s*[\w@$]+)*"))
            {
                if (column < match.Index || column >= match.Index + match.Length) continue;
                int end = column;
                while (end < line.Length && Regex.IsMatch(line[end].ToString(), @"[\w@$]")) end++;
                if (end == column) return null;
                string name = line.Substring(match.Index, end - match.Index);
                return char.IsDigit(name[0]) ? null : name;
            }
            return null;
        }
    }
}
