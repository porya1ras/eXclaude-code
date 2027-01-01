using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.Shell;

namespace StudioBridge
{
    /// <summary>A question that a button somewhere in Visual Studio asks in the chat.</summary>
    internal sealed class Question
    {
        internal string Text { get; set; }

        /// <summary>What Visual Studio shows at that place, such as a part of the output. Null if the text says it all.</summary>
        internal string Details { get; set; }
        internal string Label { get; set; }
        internal string Icon { get; set; }

        /// <summary>False if the person completes the question before it is sent.</summary>
        internal bool Sends { get; set; } = true;
    }

    /// <summary>Makes the questions, each from what is selected in the window that its button belongs to.</summary>
    internal static class Questions
    {
        private const int MaxDetails = 20000, OutputLines = 200;

        // ---- Editor ----

        internal static Question Explain()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return About("Explain {0}.");
        }

        internal static Question Review()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return About("Review {0}. Look for bugs, edge cases and code that is hard to follow, and do not change anything yet.", true);
        }

        internal static Question Optimize()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return About("Optimize {0} for performance, maintainability and reliability. Keep what the code does and its style, and change only these lines.", true);
        }

        internal static Question Comments()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return About("Write comments for {0}. Use the documentation format of the language, and do not change the code itself.");
        }

        internal static Question Tests()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return About("Write unit tests for {0}. Use the test framework and the conventions that this solution already has.");
        }

        internal static Question AddCode()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var state = Editor();
            return new Question { Text = Workspace.Mention(EditorContext.Folder(), state.Path, state.StartLine, state.EndLine), Sends = false };
        }

        private static EditorState Editor()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return EditorContext.Active() ?? throw new InvalidOperationException("Open a saved file in the editor first.");
        }

        private static Question About(string text, bool needsSelection = false)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var state = Editor();
            if (needsSelection && !state.HasSelection) throw new InvalidOperationException("Select the code first.");
            string folder = EditorContext.Folder();
            string code = state.HasSelection
                ? "the code in " + Workspace.Mention(folder, state.Path, state.StartLine, state.EndLine)
                : "the code around line " + state.CaretLine + " of " + Workspace.Mention(folder, state.Path);
            return new Question { Text = string.Format(text, code) };
        }

        internal static Question Error(string path, int line, string message, bool fix)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return new Question { Text = (fix ? "Fix this problem in " : "Explain this problem and how to fix it, in ") +
                Workspace.Mention(EditorContext.Folder(), path, line) + ": " + message };
        }

        internal static Question Symbol(string path, int line, string name)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return new Question { Text = $"Describe what `{name}` is and how it is used here, in {Workspace.Mention(EditorContext.Folder(), path, line)}." };
        }

        // ---- Tool windows ----

        internal static Question Errors(bool fix)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string errors = EditorContext.Diagnostics();
            int count = Diff.Lines(errors).Length;
            string these = count == 1 ? "this problem" : "these problems";
            return new Question
            {
                Text = fix ? $"Fix {these} from the Error List." : $"Explain {these} from the Error List, and how to fix {(count == 1 ? "it" : "them")}.",
                Details = "From the Visual Studio Error List:\n" + errors, Label = count == 1 ? "1 problem" : count + " problems", Icon = "warning"
            };
        }

        internal static Question Output()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EnvDTE.OutputWindowPane pane;
            try { pane = Dte().ToolWindows.OutputWindow.ActivePane; }
            catch (Exception error) when (error is COMException || error is ArgumentException) { pane = null; }
            if (pane == null) throw new InvalidOperationException("The Output window is empty.");
            var document = pane.TextDocument;
            string text = document.Selection.Text;
            bool selected = !string.IsNullOrWhiteSpace(text);
            if (!selected)
            {
                var start = document.EndPoint.CreateEditPoint();
                start.LineUp(OutputLines);
                start.StartOfLine();
                text = start.GetText(document.EndPoint);
            }
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("The Output window is empty.");
            return new Question
            {
                Text = "Explain this output. If it shows a problem, tell me the cause and how to fix it.",
                Details = $"{(selected ? "Selected in" : "The end of")} the Visual Studio Output window, “{pane.Name}”:\n{End(text)}",
                Label = "Output: " + pane.Name, Icon = "code"
            };
        }

        internal static bool IsOutputActive()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try { return string.Equals(Dte().ActiveWindow?.ObjectKind, EnvDTE.Constants.vsWindowKindOutput, StringComparison.OrdinalIgnoreCase); }
            catch (COMException) { return false; }
        }

        internal static Question Variable()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            // Each row has the name, the value and the type, after the columns for the tree.
            string rows = CopySelection();
            string name = rows.Split('\t', '\r', '\n').Select(cell => cell.Trim()).FirstOrDefault(cell => cell.Length > 0 && cell != "+" && cell != "-");
            if (name == null) throw new InvalidOperationException("Select a variable first.");
            return Variable(name, rows);
        }

        internal static Question DataTip()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string name = HoverTracker.Expression ?? throw new InvalidOperationException("Point at a variable in the editor first.");
            return Variable(name, DebugContext.Value(name));
        }

        private static Question Variable(string name, string value)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return new Question
            {
                Text = $"Explain the value of `{name}` at this point, and whether it looks wrong.",
                Details = $"The Visual Studio debugger is paused. The variable is:\n{End(value)}\n\n{DebugContext.Describe()}", Label = name, Icon = "search"
            };
        }

        internal static Question CallStack()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return new Question
            {
                Text = "Analyze this call stack. What is the thread doing, and why is it paused here?",
                Details = "The Visual Studio debugger is paused.\n" + DebugContext.Describe(), Label = "Call stack", Icon = "plan"
            };
        }

        internal static Question Test(bool fix)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string tests = CopySelection();
            if (string.IsNullOrWhiteSpace(tests)) throw new InvalidOperationException("Visual Studio did not say which test is selected. Select it again, or name it in the chat.");
            return new Question
            {
                Text = fix
                    ? "Find out why what I selected in Test Explorer fails, and fix the cause. Then run it again to check the fix."
                    : "Explain why what I selected in Test Explorer fails. Run it if you need its output, and do not change anything yet.",
                Details = "Selected in the Visual Studio Test Explorer:\n" + End(tests), Label = "Test Explorer", Icon = "check"
            };
        }

        // ---- Git ----

        internal static Question Changes() => new Question
        {
            Text = "Review my uncommitted changes, including new files. Look for bugs, edge cases and things I forgot, and do not change anything yet."
        };

        internal static Question CommitMessage() => new Question
        {
            Text = "Write a commit message for my staged changes, or for all my changes if nothing is staged. Follow the style of the recent commits. Do not commit."
        };

        internal static Question Commit(bool review)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var commits = SelectedCommits();
            if (commits.Count == 0) throw new InvalidOperationException("Visual Studio did not say which commit is selected. Give its ID in the chat.");
            string names = (commits.Count == 1 ? "commit " : "commits ") + string.Join(", ", commits);
            return review
                ? new Question { Text = $"Review the {names}. Explain what changed, and look for bugs and edge cases. Do not change anything yet." }
                : new Question { Text = names, Sends = false };
        }

        /// <summary>The Git window has no interface for other extensions, so this looks for the commits in the list that it shows.</summary>
        private static List<string> SelectedCommits()
        {
            for (var at = Keyboard.FocusedElement as DependencyObject; at != null; at = Parent(at))
            {
                var commits = CommitsIn(at);
                if (commits.Count > 0) return commits;
            }
            foreach (Window window in Application.Current.Windows)
            {
                var open = new Stack<DependencyObject>();
                open.Push(window);
                while (open.Count > 0)
                {
                    var at = open.Pop();
                    if (at is UIElement element && !element.IsVisible) continue;
                    var commits = CommitsIn(at);
                    if (commits.Count > 0) return commits;
                    for (int i = VisualTreeHelper.GetChildrenCount(at) - 1; i >= 0; i--) open.Push(VisualTreeHelper.GetChild(at, i));
                }
            }
            return new List<string>();
        }

        private static DependencyObject Parent(DependencyObject element) =>
            element is Visual || element is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

        private static List<string> CommitsIn(DependencyObject view)
        {
            IEnumerable items = view is ListBox list ? list.SelectedItems
                : view is MultiSelector many ? many.SelectedItems
                : view is Selector one && one.SelectedItem != null ? new[] { one.SelectedItem } : null;
            return items == null ? new List<string>() : items.Cast<object>().Select(CommitId).Where(id => id != null).Distinct().ToList();
        }

        private static string CommitId(object item)
        {
            if (item == null || item.GetType().Name.IndexOf("Commit", StringComparison.Ordinal) < 0) return null;
            string id = item.GetType().GetProperty("Id")?.GetValue(item)?.ToString();
            return id != null && Regex.IsMatch(id, "^[0-9a-fA-F]{40}$") ? id : null;
        }

        // ---- Shared ----

        private static EnvDTE80.DTE2 Dte()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return EditorContext.Service<EnvDTE80.DTE2>(typeof(EnvDTE.DTE));
        }

        private static string End(string text) => text.Length <= MaxDetails ? text.Trim() : "…" + text.Substring(text.Length - MaxDetails).Trim();

        /// <summary>
        /// What the active tool window copies. The debugger windows and Test Explorer tell other extensions what is selected in no other way.
        /// The clipboard gets its content back.
        /// </summary>
        private static string CopySelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var dte = Dte();
            // In an editor, Copy would take the line at the caret.
            if (dte.ActiveWindow?.Kind == "Document") return "";
            DataObject kept = null;
            try
            {
                kept = KeepClipboard();
                Clipboard.Clear();
                dte.ExecuteCommand("Edit.Copy");
                return Clipboard.ContainsText() ? Clipboard.GetText() : "";
            }
            // Copy is not available there, or another program is holding the clipboard.
            catch (ExternalException) { return ""; }
            finally
            {
                try { if (kept != null) Clipboard.SetDataObject(kept, true); }
                catch (ExternalException) { }
            }
        }

        private static DataObject KeepClipboard()
        {
            var current = Clipboard.GetDataObject();
            if (current == null) return null;
            var kept = new DataObject();
            foreach (string format in current.GetFormats(false))
            {
                object data;
                // A program can offer a format that it then cannot deliver.
                try { data = current.GetData(format, false); }
                catch (Exception error) when (error is ExternalException || error is OutOfMemoryException || error is IOException) { continue; }
                if (data != null) kept.SetData(format, data, false);
            }
            return kept.GetFormats(false).Length == 0 ? null : kept;
        }
    }
}
