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
    public sealed class BridgePackage : AsyncPackage
    {
        private static readonly Guid Commands = new Guid("BC93CB32-F39D-49F5-9BC3-24EC7DF6BA58");

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            var menu = await GetServiceAsync(typeof(IMenuCommandService)) as IMenuCommandService
                ?? throw new InvalidOperationException("Visual Studio menu service unavailable.");
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            menu.AddCommand(new MenuCommand((s, e) => Open(false), new CommandID(Commands, 0x0100)));
            menu.AddCommand(new MenuCommand((s, e) => Open(true), new CommandID(Commands, 0x0101)));
        }

        private void Open(bool mentionSelection)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var pane = (ChatWindow)FindToolWindow(typeof(ChatWindow), 0, true);
                ErrorHandler.ThrowOnFailure(((IVsWindowFrame)pane.Frame).Show());
                pane.Panel.ActivateChat(mentionSelection);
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
