using System.Text.Json;
using Axiom.Core.Chat;
using Axiom.Core.Local;
using Axiom.Core.Platform;
using Axiom.Core.Platform.Sandbox;
using Axiom.Core.Workplace;
using Malx_AI;
using Malx_AI.Agent;
using Xunit;
using static Axiom.Core.Tests.FakeChatServer;

namespace Axiom.Core.Tests;

/// <summary>The Mac and Linux app's question about a command that leaves the project, from the model's call to its result.</summary>
[Collection(SandboxTests.Switch)]
public sealed class OutsideCardTests : IDisposable
{
    private readonly string _base = Path.Combine(OperatingSystem.IsWindows() ? TestSetup.NewFolder() : "/var/tmp", "axiom-card-" + Guid.NewGuid().ToString("N")), _folder, _file;

    public OutsideCardTests()
    {
        _folder = Directory.CreateDirectory(Path.Combine(_base, "project")).FullName;
        _file = Path.Combine(_base, "outside.txt");
        if (OperatingSystem.IsWindows())
            return;
        PlatformServices.CreateForThisSystem();
        AgentShellHost.PosixCommandsEnabled = true;
    }

    public void Dispose()
    {
        AgentShellHost.PosixCommandsEnabled = false;
        try { Directory.Delete(_base, recursive: true); }
        catch (IOException) { }
    }

    private string Command => OperatingSystem.IsWindows() ? $"Set-Content -Path '{_file}' -Value x" : $"echo x > '{_file}'";

    private AgentWorkspace Workplace(FakeChatServer server)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() && SandboxedShell.Unavailable != null, SandboxedShell.Unavailable ?? "");
        var service = new OpenRouterChatService();
        service.SetCustomEndpoint(server.Url, "test-key-not-real-123", "test-model", contextWindowTokens: 32768);
        var workplace = new AgentWorkspace(service, new LocalChatEngine(), new AxiomCapabilityRegistry(Path.Combine(TestSetup.NewFolder(), "skills.json")));
        workplace.StartNew(_folder);
        workplace.UseModel(WorkplaceBackend.Hybrid);
        workplace.SetReviewMode(CommandReviewMode.AutoReview);
        return workplace;
    }

    private FakeChatServer Server() => new(Call("run_command", JsonSerializer.Serialize(new { command = Command })), new Reply(["Finished."]), new Reply(["Finished."]), new Reply(["GOAL COMPLETE: looked"]), new Reply(["GOAL COMPLETE: looked"]));

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 1200 && !condition(); i++)
            await Task.Delay(25);
        Assert.True(condition(), "Waited in vain.");
    }

    [Theory]
    [InlineData(AgentApprovalOutcome.Approve, true)]
    [InlineData(AgentApprovalOutcome.ApproveAlways, true)]
    [InlineData(AgentApprovalOutcome.Deny, false)]
    public async Task TheCardShowsTheCommandAndWhereItLeadsAndOnlyAYesRunsIt(AgentApprovalOutcome outcome, bool runs)
    {
        using FakeChatServer server = Server();
        AgentWorkspace workplace = Workplace(server);
        string? notice = null;
        workplace.Attention += text => notice ??= text;
        Task<bool> run = workplace.SendAsync("Write x");
        await Until(() => workplace.Approval != null && notice != null);

        Assert.Contains(Command, workplace.Approval!.Detail);
        Assert.Contains("one time", workplace.Approval.Title);
        Assert.Contains(Path.GetFileName(_file), workplace.Approval.Reason);
        Assert.False(workplace.Approval.CanAlwaysAllow);
        Assert.False(File.Exists(_file));
        workplace.Approval.Resolve(outcome);
        await run;
        Assert.True(runs == File.Exists(_file), server.Requests[1].GetProperty("messages").ToString());
        Assert.Equal(CommandReviewMode.AutoReview, workplace.ReviewMode);
    }

    [Fact]
    public async Task AGoalOnItsOwnNeitherAsksNorRunsIt()
    {
        using FakeChatServer server = Server();
        AgentWorkspace workplace = Workplace(server);
        workplace.GoalPause = TimeSpan.FromMilliseconds(10);
        bool asked = false;
        workplace.Changed += () => asked |= workplace.Approval != null;
        await workplace.SendAsync("/goal write a file");
        await Until(() => server.Requests.Count > 1);
        Assert.Contains("nobody", server.Requests[1].GetProperty("messages").ToString(), StringComparison.OrdinalIgnoreCase);
        await workplace.SendAsync("/goal pause");
        await Until(() => !workplace.IsRunning);
        Assert.False(asked);
        Assert.False(File.Exists(_file));
    }
}
