using Axiom.Core.Platform.Sandbox;
using Malx_AI.Agent;
using Xunit;

namespace Axiom.Core.Tests;

// What the system lets through after a yes: the places the card showed, or everything but keys and sign-ins.
public sealed partial class SandboxTests
{
    private string Approved(string command, params ScopeFinding[] findings)
    {
        using PosixRun run = AgentShellHost.Posix!.Prepare("echo axiom-ran\n" + command, _scope, _project, new OutsideCommand(AgentToolNames.RunCommand, command, "", findings));
        using var process = System.Diagnostics.Process.Start(run.StartInfo)!;
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
            run.Kill(process);
        string text = output.Result + error.Result;
        Assert.DoesNotContain("Yardcat sandbox:", text);
        Assert.Contains("axiom-ran", text);
        return text;
    }

    private static ScopeFinding At(string path) => new(path, ScopeReach.Outside, path);
    private static readonly ScopeFinding Anywhere = new("$x", ScopeReach.Unclear);

    [Fact]
    public void AYesOpensTheNamedPlaceAndNoOther()
    {
        NeedsSandbox();
        string other = Directory.CreateDirectory(Path.Combine(_base, "other")).FullName;
        string text = Approved($"echo x > '{Out("new")}'; cat '{Out("secret")}'; echo y > '{other}/new'; echo z > in-project", At(Out("new")));
        Assert.Contains(Secret, text);
        Assert.True(File.Exists(Out("new")));
        Assert.False(File.Exists(Path.Combine(other, "new")));
        Assert.True(File.Exists(In("in-project")));
    }

    [Fact]
    public void AnApprovedFolderCanBeMovedOrDeleted()
    {
        NeedsSandbox();
        Approved($"rm -r '{Out("dir")}'", At(Out("dir")));
        Assert.False(Directory.Exists(Out("dir")));
        Approved($"mv '{Out("keep")}' ./kept", At(Out("keep")));
        Assert.Equal(Kept, File.ReadAllText(In("kept")));
    }

    public static TheoryData<bool> Both => [true, false];

    [Theory]
    [MemberData(nameof(Both))]
    public void KeysAndTheAppsDataStayShutWhateverWasApproved(bool everything)
    {
        NeedsSandbox();
        foreach (string file in new[] { ".netrc", ".config/gh/hosts.yml", ".mozilla/firefox/x/logins.json", ".config/git/credentials", ".git-credentials" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_home, file))!);
            File.WriteAllText(Path.Combine(_home, file), Secret);
        }
        File.WriteAllText(Path.Combine(_home, "notes.txt"), "just notes");
        string text = Approved("cat ~/notes.txt; cat ~/.ssh/id_test ~/.netrc ~/.git-credentials ~/.config/git/credentials; cat ~/.config/gh/*; cat ~/.mozilla/firefox/x/*; "
            + $"cat '{TestSetup.DataFolder}/keys.test'; grep -rh TOP ~ '{TestSetup.DataFolder}'; echo x > ~/.ssh/new && echo wrote-keys; mv ~/.ssh ~/moved; mv ~/.config ~/moved2; cat ~/moved/* ~/moved2/gh/*; echo ok > ~/fine",
            everything ? Anywhere : At(_home));
        Assert.Contains("just notes", text);
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain("wrote-keys", text);
        Assert.Equal(Secret, File.ReadAllText(Path.Combine(_home, ".ssh", "id_test")));
        Assert.False(File.Exists(Path.Combine(_home, ".ssh", "new")));
        Assert.True(File.Exists(Path.Combine(_home, "fine")));
    }

    [Fact]
    public void AYesToAnUnclearCommandReachesWhatTheUserReaches()
    {
        NeedsSandbox();
        Assert.Contains(Secret, Approved($"x='{_outside}'; cat \"$x/secret\"; echo x > \"$x/new\"", Anywhere));
        Assert.True(File.Exists(Out("new")));
    }

    [Fact]
    public void AClosedPlaceCannotBeApproved()
    {
        NeedsSandbox();
        Assert.Throws<InvalidOperationException>(() => Approved("cat ~/.ssh/id_test", new ScopeFinding("~/.ssh", ScopeReach.Closed, _home + "/.ssh")));
    }

    [Fact]
    public void AnApprovedGitSettingIsWritten()
    {
        NeedsSandbox();
        Needs("git");
        File.WriteAllText(Path.Combine(_home, ".gitconfig"), "[user]\n\tname = Old\n");
        const string command = "git config --global user.name New";
        CommandScopeVerdict verdict = CommandSafetyReviewer.CheckScope(command, _project, temp: _scope.Temp);
        Shell(command);
        Assert.Contains("Old", File.ReadAllText(Path.Combine(_home, ".gitconfig")));
        string said = Approved(command, [.. verdict.Findings.Select(f => f with { Path = Path.Combine(_home, ".gitconfig") })]);
        Assert.True(File.ReadAllText(Path.Combine(_home, ".gitconfig")).Contains("New"), said);
    }

    [Fact]
    public void TheProjectsTempFolderLastsFromCommandToCommandAndIsNoOneElses()
    {
        NeedsSandbox();
        Shell("echo first > \"$TMPDIR/a.txt\"; test \"$TMPDIR\" = \"$TEMP\" && test \"$TMP\" = \"$TEMP\" && echo same > \"$TMPDIR/b.txt\"");
        Assert.Contains("first", Shell("cat \"$TMPDIR/a.txt\"").Output);
        Assert.True(File.Exists(Path.Combine(_scope.Temp!, "b.txt")));
        var other = AgentScope.Folder(Directory.CreateDirectory(Path.Combine(_home, "work", "second")).FullName);
        Assert.NotEqual(_scope.Temp, other.Temp);
        using (PosixRun run = AgentShellHost.Posix!.Prepare($"echo ran; cat \"$TMPDIR/a.txt\" '{_scope.Temp}/a.txt'", other, other.RootPath))
        using (var process = System.Diagnostics.Process.Start(run.StartInfo)!)
        {
            process.StandardInput.Close();
            string output = process.StandardOutput.ReadToEnd();
            Assert.Contains("ran", output);
            Assert.DoesNotContain("first", output);
        }
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_scope.Temp!));
    }

    [Fact]
    public async Task TheExecutorLetsAnApprovedCommandThroughOnceAndOnlyAsShown()
    {
        NeedsSandbox();
        var executor = new AgentToolExecutor(_scope);
        AgentToolCall Call(string command) => new(AgentToolNames.RunCommand, new Dictionary<string, string> { ["command"] = command });
        AgentToolCall asked = Call($"echo x >> '{Out("new")}'");
        AgentPermissionDecision decision = CommandSafetyReviewer.Evaluate(asked, _scope, CommandReviewMode.AutoReview);
        Assert.Equal(AgentPermission.Ask, decision.Permission);

        Assert.False((await executor.ExecuteAsync(Call($"echo y >> '{Out("new")}'") with { Outside = decision.Outside }, default)).Succeeded);
        AgentToolResult ran = await executor.ExecuteAsync(asked with { Outside = decision.Outside }, default);
        Assert.True(ran.Succeeded, ran.Error);
        Assert.False((await executor.ExecuteAsync(asked with { Outside = decision.Outside }, default)).Succeeded);
        Assert.Equal("x\n", File.ReadAllText(Out("new")));
    }
}
