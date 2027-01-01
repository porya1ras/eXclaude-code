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

        /// <summary>The folder of the open solution, or the folder opened without one. Null if neither is open.</summary>
        internal static string Folder()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var solution = Service<IVsSolution>(typeof(SVsSolution));
            ErrorHandler.ThrowOnFailure(solution.GetSolutionInfo(out string folder, out string file, out _));
            string path = string.IsNullOrEmpty(file) ? folder : Path.GetDirectoryName(file);
            return string.IsNullOrEmpty(path) ? null : Path.GetFullPath(path).TrimEnd('\\');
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
            output.AppendLine($"{item.Project} · {item.FileName} ({item.Line},{item.Column}) — {item.Description}");
        }

        /// <summary>The document and selection in the last active text editor, or null if there is none.</summary>
        internal static EditorState Active()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var manager = Service<IVsTextManager>(typeof(SVsTextManager));
            if (ErrorHandler.Failed(manager.GetActiveView(0, null, out IVsTextView view)) || view == null) return null;
            if (ErrorHandler.Failed(view.GetBuffer(out IVsTextLines buffer)) || !(buffer is IPersistFileFormat document)) return null;
            if (ErrorHandler.Failed(document.GetCurFile(out string path, out _)) || string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return null;
            var state = new EditorState { Path = Path.GetFullPath(path), Selection = "" };
            if (ErrorHandler.Succeeded(view.GetCaretPos(out int caretLine, out _))) state.CaretLine = caretLine + 1;
            if (ErrorHandler.Failed(view.GetSelection(out int startLine, out int startColumn, out int endLine, out int endColumn))) return state;
            if (startLine > endLine)
            {
                (startLine, endLine) = (endLine, startLine);
                (startColumn, endColumn) = (endColumn, startColumn);
            }
            if (startLine == endLine && startColumn == endColumn) return state;
            // A selection that ends at the start of a line does not include that line.
            if (endColumn == 0 && endLine > startLine) endLine--;
            state.StartLine = startLine + 1;
            state.EndLine = endLine + 1;
            if (ErrorHandler.Succeeded(view.GetSelectedText(out string text))) state.Selection = text ?? "";
            return state;
        }

        /// <summary>Saves edited documents below the folder, because Claude Code reads files from disk.</summary>
        internal static void SaveDocuments(string folder)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string root = folder.TrimEnd('\\') + "\\";
            foreach (EnvDTE.Document document in Service<EnvDTE80.DTE2>(typeof(EnvDTE.DTE)).Documents)
            {
                if (!document.Saved && document.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) document.Save();
            }
        }

        internal static void Open(string path, int line)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, path, VSConstants.LOGVIEWID.TextView_guid,
                out _, out _, out IVsWindowFrame frame, out IVsTextView view);
            frame?.Show();
            if (line < 1 || view == null) return;
            view.SetCaretPos(line - 1, 0);
            view.CenterLines(line - 1, 1);
        }

        /// <summary>Opens a comparison of two versions of the file. The result closes it again.</summary>
        internal static Action Compare(string path, string before, string after, string leftLabel = "Current file", string rightLabel = "Proposed edit")
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var service = Service<IVsDifferenceService>(typeof(SVsDifferenceService));
            string prefix = Path.Combine(Path.GetTempPath(), "StudioBridge-" + Guid.NewGuid().ToString("N"));
            string left = prefix + "-before" + Path.GetExtension(path);
            string right = prefix + "-after" + Path.GetExtension(path);
            try
            {
                File.WriteAllText(left, before, Encoding.UTF8);
                File.WriteAllText(right, after, Encoding.UTF8);
                var flags = __VSDIFFSERVICEOPTIONS.VSDIFFOPT_LeftFileIsTemporary |
                            __VSDIFFSERVICEOPTIONS.VSDIFFOPT_RightFileIsTemporary;
                var frame = service.OpenComparisonWindow2(left, right, "Claude · " + Path.GetFileName(path), path,
                    leftLabel, rightLabel, null, null, (uint)flags)
                    ?? throw new InvalidOperationException("Could not open the comparison window.");
                return () =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    try { frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave); }
                    catch (COMException) { }
                };
            }
            catch
            {
                File.Delete(left);
                File.Delete(right);
                throw;
            }
        }
    }

    /// <summary>The voice typing that is part of Windows. It types into the text box that has the focus.</summary>
    internal static class VoiceTyping
    {
        private const byte WindowsKey = 0x5B, H = 0x48;
        private const uint KeyUp = 2, Extended = 1;

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

        /// <summary>Presses Win+H, the only way that Windows offers to start it.</summary>
        internal static void Toggle()
        {
            keybd_event(WindowsKey, 0, Extended, UIntPtr.Zero);
            keybd_event(H, 0, 0, UIntPtr.Zero);
            keybd_event(H, 0, KeyUp, UIntPtr.Zero);
            keybd_event(WindowsKey, 0, Extended | KeyUp, UIntPtr.Zero);
        }
    }

    internal sealed class EditorState
    {
        internal string Path { get; set; }
        internal string Selection { get; set; }
        internal int CaretLine { get; set; }

        /// <summary>The lines are 0 without a selection.</summary>
        internal int StartLine { get; set; }
        internal int EndLine { get; set; }
        internal bool HasSelection => Selection.Length > 0;
    }
}
