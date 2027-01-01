using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;

namespace StudioBridge
{
    internal static class EditorContext
    {
        internal static T Service<T>(Type type) where T : class
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return Package.GetGlobalService(type) as T
                ?? throw new InvalidOperationException("Visual Studio service unavailable: " + type.Name);
        }

        internal static string SolutionPath()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var solution = Service<IVsSolution>(typeof(SVsSolution));
            ErrorHandler.ThrowOnFailure(solution.GetSolutionInfo(out _, out string file, out _));
            return string.IsNullOrEmpty(file) ? null : Path.GetFullPath(file);
        }

        internal static string Diagnostics()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var dte = Service<EnvDTE80.DTE2>(typeof(EnvDTE.DTE));
            var list = dte.ToolWindows.ErrorList;
            var summary = new StringBuilder();
            if (list.SelectedItems is Array selected)
            {
                foreach (var item in selected)
                {
                    if (item is EnvDTE80.ErrorItem diagnostic) AppendDiagnostic(summary, diagnostic);
                    if (summary.Length >= 12000) break;
                }
            }
            if (summary.Length == 0)
            {
                var items = list.ErrorItems;
                int count = Math.Min(items.Count, 100);
                for (int i = 1; i <= count && summary.Length < 12000; i++)
                {
                    var item = items.Item(i);
                    if (item.ErrorLevel == EnvDTE80.vsBuildErrorLevel.vsBuildErrorLevelHigh)
                        AppendDiagnostic(summary, item);
                }
            }
            if (summary.Length == 0)
                throw new InvalidOperationException("Select a diagnostic in the Error List or build the solution to collect errors.");
            return summary.ToString();
        }

        private static void AppendDiagnostic(StringBuilder output, EnvDTE80.ErrorItem item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            output.AppendLine($"{item.Project} · {Path.GetFileName(item.FileName)} ({item.Line},{item.Column}) — {item.Description}");
        }

        internal static EditorSnapshot Capture(bool entireFile)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var manager = Service<IVsTextManager>(typeof(SVsTextManager));
            ErrorHandler.ThrowOnFailure(manager.GetActiveView(0, null, out IVsTextView view));
            if (view == null) throw new InvalidOperationException("Open a text document first.");
            ErrorHandler.ThrowOnFailure(view.GetBuffer(out IVsTextLines buffer));
            var path = DocumentPath(buffer);
            string original = Text(buffer);
            int startLine = 0, startColumn = 0;
            ErrorHandler.ThrowOnFailure(buffer.GetLastLineIndex(out int endLine, out int endColumn));
            if (!entireFile)
            {
                ErrorHandler.ThrowOnFailure(view.GetSelection(out startLine, out startColumn, out endLine, out endColumn));
                if (startLine > endLine || startLine == endLine && startColumn > endColumn)
                {
                    (startLine, endLine) = (endLine, startLine);
                    (startColumn, endColumn) = (endColumn, startColumn);
                }
            }
            ErrorHandler.ThrowOnFailure(buffer.GetPositionOfLineIndex(startLine, startColumn, out int start));
            ErrorHandler.ThrowOnFailure(buffer.GetPositionOfLineIndex(endLine, endColumn, out int end));
            string selected = original.Substring(start, end - start);
            if (!entireFile)
            {
                ErrorHandler.ThrowOnFailure(view.GetSelectedText(out string actual));
                if (selected.Length == 0 || selected != actual)
                    throw new InvalidOperationException("Select a single continuous range of text.");
            }
            if (selected.Length > 120000) throw new InvalidOperationException("Attach a smaller selection (up to 120,000 characters).");
            var span = new TextSpan { iStartLine = startLine, iStartIndex = startColumn, iEndLine = endLine, iEndIndex = endColumn };
            return new EditorSnapshot(buffer, path, SolutionPath(), original, span, start, selected);
        }

        internal static string DocumentPath(IVsTextLines buffer)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(buffer is IPersistFileFormat document))
                throw new InvalidOperationException("Choose a file-backed text editor.");
            ErrorHandler.ThrowOnFailure(document.GetCurFile(out string path, out _));
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path))
                throw new InvalidOperationException("Save the document once before attaching it.");
            return Path.GetFullPath(path);
        }

        internal static string Text(IVsTextLines buffer)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ErrorHandler.ThrowOnFailure(buffer.GetSize(out int length));
            if (length > 4000000) throw new InvalidOperationException("This document exceeds the 4 million character limit.");
            ErrorHandler.ThrowOnFailure(buffer.GetLastLineIndex(out int line, out int column));
            ErrorHandler.ThrowOnFailure(buffer.GetLineText(0, 0, line, column, out string text));
            return text ?? "";
        }
    }

    internal sealed class EditorSnapshot
    {
        private readonly IVsTextLines buffer;
        private readonly string original;
        private readonly TextSpan span;
        private readonly int start;
        internal string FileName { get; }
        internal string Solution { get; }
        internal string Selected { get; }
        internal string Label => $"{Path.GetFileName(FileName)}  ·  L{span.iStartLine + 1}–{span.iEndLine + 1}";
        public override string ToString() => Label;

        internal EditorSnapshot(IVsTextLines buffer, string file, string solution, string original,
            TextSpan span, int start, string selected)
        {
            this.buffer = buffer;
            FileName = file;
            Solution = solution;
            this.original = original;
            this.span = span;
            this.start = start;
            Selected = selected;
        }

        internal void CheckCurrent()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var table = EditorContext.Service<IVsRunningDocumentTable>(typeof(SVsRunningDocumentTable));
            ErrorHandler.ThrowOnFailure(table.FindAndLockDocument((uint)_VSRDTFLAGS.RDT_NoLock, FileName,
                out _, out _, out IntPtr data, out _));
            try
            {
                if (data == IntPtr.Zero || !ReferenceEquals(Marshal.GetObjectForIUnknown(data), buffer) ||
                    !string.Equals(Solution, EditorContext.SolutionPath(), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(FileName, EditorContext.DocumentPath(buffer), StringComparison.OrdinalIgnoreCase) ||
                    EditorContext.Text(buffer) != original)
                    throw new InvalidOperationException("Document changed or closed. Attach it again and request a fresh edit.");
            }
            finally
            {
                if (data != IntPtr.Zero) Marshal.Release(data);
            }
        }

        internal string Normalize(string replacement)
        {
            if (replacement.IndexOf('\0') >= 0) throw new InvalidDataException("Invalid replacement text.");
            var lineBreak = original.Contains("\r\n") ? "\r\n" : "\n";
            return replacement.Replace("\r\n", "\n").Replace("\n", lineBreak);
        }

        internal IVsWindowFrame Preview(string replacement)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            CheckCurrent();
            var diff = EditorContext.Service<IVsDifferenceService>(typeof(SVsDifferenceService));
            string updated = original.Remove(start, Selected.Length).Insert(start, replacement);
            string prefix = Path.Combine(Path.GetTempPath(), "StudioBridge-" + Guid.NewGuid().ToString("N"));
            string left = prefix + "-before" + Path.GetExtension(FileName);
            string right = prefix + "-after" + Path.GetExtension(FileName);
            try
            {
                File.WriteAllText(left, original, Encoding.UTF8);
                File.WriteAllText(right, updated, Encoding.UTF8);
                var flags = __VSDIFFSERVICEOPTIONS.VSDIFFOPT_LeftFileIsTemporary |
                            __VSDIFFSERVICEOPTIONS.VSDIFFOPT_RightFileIsTemporary;
                return diff.OpenComparisonWindow2(left, right, "Review · " + Label, FileName,
                    "Current buffer", "Proposed edit", null, null, (uint)flags)
                    ?? throw new InvalidOperationException("Could not open the comparison window.");
            }
            catch
            {
                File.Delete(left);
                File.Delete(right);
                throw;
            }
        }

        internal void Apply(string replacement)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            CheckCurrent();
            IntPtr text = Marshal.StringToCoTaskMemUni(replacement);
            try
            {
                ErrorHandler.ThrowOnFailure(buffer.ReplaceLines(span.iStartLine, span.iStartIndex,
                    span.iEndLine, span.iEndIndex, text, replacement.Length, new TextSpan[1]));
            }
            finally
            {
                Marshal.FreeCoTaskMem(text);
            }
        }
    }
}
