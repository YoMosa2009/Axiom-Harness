using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Malx_AI.Agent;
using Malx_AI.Remote;

namespace Malx_AI
{
    /// <summary>The Remote Control: off until the person clicks it in the Workplace, and off again when the app closes.</summary>
    public partial class MainWindow
    {
        private RemoteControl? _remote;
        private RemoteControlWindow? _remoteWindow;

        private RemoteControl Remote
        {
            get
            {
                if (_remote == null)
                {
                    _remote = new RemoteControl(new RemoteWorkplace(this));
                    _remote.Changed += () => Dispatcher.InvokeAsync(() => WorkplaceViewControl.ShowRemoteControlState(_remote.IsOn));
                }
                return _remote;
            }
        }

        private void SetUpRemoteControl() => WorkplaceViewControl.RemoteControlRequested += () =>
        {
            if (_remoteWindow != null)
            {
                _remoteWindow.Activate();
                return;
            }
            _remoteWindow = new RemoteControlWindow(Remote) { Owner = this };
            _remoteWindow.Closed += (_, _) => _remoteWindow = null;
            _remoteWindow.Show();
        };

        private sealed class RemoteWorkplace(MainWindow window) : IRemoteWorkplace
        {
            private WorkplaceView Work => window.WorkplaceViewControl;

            public Task<T> OnUiAsync<T>(Func<Task<T>> work) => window.Dispatcher.InvokeAsync(work).Task.Unwrap();

            public RemoteSource Read() => Work.ReadForRemote() with
            {
                Chats = window._workplaceChats.Keys.OrderByDescending(id => window._workplaceUpdatedAt.GetValueOrDefault(id)).Select(id => new RemoteChat(id,
                    window._workplaceChatNames.GetValueOrDefault(id, "New session"),
                    WorkplaceSessionTitleGenerator.ShortProjectLabel(window._workplaceProjectFolders.GetValueOrDefault(id, string.Empty)), id == window._currentWorkplaceChatId)).ToList()
            };

            public Task<string?> SendAsync(string text)
            {
                Work.SendFromRemote(text);
                return Task.FromResult<string?>(null);
            }

            public string? OpenChat(int id)
            {
                if (Work.Situation.Working)
                    return "Wait for the run to finish, or stop it, before you open another chat.";
                if (!window._workplaceChats.ContainsKey(id))
                    return "That chat is gone.";
                if (id != window._currentWorkplaceChatId)
                    window.LoadWorkplaceChat(id, window._workplaceChatNames.GetValueOrDefault(id, "New session"));
                return null;
            }

            public async Task<string?> UndoAsync(WorkplaceChatMessage message)
            {
                await Work.UndoFromRemoteAsync(message);
                return null;
            }

            public void Approve(bool yes) => Work.ApproveFromRemote(yes);
            public void Answer(IReadOnlyList<AskAnswer> answers) => Work.AnswerFromRemote(answers);
            public void Stop() => Work.StopFromRemote();
            public void PauseGoal() => Work.PauseGoalFromRemote();
            public void ResumeGoal() => Work.ResumeGoalFromRemote();

            public void Note(string text)
            {
                Work.LogRemote(text);
                window.ShowTransientStatus(text);
            }
        }
    }
}
