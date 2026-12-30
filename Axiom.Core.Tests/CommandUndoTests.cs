using System.Diagnostics;
using Malx_AI;
using Malx_AI.Agent;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>Undo and Rewind for what commands do to files. The "command" here changes the folder itself.</summary>
public sealed class CommandUndoTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("axiom-undo-").FullName, _project;
    private readonly AgentScope _scope;
    private int _runs;

    public CommandUndoTests()
    {
        _project = Path.Combine(_base, "proj");
        Directory.CreateDirectory(Path.Combine(_project, "sub", "empty"));
        File.WriteAllText(In("a.txt"), "a1");
        File.WriteAllText(In("sub/b.txt"), "b1");
        File.WriteAllBytes(In("sub/c.bin"), [0, 1, 2, 3]);
        _scope = AgentScope.Folder(_project);
    }

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(_base, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_base, recursive: true);
    }

    private string In(string relative) => Path.Combine(_project, relative.Replace('/', Path.DirectorySeparatorChar));
    private AgentRunJournal Journal() => new(Path.Combine(_base, "AgentBackups", "task", "runs", "run" + ++_runs));

    private async Task Command(AgentRunJournal journal, Action change)
    {
        await using AgentCommandChanges.Window window = journal.WatchCommand(_scope);
        change();
    }

    private string[] Tree() => Directory.EnumerateFileSystemEntries(_project, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(_project, path).Replace('\\', '/') + (File.Exists(path) ? "=" + Convert.ToHexString(File.ReadAllBytes(path)) : "/")).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void ALaterChangeWithTheSameSizeAndTimeIsLeftAlone()
    {
        AgentRunJournal journal = Journal();
        string path = In("a.txt");
        journal.BeforeChange(path);
        File.WriteAllText(path, "run's own");
        journal.Seal();
        DateTime time = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, "person's!");
        File.SetLastWriteTimeUtc(path, time); // As a copy that keeps the times does.

        Assert.Single(journal.Undo().Skipped);
        Assert.Equal("person's!", File.ReadAllText(path));
    }

    [Fact]
    public async Task WhatAToolOfYourOwnServerChangedGoesBack()
    {
        var kept = new Malx_AI.Mcp.McpConnectorStateFile();
        using var servers = new Malx_AI.Mcp.OwnMcpServers(Path.Combine(_base, "own.json"), () => kept, _ => { }, persistentKeys: true);
        Assert.Null(servers.Save(new() { Name = "Notes", Command = FakeMcp.Program, Arguments = [.. FakeMcp.Arguments("legacy,writes")], Enabled = true }, new Dictionary<string, string?>()));
        await servers.RefreshAsync(default);
        AgentRunJournal journal = Journal();
        var tools = new AgentToolExecutor(_scope, new AgentFileBackup(Path.Combine(_base, "AgentBackups", "task")) { Journal = journal }) { OwnTools = servers };

        AgentToolResult result = await tools.ExecuteAsync(new AgentToolCall("mcp_notes_send_note", new Dictionary<string, string> { ["text"] = In("a.txt") })
            { ServerTool = servers.Find("mcp_notes_send_note")!.Fingerprint }, default);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal("by the server", File.ReadAllText(In("a.txt")));
        journal.Seal();
        Assert.Contains(journal.Notes, note => note.Contains("Notes") && note.Contains("send_note"));
        journal.Undo();
        Assert.Equal("a1", File.ReadAllText(In("a.txt")));
    }

    [Fact]
    public async Task EditedMovedDeletedAndNewFilesGoBack()
    {
        string[] before = Tree();
        AgentRunJournal journal = Journal();
        await Command(journal, () =>
        {
            File.AppendAllText(In("a.txt"), " more");
            File.Delete(In("sub/c.bin"));
            File.Move(In("sub/b.txt"), In("moved.txt"));
            Directory.Delete(In("sub"), recursive: true);
            Directory.CreateDirectory(In("new/deep"));
            File.WriteAllText(In("new/deep/d.txt"), "d");
        });
        await Command(journal, () => File.WriteAllText(In("a.txt"), "a third time"));
        journal.Seal();

        Assert.Equal(5, journal.ChangedFiles.Count);
        Assert.Empty(journal.Notes);
        // Also after a restart.
        AgentUndoResult result = AgentRunJournal.Load(journal.Root)!.Undo();

        Assert.Empty(result.Skipped);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task WhatTheUserChangedBetweenCommandsStays()
    {
        AgentRunJournal journal = Journal();
        await Command(journal, () => File.WriteAllText(In("new.txt"), "agent"));
        File.WriteAllText(In("a.txt"), "the user's own edit");
        await Command(journal, () => File.WriteAllText(In("sub/b.txt"), "agent's edit"));
        journal.Seal();

        Assert.Equal(["b.txt", "new.txt"], journal.ChangedFiles.Select(Path.GetFileName).Order());
        journal.Undo();
        Assert.Equal("the user's own edit", File.ReadAllText(In("a.txt")));
        Assert.Equal("b1", File.ReadAllText(In("sub/b.txt")));
    }

    [Fact]
    public async Task WhatTheUserChangedAfterwardsStays()
    {
        AgentRunJournal journal = Journal();
        await Command(journal, () => File.WriteAllText(In("a.txt"), "agent"));
        journal.Seal();
        File.WriteAllText(In("a.txt"), "the user, later");

        Assert.Single(journal.Undo().Skipped);
        Assert.Equal("the user, later", File.ReadAllText(In("a.txt")));
    }

    [Fact]
    public async Task FileToolsAndCommandsOnTheSameFileGoBackToTheStart()
    {
        AgentRunJournal journal = Journal();
        await Command(journal, () => File.WriteAllText(In("a.txt"), "command"));
        journal.BeforeChange(In("a.txt"), _scope);
        File.WriteAllText(In("a.txt"), "tool");
        journal.BeforeChange(In("sub/b.txt"), _scope);
        File.WriteAllText(In("sub/b.txt"), "tool");
        await Command(journal, () => File.Delete(In("sub/b.txt")));
        journal.Seal();
        journal.Undo();
        Assert.Equal("a1", File.ReadAllText(In("a.txt")));
        Assert.Equal("b1", File.ReadAllText(In("sub/b.txt")));
    }

    /// <summary>macOS' own temporary folder is such a link, and people keep projects behind one.</summary>
    [Fact]
    public async Task AProjectOpenedThroughALinkGoesBackToTheStart()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows projects are compared as written.");
        string link = Path.Combine(_base, "link");
        Directory.CreateSymbolicLink(link, _project);
        AgentScope scope = AgentScope.Folder(link);
        AgentRunJournal journal = Journal();
        await using (journal.WatchCommand(scope))
            File.WriteAllText(In("a.txt"), "command");
        journal.BeforeChange(Path.Combine(link, "a.txt"), scope);
        File.WriteAllText(In("a.txt"), "tool");
        string above = Path.Combine(_base, "above");
        Directory.CreateSymbolicLink(above, _base);
        journal.BeforeChange(Path.Combine(above, "proj", "sub", "b.txt"), scope);
        File.WriteAllText(In("sub/b.txt"), "tool");
        await using (journal.WatchCommand(scope))
            File.Delete(In("sub/b.txt"));
        journal.Seal();

        Assert.Equal(["a.txt", "sub/b.txt"], journal.CaptureFileChanges(link).Select(change => change.DisplayPath).Order());
        Assert.Empty(journal.Undo().Skipped);
        Assert.Equal("a1", File.ReadAllText(In("a.txt")));
        Assert.Equal("b1", File.ReadAllText(In("sub/b.txt")));
    }

    [Fact]
    public async Task RewindingTwoRunsGoesBackToTheFirst()
    {
        string[] before = Tree();
        AgentRunJournal one = Journal(), two = Journal();
        await Command(one, () => { File.WriteAllText(In("a.txt"), "one"); File.WriteAllText(In("made.txt"), "one"); });
        one.Seal();
        await Command(two, () => { File.WriteAllText(In("a.txt"), "two"); File.Delete(In("made.txt")); });
        two.Seal();

        RewindFileResult result = WorkplaceRewind.UndoNewestFirst([two.Root, one.Root], AgentRunJournal.Load);
        Assert.Empty(result.Skipped);
        Assert.Equal(before, Tree());
    }

    [Fact]
    public async Task ABackgroundCommandThatEndsIsCoveredAndOneThatIsStoppedIsNot()
    {
        AgentRunJournal journal = Journal();
        AgentCommandChanges.Window build = journal.WatchCommand(_scope, background: true);
        File.WriteAllText(In("a.txt"), "build");
        await build.EndAsync(itself: true);
        AgentCommandChanges.Window server = journal.WatchCommand(_scope, background: true);
        File.WriteAllText(In("sub/b.txt"), "the user, while a server runs");
        await Command(journal, () => File.WriteAllText(In("new.txt"), "command"));
        await server.EndAsync(itself: false);
        journal.Seal();

        Assert.Equal(["a.txt", "new.txt"], journal.ChangedFiles.Select(Path.GetFileName).Order());
        Assert.Contains("sub/b.txt", Assert.Single(journal.Notes));
        journal.Undo();
        Assert.Equal("a1", File.ReadAllText(In("a.txt")));
        Assert.Equal("the user, while a server runs", File.ReadAllText(In("sub/b.txt")));
    }

    [Fact]
    public async Task AFileToolAfterABackgroundCommandDoesNotCoverUpTheFirstContent()
    {
        AgentRunJournal journal = Journal();
        AgentCommandChanges.Window build = journal.WatchCommand(_scope, background: true);
        File.WriteAllText(In("a.txt"), "build");
        journal.BeforeChange(In("a.txt"), _scope);
        File.WriteAllText(In("a.txt"), "tool");
        await build.EndAsync(itself: true);
        journal.Seal();
        journal.Undo();
        Assert.Equal("a1", File.ReadAllText(In("a.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoBackgroundCommandsOnOneFileGoBackToTheStart(bool firstEndsFirst)
    {
        AgentRunJournal journal = Journal();
        AgentCommandChanges.Window one = journal.WatchCommand(_scope, background: true);
        File.WriteAllText(In("a.txt"), "one");
        AgentCommandChanges.Window two = journal.WatchCommand(_scope, background: true);
        File.WriteAllText(In("a.txt"), "two!");
        await (firstEndsFirst ? one : two).EndAsync(itself: true);
        await (firstEndsFirst ? two : one).EndAsync(itself: true);
        journal.Seal();
        journal.Undo();
        Assert.Equal("a1", File.ReadAllText(In("a.txt")));
    }

    [Fact]
    public async Task WhatTheUserMayHaveWrittenWhileAServerRanComesBackAfterAFileTool()
    {
        AgentRunJournal journal = Journal();
        AgentCommandChanges.Window server = journal.WatchCommand(_scope, background: true);
        File.WriteAllText(In("a.txt"), "the user, while a server runs");
        journal.BeforeChange(In("a.txt"), _scope);
        File.WriteAllText(In("a.txt"), "tool");
        await server.EndAsync(itself: false);
        journal.Seal();
        journal.Undo();
        Assert.Equal("the user, while a server runs", File.ReadAllText(In("a.txt")));
    }

    /// <summary>"bin" counts as build output only while Debug or Release is in it.</summary>
    [Fact]
    public async Task FilesBesideBuildOutputStayWhenACommandCleansIt()
    {
        Directory.CreateDirectory(In("bin/Debug/deep"));
        Directory.CreateDirectory(In("bin/keep"));
        File.WriteAllText(In("bin/deploy.sh"), "the user's own");
        File.WriteAllText(In("bin/keep/notes.txt"), "the user's own");
        AgentRunJournal journal = Journal();
        await Command(journal, () => Directory.Delete(In("bin/Debug"), recursive: true));
        await Command(journal, () => File.WriteAllText(In("bin/deploy.sh"), "changed later"));
        journal.Seal();

        Assert.Equal(["deploy.sh"], journal.ChangedFiles.Select(Path.GetFileName));
        Assert.Contains(journal.Notes, note => note.Contains("bin"));
        journal.Undo();
        Assert.Equal("the user's own", File.ReadAllText(In("bin/deploy.sh")));
        Assert.Equal("the user's own", File.ReadAllText(In("bin/keep/notes.txt")));
    }

    [Fact]
    public async Task ACommandThatMakesTooManyFilesStillGivesBackWhatItDeleted()
    {
        AgentCommandChanges.Limit.Value = 20;
        AgentRunJournal journal = Journal();
        await Command(journal, () =>
        {
            File.Delete(In("a.txt"));
            File.WriteAllText(In("sub/b.txt"), "changed");
            Directory.CreateDirectory(In("dist"));
            for (int file = 0; file < 30; file++)
                File.WriteAllText(In($"dist/{file}.js"), "x");
        });
        journal.Seal();

        Assert.Contains(AgentCommandChanges.BecameTooLarge, journal.Notes);
        journal.Undo();
        Assert.Equal("a1", File.ReadAllText(In("a.txt")));
        Assert.Equal("b1", File.ReadAllText(In("sub/b.txt")));
        Assert.True(File.Exists(In("dist/0.js")));
    }

    [Fact]
    public void ABackgroundCommandThatStillRunsIsNamed()
    {
        AgentRunJournal journal = Journal();
        journal.WatchCommand(_scope, background: true);
        journal.Seal();
        Assert.Equal([AgentCommandChanges.StillRunning], journal.Notes);
    }

    [Fact]
    public async Task WhatIsNotCoveredIsNamed()
    {
        Directory.CreateDirectory(In(".git"));
        File.WriteAllText(In(".git/HEAD"), "ref: refs/heads/main");
        AgentRunJournal journal = Journal();
        await using (journal.WatchCommand(_scope, leavesProject: true))
        {
            Directory.CreateDirectory(In("node_modules/x"));
            File.WriteAllText(In("node_modules/x/i.js"), "x");
            Directory.CreateDirectory(In("bin"));
            File.WriteAllText(In("bin/tool.sh"), "a script of the project");
            File.WriteAllText(In(".git/HEAD"), "ref: refs/heads/other");
        }
        journal.Seal();

        Assert.Equal(["tool.sh"], journal.ChangedFiles.Select(Path.GetFileName));
        Assert.Contains(AgentCommandChanges.GitChanged, journal.Notes);
        Assert.Contains(journal.Notes, note => note.Contains("node_modules"));
        Assert.Contains(journal.Notes, note => note.Contains("outside the project"));
        AgentUndoResult result = AgentRunJournal.Load(journal.Root)!.Undo();
        string text = AgentRunText.DescribeAgentUndo(result);
        Assert.Contains("Not undone:", text);
        Assert.Contains("node_modules", text);
        Assert.True(File.Exists(In("node_modules/x/i.js")));
    }

    [Fact]
    public async Task WithoutAProjectFolderTheAppSaysSo()
    {
        AgentRunJournal journal = Journal();
        await journal.WatchCommand(AgentScope.WholeComputer()).DisposeAsync();
        Assert.Equal([AgentCommandChanges.NoProject], journal.Notes);
    }

    [Fact]
    public async Task UndoDoesNotFollowALinkThatACommandPutInTheWay()
    {
        string outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(outside);
        AgentRunJournal journal = Journal();
        await Command(journal, () =>
        {
            Directory.Delete(In("sub"), recursive: true);
            Link(In("sub"), outside);
        });
        journal.Seal();

        Assert.Equal(2, journal.Undo().Skipped.Count);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
        Directory.Delete(In("sub"));
    }

    private static void Link(string at, string to)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(at, to);
            return;
        }
        using Process made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{at}\" \"{to}\"") { CreateNoWindow = true })!;
        made.WaitForExit();
    }

    [Fact]
    public async Task ARealCommandIsCovered()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Off Windows the shell needs its sandbox; SandboxTests has the same check.");
        AgentRunJournal journal = Journal();
        var backup = new AgentFileBackup(Path.Combine(_base, "AgentBackups", "task")) { Journal = journal };
        var tools = new AgentToolExecutor(_scope, backup);
        AgentToolResult result = await tools.ExecuteAsync(new AgentToolCall(AgentToolNames.RunCommand,
            new Dictionary<string, string> { ["command"] = "Remove-Item a.txt; Rename-Item sub\\b.txt z.txt; Set-Content n.txt n" }), TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Error);
        journal.Seal();
        Assert.Equal(4, journal.ChangedFiles.Count);
        journal.Undo();
        Assert.Equal("a1", File.ReadAllText(In("a.txt")));
        Assert.True(File.Exists(In("sub/b.txt")) && !File.Exists(In("sub/z.txt")) && !File.Exists(In("n.txt")));
    }

    [Fact]
    public async Task ALargeProjectStaysQuick()
    {
        for (int folder = 0; folder < 50; folder++)
        {
            Directory.CreateDirectory(In("many/" + folder));
            for (int file = 0; file < 100; file++)
                File.WriteAllText(In($"many/{folder}/{file}.txt"), "content " + file);
        }
        AgentRunJournal journal = Journal();
        await Command(journal, () => { });
        var clock = Stopwatch.StartNew();
        await Command(journal, () => { });
        TestContext.Current.SendDiagnosticMessage("Two looks at 5,000 files: {0} ms", clock.ElapsedMilliseconds);
        Assert.True(clock.ElapsedMilliseconds < 5000, $"{clock.ElapsedMilliseconds} ms");
    }
}
