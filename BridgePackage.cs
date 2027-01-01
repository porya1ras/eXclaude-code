using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace StudioBridge
{
    [Guid("E1D97CDA-A3F4-42FD-9393-B38A0CA64061")]
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(ChatWindow), Style = VsDockStyle.Tabbed, Window = ToolWindowGuids80.SolutionExplorer)]
    // The button in the Git Changes window must be there before anyone uses the chat.
    [ProvideAutoLoad(VSConstants.UICONTEXT.RepositoryOpen_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
    public sealed class BridgePackage : AsyncPackage
    {
        private static readonly Guid Commands = new Guid("BC93CB32-F39D-49F5-9BC3-24EC7DF6BA58");

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            var menu = await GetServiceAsync(typeof(IMenuCommandService)) as IMenuCommandService
                ?? throw new InvalidOperationException("Visual Studio menu service unavailable.");
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            menu.AddCommand(new MenuCommand((s, e) => Open(() => panel => panel.ActivateChat(false)), new CommandID(Commands, 0x0100)));
            menu.AddCommand(new MenuCommand((s, e) => Open(() => panel => panel.ActivateChat(true)), new CommandID(Commands, 0x0101)));

            void Add(int id, Func<Question> question, Action<OleMenuCommand> update = null)
            {
                var command = new OleMenuCommand((s, e) => AskQuestion(question), new CommandID(Commands, id));
                if (update != null) command.BeforeQueryStatus += (s, e) => update(command);
                menu.AddCommand(command);
            }
            void NeedsSelection(OleMenuCommand command)
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                command.Enabled = EditorContext.Active()?.HasSelection == true;
            }
            Add(0x0110, Questions.Explain);
            Add(0x0111, Questions.Review, NeedsSelection);
            Add(0x0112, Questions.Optimize, NeedsSelection);
            Add(0x0113, Questions.Comments);
            Add(0x0114, Questions.Tests);
            Add(0x0115, Questions.AddCode);
            Add(0x0120, () => Questions.Errors(false));
            Add(0x0121, () => Questions.Errors(true));
            // Find Results has the same menu.
            Add(0x0130, Questions.Output, command => command.Visible = Questions.IsOutputActive());
            Add(0x0140, Questions.Variable);
            Add(0x0141, Questions.DataTip);
            Add(0x0142, Questions.CallStack);
            Add(0x0150, () => Questions.Test(false));
            Add(0x0151, () => Questions.Test(true));
            Add(0x0160, () => Questions.Commit(true));
            Add(0x0161, () => Questions.Commit(false));
            Add(0x0162, Questions.Changes);
            Add(0x0163, Questions.CommitMessage);
            CommitButton.Attach();
        }

        /// <summary>Asks a question in the chat. Editor parts can call this before the package is loaded.</summary>
        internal static void Ask(Func<Question> question)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var id = typeof(BridgePackage).GUID;
            ErrorHandler.ThrowOnFailure(EditorContext.Service<IVsShell>(typeof(SVsShell)).LoadPackage(ref id, out IVsPackage package));
            ((BridgePackage)package).AskQuestion(question);
        }

        private void AskQuestion(Func<Question> question)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Open(() =>
            {
                var asked = question();
                return panel => panel.Ask(asked);
            });
        }

        /// <summary>Shows the chat. What to do there is prepared first, while the window that the command came from is still active.</summary>
        private void Open(Func<Action<ChatPanel>> prepare)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var then = prepare();
                var pane = (ChatWindow)FindToolWindow(typeof(ChatWindow), 0, true);
                ErrorHandler.ThrowOnFailure(((IVsWindowFrame)pane.Frame).Show());
                then(pane.Panel);
            }
            catch (Exception error)
            {
                VsShellUtilities.ShowMessageBox(this, error.Message, "eXclaude code",
                    OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
            }
        }
    }

    [Guid("F8D4B093-4722-489D-AAC9-02673256C014")]
    public sealed class ChatWindow : ToolWindowPane
    {
        internal ChatPanel Panel { get; }

        public ChatWindow() : base(null)
        {
            Caption = "eXclaude code";
            Content = Panel = new ChatPanel { ToggleExpanded = ToggleExpanded };
        }

        private void ToggleExpanded()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var frame = (IVsWindowFrame)Frame;
            ErrorHandler.ThrowOnFailure(frame.GetProperty((int)__VSFPROPID.VSFPROPID_FrameMode, out object current));
            var next = (VSFRAMEMODE)(int)current == VSFRAMEMODE.VSFM_MdiChild ? VSFRAMEMODE.VSFM_Dock : VSFRAMEMODE.VSFM_MdiChild;
            ErrorHandler.ThrowOnFailure(frame.SetProperty((int)__VSFPROPID.VSFPROPID_FrameMode, next));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Panel != null)
            {
                ThreadHelper.JoinableTaskFactory.Run(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    Panel.Shutdown();
                });
            }
            base.Dispose(disposing);
        }
    }
}
