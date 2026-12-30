using Avalonia.Threading;
using Axiom.Core.Workplace;
using Malx_AI.Remote;

namespace Axiom.Desktop.Views;

/// <summary>The Remote Control: off until the person clicks it in the Workplace, and off again when the app closes.</summary>
public sealed partial class MainWindow
{
    private RemoteControl? _remote;
    private RemoteControlWindow? _remoteWindow;

    internal RemoteControl? RemoteShown => _remote;
    internal RemoteControlWindow? RemoteWindow => _remoteWindow;

    private void OpenRemoteControl()
    {
        if (_remote == null)
        {
            _remote = new RemoteControl(new WorkspaceRemote(_workplace!.Workspace, ShowStatus));
            _remote.Changed += () => Dispatcher.UIThread.Post(() => _workplace!.ShowRemoteControlState(_remote.IsOn));
        }
        if (_remoteWindow != null)
        {
            _remoteWindow.Activate();
            return;
        }
        _remoteWindow = new RemoteControlWindow(_remote);
        _remoteWindow.Closed += (_, _) => _remoteWindow = null;
        _remoteWindow.Show(this);
    }
}
