using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio.Shell;

namespace StudioBridge
{
    /// <summary>Where the debugger is paused, in words.</summary>
    internal static class DebugContext
    {
        private const int MaxFrames = 40, MaxLocals = 30, MaxValue = 300, Timeout = 3000;

        /// <summary>The call stack, and the local variables of the selected frame.</summary>
        internal static string Describe()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var debugger = Paused();
            var text = new StringBuilder("Call stack:\n");
            try
            {
                var frames = debugger.CurrentThread?.StackFrames;
                int count = Math.Min(frames?.Count ?? 0, MaxFrames);
                for (int i = 1; i <= count; i++) AppendFrame(text, frames.Item(i));
            }
            // The thread can have no readable stack. What was found is still useful.
            catch (Exception error) when (IsUnreadable(error)) { }
            try
            {
                var frame = debugger.CurrentStackFrame;
                var locals = frame?.Locals;
                int count = Math.Min(locals?.Count ?? 0, MaxLocals);
                if (count > 0) text.Append("\nLocal variables in ").Append(frame.FunctionName).Append(":\n");
                for (int i = 1; i <= count; i++) text.Append("   ").AppendLine(Text(locals.Item(i)));
            }
            catch (Exception error) when (IsUnreadable(error)) { }
            return text.ToString();
        }

        /// <summary>The name, type and value of an expression in the selected frame.</summary>
        internal static string Value(string expression)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var debugger = Paused();
            try { return Text(debugger.GetExpression(expression, false, Timeout)); }
            catch (Exception error) when (IsUnreadable(error)) { return expression; }
        }

        private static EnvDTE.Debugger Paused()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var debugger = EditorContext.Service<EnvDTE80.DTE2>(typeof(EnvDTE.DTE)).Debugger;
            if (debugger.CurrentMode != EnvDTE.dbgDebugMode.dbgBreakMode) throw new InvalidOperationException("The debugger is not paused.");
            return debugger;
        }

        private static string Text(EnvDTE.Expression item)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string value = item.Value ?? "";
            return $"{item.Name} ({item.Type}) = {(value.Length > MaxValue ? value.Substring(0, MaxValue) + "…" : value)}";
        }

        private static void AppendFrame(StringBuilder text, EnvDTE.StackFrame frame)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try { text.Append("   ").Append(frame.FunctionName); }
            catch (Exception error) when (IsUnreadable(error)) { text.Append("[Unknown]"); }
            try
            {
                if (frame is EnvDTE90a.StackFrame2 place && !string.IsNullOrEmpty(place.FileName)) text.Append(" in ").Append(place.FileName).Append(':').Append(place.LineNumber);
            }
            // Frames without symbols have no place.
            catch (Exception error) when (IsUnreadable(error)) { }
            text.AppendLine();
        }

        /// <summary>Debug engines differ in what they support, and say so with different errors.</summary>
        private static bool IsUnreadable(Exception error) =>
            error is COMException || error is NotImplementedException || error is ArgumentException || error is InvalidCastException;
    }
}
