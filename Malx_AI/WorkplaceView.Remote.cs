using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Malx_AI.Agent;
using Malx_AI.Remote;

namespace Malx_AI
{
    /// <summary>What the Remote Control sees of the Workplace and does in it. The window adds the list of chats.</summary>
    public partial class WorkplaceView
    {
        /// <summary>The approval as it stands on the screen. Set together with its words, so that a phone never sees one command's words for another.</summary>
        private RemoteApproval? _approvalShown;

        internal event Action? RemoteControlRequested;

        private void RemoteControlButton_Click(object sender, RoutedEventArgs e) => RemoteControlRequested?.Invoke();

        internal void ShowRemoteControlState(bool on)
        {
            RemoteControlDot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            RemoteControlButton.ToolTip = on ? "Remote Control is on" : RemoteTexts.Tip;
        }

        internal RemoteSource ReadForRemote() => new()
        {
            Title = _sessionTitle,
            Folder = WorkplaceSessionTitleGenerator.ShortProjectLabel(_agentScopeFolder),
            Model = GetAgentCardModelName(),
            Situation = Situation,
            Detail = SituationDetail,
            Cards = _chatCards.ToList(),
            Approval = _agentPendingApproval is { Task.IsCompleted: false } pending && ReferenceEquals(_approvalShown?.Key, pending) ? _approvalShown : null,
            Question = _pendingAsk != null ? _pendingAskRequest : null,
            Goal = _goal is { } goal ? new RemoteGoal(goal.Objective, WorkplaceGoals.StatusLabel(goal), goal.Status == WorkplaceGoalStatus.Active, goal.Status == WorkplaceGoalStatus.Complete) : null
        };

        /// <summary>Sends a message from the phone. What is being written at the computer, and the files waiting there, stay as they are.</summary>
        internal void SendFromRemote(string text)
        {
            if (WorkplaceGoals.TryParseCommand(text, out _) || (_isProcessing && _agentInbox == null))
            {
                string draft = QueryInput.Text ?? string.Empty;
                QueryInput.Text = text;
                if (!TryHandleGoalCommand() && !TryQueueCouncilUpdate())
                    AppendVisibleNotice("Yardcat is still working on the last request. Wait for it to finish, or press Stop.");
                QueryInput.Text = draft;
            }
            else if (_isProcessing)
                PostToRunningAgent(text, text);
            else
                _ = RunFromRemoteAsync(text);
        }

        private async Task RunFromRemoteAsync(string text)
        {
            HideRunFailureCard();
            // Its own brief, like a goal's run: that leaves the message box alone.
            _scriptedTurnPrompt = text;
            try
            {
                await SendQueryAsync();
            }
            finally
            {
                _scriptedTurnPrompt = null;
            }
        }

        internal void ApproveFromRemote(bool yes) => ResolveAgentApproval(yes ? AgentApprovalOutcome.Approve : AgentApprovalOutcome.Deny);
        internal void AnswerFromRemote(IReadOnlyList<AskAnswer> answers) => CompleteAsk(answers);
        internal void StopFromRemote() => StopMessage_Click(this, new RoutedEventArgs());
        internal Task UndoFromRemoteAsync(WorkplaceChatMessage message) => UndoAgentRunAsync(message);
        internal void PauseGoalFromRemote() => PauseGoal("Paused by you.");
        internal void ResumeGoalFromRemote() => ResumeGoal();
        internal void LogRemote(string text) => LogActivity(text);
    }
}
