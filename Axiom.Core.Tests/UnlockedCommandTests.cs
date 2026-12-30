using Malx_AI.Agent;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>A project that Windows cannot lock a command into: the person is asked first, and the result says so.</summary>
public sealed class UnlockedCommandTests : IDisposable
{
    public UnlockedCommandTests() => WindowsBox.ForgetUnlocked();

    public void Dispose() => WindowsBox.ForgetUnlocked();

    private static readonly AgentToolCall Hi = new(AgentToolNames.RunCommand, new Dictionary<string, string> { ["command"] = "Write-Output hi" });

    [Theory]
    [InlineData(CommandReviewMode.AutoReview)]
    [InlineData(CommandReviewMode.AutoApprove)]
    public void ACommandThatCannotBeLockedInIsAskedAbout(CommandReviewMode mode)
    {
        AgentPermissionDecision decision = CommandSafetyReviewer.Evaluate(Hi, Home(), mode);

        Assert.Equal(AgentPermission.Ask, decision.Permission);
        Assert.Contains("full rights", decision.Reason);
        Assert.Equal(AgentPermission.Allow, CommandSafetyReviewer.Evaluate(Hi, AgentScope.Folder(TestSetup.NewFolder()), mode).Permission);
    }

    [Fact]
    public async Task WithoutAYesItDoesNotRun()
    {
        AgentToolResult result = await new AgentToolExecutor(Home()).ExecuteAsync(Hi, default);

        Assert.False(result.Succeeded);
        Assert.Contains("did not run", result.Error);
    }

    [Fact]
    public void AYesCountsForThisFolder()
    {
        WindowsBox.AllowUnlocked(Home().RootPath);

        Assert.Equal(AgentPermission.Allow, CommandSafetyReviewer.Evaluate(Hi, Home(), CommandReviewMode.AutoReview).Permission);
    }

    [Fact]
    public void WhatIsRefusedForWhatItIsStaysRefused()
    {
        var push = new AgentToolCall(AgentToolNames.RunCommand, new Dictionary<string, string> { ["command"] = "git push --force" });

        Assert.Equal(AgentPermission.Deny, CommandSafetyReviewer.Evaluate(push, Home(), CommandReviewMode.AutoReview).Permission);
    }

    // The person's own folder holds more than one project, so it is never marked.
    private static AgentScope Home()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        return AgentScope.Folder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    private const string Said = "Windows could not lock this command in";

    [Fact]
    public void TheModelIsNotToldThatCommandsAreLockedInWhereTheyCannotBe()
    {
        string unlocked = AgentPromptBuilder.Build(AgentTier.Full, Home(), AgentApprovalMode.Auto);
        string locked = AgentPromptBuilder.Build(AgentTier.Full, AgentScope.Folder(TestSetup.NewFolder()), AgentApprovalMode.Auto);

        Assert.DoesNotContain("Commands run locked in", unlocked);
        Assert.DoesNotContain("never reachable", unlocked);
        Assert.Contains("Windows cannot lock commands into this folder", unlocked);
        Assert.Contains("Commands run locked in", locked);
        Assert.Contains("never reachable", locked);
    }

    [Fact]
    public async Task ACommandThatRanWithoutTheLockSaysSo()
    {
        WindowsBox.AllowUnlocked(Home().RootPath);

        AgentToolResult result = await new AgentToolExecutor(Home()).ExecuteAsync(Hi, default);

        Assert.Contains(Said, result.Output);
        Assert.Contains("more than one project", result.Output);
        Assert.Contains("hi", result.Output);
    }

    [Fact]
    public async Task ABackgroundTaskThatRanWithoutTheLockSaysSoToo()
    {
        AgentScope scope = Home();
        WindowsBox.AllowUnlocked(scope.RootPath);
        using var tasks = new AgentBackgroundTaskManager();

        AgentBackgroundTaskSnapshot task = tasks.StartBackgroundTask("Write-Output hi", scope.RootPath, 30, null, scope, null);
        await tasks.WaitForTaskOrWakeTimerAsync(task.Id, 30, default);

        Assert.Contains(Said, tasks.GetTask(task.Id)!.OutputTail);
    }
}
