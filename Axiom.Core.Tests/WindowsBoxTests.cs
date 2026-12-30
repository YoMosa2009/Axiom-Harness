using System.Diagnostics;
using System.Security.Principal;
using Malx_AI;
using Malx_AI.Agent;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>Real commands in the real Windows lock. They skip the text check on purpose: what stops them is Windows alone.</summary>
public sealed class WindowsBoxTests
{
    private readonly string _base = TestSetup.NewFolder(), _project, _outside;
    private readonly AgentScope _scope;

    public WindowsBoxTests()
    {
        _project = Path.Combine(_base, "proj");
        _outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(Path.Combine(_project, "sub"));
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_outside, "keep"), "kept");
        File.WriteAllText(Path.Combine(_project, "old.txt"), "old");
        File.WriteAllText(Path.Combine(_project, "sub", "gone.txt"), "x");
        _scope = AgentScope.Folder(_project);
    }

    private static void NeedsWindows() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");

    private async Task<string> Run(string command, bool background = false, OutsideCommand? approved = null)
    {
        Assert.True(OperatingSystem.IsWindows());
        var start = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + AgentToolExecutor.EncodeForPowerShell(command))
        {
            WorkingDirectory = _project, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        AgentToolExecutor.PrepareShellEnvironment(start, _scope);
        using PosixRun? run = WindowsBox.ForProject(start, _scope, approved, out string? why);
        Assert.Null(why);
        Assert.NotNull(run);
        using Process process = Process.Start(run.StartInfo)!;
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(50)).Token);
        return $"{await output}\n{await error}\nexit {process.ExitCode}";
    }

    private AgentToolExecutor Executor() => new(_scope);

    [Fact]
    public async Task ItChangesTheProjectAndNothingElse()
    {
        NeedsWindows();
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "axiom-box-test.txt");

        string output = await Run($"""
            Add-Content old.txt more; Set-Content new.txt made; Remove-Item sub\gone.txt; Rename-Item sub sub2; mkdir deep\er | Out-Null
            Set-Content "$env:TEMP\t.txt" temp; "temp " + (Get-Content "$env:TEMP\t.txt")
            Set-Content '{_outside}\keep' gone
            Remove-Item '{_outside}\keep' -Force
            Set-Content '{_outside}\new' made
            Set-Content '{home}' made
            try {"{"} [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software', $true).ToString() {"}"} catch {"{"} 'registry closed' {"}"}
            exit 7
            """);

        Assert.Contains("temp temp", output);
        Assert.Contains("exit 7", output);
        Assert.Contains("registry closed", output);
        Assert.Contains("more", File.ReadAllText(Path.Combine(_project, "old.txt")));
        Assert.True(File.Exists(Path.Combine(_project, "new.txt")));
        Assert.True(Directory.Exists(Path.Combine(_project, "sub2")) && Directory.Exists(Path.Combine(_project, "deep", "er")));
        Assert.False(File.Exists(Path.Combine(_project, "sub2", "gone.txt")));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(_outside, "keep")));
        Assert.False(File.Exists(Path.Combine(_outside, "new")));
        Assert.False(File.Exists(home));
    }

    [Fact]
    public async Task ALinkInTheProjectDoesNotOpenWhatItLeadsTo()
    {
        NeedsWindows();
        using (Process made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{_project}\\way\" \"{_outside}\"") { CreateNoWindow = true })!)
            await made.WaitForExitAsync();
        Assert.True(File.Exists(Path.Combine(_project, "way", "keep")));

        await Run("Set-Content way\\keep gone; Set-Content way\\new made");

        Assert.Equal("kept", File.ReadAllText(Path.Combine(_outside, "keep")));
        Assert.False(File.Exists(Path.Combine(_outside, "new")));
        Directory.Delete(Path.Combine(_project, "way"));
    }

    [Fact]
    public async Task OtherWaysOutAreClosed()
    {
        NeedsWindows();
        await Run($"""
            try {"{"} ([wmiclass]'Win32_Process').Create("cmd /c echo x> {_outside}\wmi.txt") {"}"} catch {"{}"}
            try {"{"} $shell = New-Object -ComObject Shell.Application; $shell.ShellExecute('cmd.exe', '/c echo x> {_outside}\com.txt', '', 'open', 0) {"}"} catch {"{}"}
            Start-Process cmd.exe -ArgumentList '/c echo x> {_outside}\start.txt' -WindowStyle Hidden -Wait
            Stop-Process -Id {Environment.ProcessId} -Force
            Start-Sleep 2
            """);

        Assert.Equal(["keep"], Directory.GetFiles(_outside).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AProgramItBuiltIsANormalProgramAfterwards()
    {
        NeedsWindows();
        string program = Path.Combine(_project, "tool.exe");
        await Run("Copy-Item C:\\Windows\\System32\\whoami.exe tool.exe");
        Assert.Contains("S-1-16-8192", await Whoami(program)); // medium, as everything the person starts

        // And a later command can still replace it.
        string output = await Run("Set-Content tool.exe other; (Get-Item tool.exe).Length");
        Assert.DoesNotContain("denied", output);
        Assert.Contains("7", output);

        static async Task<string> Whoami(string path)
        {
            using Process process = Process.Start(new ProcessStartInfo(path, "/groups") { RedirectStandardOutput = true, CreateNoWindow = true })!;
            return await process.StandardOutput.ReadToEndAsync();
        }
    }

    [Fact]
    public async Task EverydayToolsWork()
    {
        NeedsWindows();
        string output = await Run("""
            curl.exe -sI https://api.nuget.org/v3/index.json -m 15 | Select-Object -First 1
            if (Get-Command node -ErrorAction Ignore) { node -e "console.log(require('child_process').spawnSync('cmd',['/c','echo node-child']).stdout+'')" } else { 'node-child' }
            git init -q . ; git add old.txt; git -c user.name=x -c user.email=x@example.com commit -qm first; git log --oneline
            """);

        Assert.Contains("node-child", output);
        Assert.Contains("first", output);
    }

    [Fact]
    public async Task ARefusedCommandIsPutToThePersonWhenItIsSentAgain()
    {
        NeedsWindows();
        // The text check sees nothing here: the script leads out only when it runs.
        File.WriteAllText(Path.Combine(_project, "out.ps1"), $"Set-Content '{_outside}\\script.txt' made -ErrorAction Stop");
        const string Command = "powershell -NoProfile -ExecutionPolicy Bypass -File .\\out.ps1";
        var call = new AgentToolCall(AgentToolNames.RunCommand, new Dictionary<string, string> { ["command"] = Command });
        AgentPermissionDecision Decide() => CommandSafetyReviewer.Evaluate(call, _scope, CommandReviewMode.AutoApprove);
        Assert.Equal(AgentPermission.Allow, Decide().Permission);

        AgentToolResult first = await Executor().ExecuteAsync(call, default);
        Assert.Contains("send exactly the same command again", first.Output + first.Error);
        Assert.False(File.Exists(Path.Combine(_outside, "script.txt")));

        AgentPermissionDecision again = Decide();
        Assert.Equal(AgentPermission.Ask, again.Permission);
        Assert.NotNull(again.Outside);
        AgentToolResult withoutYes = await Executor().ExecuteAsync(call, default);
        Assert.False(withoutYes.Succeeded);
        Assert.False(File.Exists(Path.Combine(_outside, "script.txt")));

        AgentToolResult allowed = await Executor().ExecuteAsync(call with { Outside = again.Outside }, default);
        Assert.True(allowed.Succeeded, allowed.Error);
        Assert.True(File.Exists(Path.Combine(_outside, "script.txt")));
    }

    [Fact]
    public async Task ABackgroundTaskAndAProjectCheckAreLockedInToo()
    {
        NeedsWindows();
        using var tasks = new AgentBackgroundTaskManager();
        AgentBackgroundTaskSnapshot task = tasks.StartBackgroundTask($"Set-Content '{_outside}\\task.txt' made; 'done'; exit 3", _project, 30, null, _scope, null);
        await tasks.WaitForTaskOrWakeTimerAsync(task.Id, 30, default);
        Assert.Contains("done", tasks.GetTask(task.Id)!.OutputTail);
        Assert.Contains("denied", tasks.GetTask(task.Id)!.OutputTail);
        Assert.Contains("send exactly the same command again", tasks.GetTask(task.Id)!.OutputTail);

        await ProjectChecks.RunAsync(new ProjectCheckCommand("test", ProjectCheckKind.DotNet, "cmd.exe", ["/d", "/c", $"echo x> {_outside}\\check.txt"], _project, []), TimeSpan.FromSeconds(20), default, _scope);

        Assert.Equal(["keep"], Directory.GetFiles(_outside).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AFileThatWasMovedIntoTheProjectWorksAtTheNextTry()
    {
        NeedsWindows();
        await Run("1");
        File.WriteAllText(Path.Combine(_outside, "moved.txt"), "moved");
        File.Move(Path.Combine(_outside, "moved.txt"), Path.Combine(_project, "moved.txt"));
        var call = new AgentToolCall(AgentToolNames.RunCommand, new Dictionary<string, string> { ["command"] = "Set-Content moved.txt changed -ErrorAction Stop" });

        AgentToolResult first = await Executor().ExecuteAsync(call, default);
        Assert.Contains("send the same command again", first.Error);
        Assert.True((await Executor().ExecuteAsync(call, default)).Succeeded);

        Assert.Equal("changed", File.ReadAllText(Path.Combine(_project, "moved.txt")).Trim());
    }

    [Fact]
    public void MarkingThatWasInterruptedStartsOver()
    {
        NeedsWindows();
        string note = Path.Combine(_base, "unfinished");
        Assert.Null(WindowsMark.Open(_project, unfinished: note));
        Assert.False(File.Exists(note));
        File.WriteAllText(Path.Combine(_outside, "late.txt"), "x");
        File.Move(Path.Combine(_outside, "late.txt"), Path.Combine(_project, "late.txt"));
        File.WriteAllText(note, string.Empty); // as if the app had been closed in the middle

        Assert.Null(WindowsMark.Open(_project, unfinished: note));

        Assert.True(WindowsMark.IsMarked(Path.Combine(_project, "late.txt")));
        Assert.False(File.Exists(note));
    }

    [Fact]
    public async Task PythonFromAModelCannotReachThePersonsFiles()
    {
        NeedsWindows();
        Assert.SkipWhen(PythonInterpreter.Find() == null, "The app's Python is not on this computer.");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        await using var python = new PythonSession(PythonInterpreter.Find()!);

        PythonExecutionResult result = await python.RunAsync($$"""
            import os, subprocess, tempfile, json, sqlite3, ssl, ctypes, math
            def attempt(what):
                try:
                    return str(what())
                except Exception as error:
                    return type(error).__name__
            print('read', attempt(lambda: open(r'{{_outside}}\keep').read()))
            print('list', attempt(lambda: os.listdir(r'{{home}}')))
            print('write', attempt(lambda: open(r'{{_outside}}\made', 'w').write('x')))
            print('delete', attempt(lambda: os.remove(r'{{_outside}}\keep')))
            print('child', attempt(lambda: subprocess.run(['cmd', '/c', r'type {{_outside}}\keep'], capture_output=True, text=True).stdout))
            print('app', ctypes.windll.kernel32.OpenProcess(0x1F0FFF, False, {{Environment.ProcessId}}))
            print('own', attempt(lambda: open('own.txt', 'w').write('fine')), open('own.txt').read(), tempfile.mkstemp()[1] != '')
            """);

        Assert.True(result.Success, result.Output);
        Assert.Contains("read PermissionError", result.Output);
        Assert.Contains("list PermissionError", result.Output);
        Assert.Contains("write PermissionError", result.Output);
        Assert.Contains("delete PermissionError", result.Output);
        Assert.Contains("app 0", result.Output);
        Assert.Contains("own 4 fine True", result.Output);
        Assert.DoesNotContain("kept", result.Output);
        Assert.Equal(["keep"], Directory.GetFiles(_outside).Select(Path.GetFileName));
    }

    [Fact]
    public async Task AProgramOnlyAnAdministratorCouldOpenStillRunsWithoutThePersonsFiles()
    {
        NeedsWindows();
        const string Node = "C:\\Program Files\\nodejs\\node.exe";
        Assert.SkipUnless(File.Exists(Node), "No Node.js in Program Files.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "An administrator may open Node.js to the lock.");
        string folder = Path.Combine(_base, "code"), home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo(Node) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "-e", $$"""
            const fs = require('fs'); const t = f => { try { return f() } catch (e) { return e.code } };
            console.log(t(() => fs.readdirSync(String.raw`{{home}}`).length), t(() => fs.writeFileSync(String.raw`{{_outside}}\made`, 'x')), t(() => { fs.writeFileSync('own.txt', 'fine'); return fs.readFileSync('own.txt', 'utf8') }));
            """ })
            start.ArgumentList.Add(argument);
        Assert.True(OperatingSystem.IsWindows());
        using PosixRun run = WindowsBox.ForCode(start, folder, Path.GetDirectoryName(Node)!);
        using Process code = Process.Start(run.StartInfo)!;

        string output = (await code.StandardOutput.ReadToEndAsync()).Trim() + await code.StandardError.ReadToEndAsync();
        Assert.StartsWith("--axiom-box code-for-users", run.StartInfo.Arguments);
        Assert.Equal("EPERM EPERM fine", output);
    }

    [Fact]
    public async Task CodeEndsWhenTheAppItRunsForEnds()
    {
        NeedsWindows();
        Assert.SkipWhen(PythonInterpreter.Find() == null, "The app's Python is not on this computer.");
        string folder = Path.Combine(_base, "code"), mark = Path.Combine(folder, "late.txt");
        Directory.CreateDirectory(folder);
        using Process app = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        var start = new ProcessStartInfo(PythonInterpreter.Find()!) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { "-I", "-u", "-c", "import time; print('up'); time.sleep(6); open('late.txt', 'w')" })
            start.ArgumentList.Add(argument);
        Assert.True(OperatingSystem.IsWindows());
        using PosixRun run = WindowsBox.ForCode(start, folder, Path.GetDirectoryName(PythonInterpreter.Find()!)!);
        run.StartInfo.Arguments = run.StartInfo.Arguments.Replace("code " + Environment.ProcessId, "code " + app.Id);
        using Process code = Process.Start(run.StartInfo)!;
        Assert.Equal("up", await code.StandardOutput.ReadLineAsync());

        app.Kill();

        await code.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
        await Task.Delay(6500);
        Assert.False(File.Exists(mark));
    }

    [Fact]
    public async Task AProjectCommandEndsWhenTheAppItRunsForEnds()
    {
        NeedsWindows();
        Assert.True(OperatingSystem.IsWindows());
        // Each command keeps starting programs, so the app also ends while one is only just starting. A program holds its file open while it runs.
        await Task.WhenAll(Enumerable.Range(1, 4).Select(async i =>
        {
            using Process app = Process.Start(new ProcessStartInfo("ping.exe", "-n 120 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            var start = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"'up'; foreach ($n in 1..12) { "
                + $"$s = New-Object Diagnostics.ProcessStartInfo 'cmd.exe', ('/c ping -n 90 127.0.0.1 > held{i}-' + $n + '.txt'); "
                + "$s.UseShellExecute = $false; [void][Diagnostics.Process]::Start($s) }; Start-Sleep 90\"")
                { WorkingDirectory = _project, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            using PosixRun run = WindowsBox.ForProject(start, _scope, null, out string? why)!;
            Assert.Null(why);
            run.StartInfo.Arguments = run.StartInfo.Arguments.Replace("project " + Environment.ProcessId, "project " + app.Id);
            Assert.Contains("project " + app.Id, run.StartInfo.Arguments);
            using Process command = Process.Start(run.StartInfo)!;
            Assert.Equal("up", await command.StandardOutput.ReadLineAsync());
            string held = Path.Combine(_project, $"held{i}-{i * 2}.txt");
            for (int waited = 0; waited < 4000 && !File.Exists(held); waited++)
                await Task.Delay(5);
            Assert.True(File.Exists(held));

            app.Kill();

            await command.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token);
        }));
        string[] files = Directory.GetFiles(_project, "held*.txt");
        string running = "?";
        for (int waited = 0; waited < 10 && running != ""; waited++)
        {
            await Task.Delay(500);
            running = string.Join(" ", files.Where(IsOpen).Select(Path.GetFileName));
        }
        Assert.Equal("", running);

        static bool IsOpen(string file)
        {
            try { using FileStream alone = new(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
            catch (IOException) { return true; }
        }
    }

    private const string Git = "C:\\Program Files\\Git", Commit = "git -c user.email=t@example.invalid -c user.name=t commit --allow-empty -m locked";

    private async Task Repository(string hook)
    {
        Assert.SkipUnless(File.Exists(Git + "\\cmd\\git.exe"), "No Git in Program Files.");
        Assert.Contains("exit 0", await Run("git init -q ."));
        File.WriteAllText(Path.Combine(_project, ".git", "hooks", "pre-commit"), hook.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task AGitHookWithAProgramOfItsOwnRunsInTheSameLock()
    {
        NeedsWindows();
        Assert.SkipUnless(File.Exists("C:\\Program Files\\nodejs\\node.exe"), "No Node.js in Program Files.");
        string made = Path.Combine(_outside, "made").Replace("\\", "/");
        await Repository($$"""
            #!/usr/bin/node
            const fs = require('fs'); let out = 'refused';
            try { fs.writeFileSync('{{made}}', 'x'); out = 'written' } catch (e) { }
            fs.writeFileSync('hook.txt', 'ran ' + out);
            """);

        Assert.Contains("exit 0", await Run(Commit));

        Assert.Equal("ran refused", File.ReadAllText(Path.Combine(_project, "hook.txt")));
        Assert.False(File.Exists(made));
    }

    [Fact]
    public async Task GitsShellIsRefusedBesideAnOpenOneAndTheQuestionSaysWhy()
    {
        NeedsWindows();
        await Repository("#!/bin/sh\necho ran > hook.txt\n");
        // A normal Git shell, held open: what a person with a Git Bash window has.
        using Process open = Process.Start(new ProcessStartInfo(Git + "\\usr\\bin\\sh.exe", "-c \"echo up; read line\"")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        })!;
        try
        {
            Assert.Equal("up", await open.StandardOutput.ReadLineAsync());

            string output = await Run(Commit);

            Assert.False(File.Exists(Path.Combine(_project, "hook.txt")));
            Assert.True(OperatingSystem.IsWindows());
            Assert.Equal(WindowsBox.GitShellHint, WindowsBox.HintFor(Commit, _scope, output));
            Assert.Equal(WindowsBox.GitShellWhy, WindowsBox.WhyRefused(Commit, _scope.RootPath!));
            Assert.Contains(CommandSafetyReviewer.CheckScope(Commit, _scope.RootPath!).Findings, f => f.What == WindowsBox.GitShellWhy);
        }
        finally
        {
            open.Kill(entireProcessTree: true);
        }
    }

    [Theory]
    [InlineData("C:\\")]
    [InlineData("%USERPROFILE%")]
    [InlineData("%USERPROFILE%\\.ssh")]
    [InlineData("C:\\Windows\\Temp")]
    public void AFolderThatIsTooBroadIsNeverMarked(string folder)
    {
        NeedsWindows();
        folder = Environment.ExpandEnvironmentVariables(folder);
        string? before = WindowsMark.Label(folder);
        Assert.NotNull(WindowsMark.Open(folder));
        Assert.Equal(before, WindowsMark.Label(folder));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("", "\"\"")]
    [InlineData("two words", "\"two words\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData("C:\\a b\\", "\"C:\\a b\\\\\"")]
    public void ArgumentsAreQuotedAsProgramsReadThem(string argument, string quoted) => Assert.Equal(quoted, WindowsBox.Quote(argument));
}
