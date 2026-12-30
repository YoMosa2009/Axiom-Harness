using Axiom.Core.Platform;
using Malx_AI;
using Malx_AI.Agent;
using Malx_AI.Remote;

namespace Axiom.Core.Workplace;

/// <summary>What the Remote Control sees of the Workplace and does in it.</summary>
/// <param name="show">Tells the person at the computer what was done from the phone.</param>
internal sealed class WorkspaceRemote(AgentWorkspace workspace, Action<string> show) : IRemoteWorkplace
{
    public async Task<T> OnUiAsync<T>(Func<Task<T>> work)
    {
        Task<T>? started = null;
        await Task.Run(() => UiThread.Invoke(() => started = work())); // Not on the caller's thread: it waits for the UI thread.
        return await started!;
    }

    public RemoteSource Read() => new()
    {
        Title = workspace.Title,
        Folder = WorkplaceSessionTitleGenerator.ShortProjectLabel(workspace.ProjectFolder),
        Model = workspace.ModelLabel,
        Situation = workspace.Situation,
        Detail = workspace.SituationDetail,
        Cards = workspace.Cards.ToList(),
        Approval = workspace.Approval is { } approval ? new RemoteApproval(approval, approval.Title, approval.Detail, approval.Reason) : null,
        Question = workspace.Question?.Request,
        Goal = workspace.Goal is { } goal ? new RemoteGoal(goal.Objective, WorkplaceGoals.StatusLabel(goal), goal.Status == WorkplaceGoalStatus.Active, goal.Status == WorkplaceGoalStatus.Complete) : null,
        Chats = workspace.Sessions.List().Select(entry => new RemoteChat(entry.Id, entry.Name, WorkplaceSessionTitleGenerator.ShortProjectLabel(entry.ProjectFolderPath), entry.Id == workspace.Sessions.Current.Id)).ToList()
    };

    public async Task<string?> SendAsync(string text)
    {
        // The second text keeps the files that wait in the message box for the person's own message.
        Task<bool> run = workspace.SendAsync(text, WorkplaceGoals.TryParseCommand(text, out _) ? null : text);
        // A run goes on for minutes; only what was refused is known at once.
        return run.IsCompleted && !await run ? "This was not sent. The chat says why." : null;
    }

    public string? OpenChat(int id)
    {
        if (workspace.IsRunning)
            return "Wait for the run to finish, or stop it, before you open another chat.";
        if (id == workspace.Sessions.Current.Id)
            return null;
        return workspace.Open(id) ? null : "That chat is gone.";
    }

    public async Task<string?> UndoAsync(WorkplaceChatMessage message)
    {
        await workspace.UndoAsync(message);
        return null;
    }

    public void Approve(bool yes) => workspace.Approval?.Resolve(yes ? AgentApprovalOutcome.Approve : AgentApprovalOutcome.Deny);
    public void Answer(IReadOnlyList<AskAnswer> answers) => workspace.Question?.AnswerAll(answers);
    public void Stop() => workspace.Stop();
    public void PauseGoal() => workspace.PauseGoal();
    public void ResumeGoal() => workspace.ResumeGoal();

    public void Note(string text)
    {
        workspace.AddLog("system", text);
        show(text);
    }
}
