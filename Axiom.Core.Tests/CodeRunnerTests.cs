using Axiom.Core.Chat;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

public sealed class CodeRunnerTests
{
    private static PythonSession Session()
    {
        string? interpreter = PythonInterpreter.Find();
        Assert.SkipWhen(interpreter == null, "No Python on this computer.");
        return new PythonSession(interpreter!);
    }

    [Fact]
    public async Task PythonKeepsItsVariablesAndReportsErrors()
    {
        await using PythonSession python = Session();

        Assert.True((await python.RunAsync("x = 20")).Success);
        Assert.Equal("22", (await python.RunAsync("print(x + 2)")).Output);
        PythonExecutionResult failed = await python.RunAsync("print(missing)");
        Assert.False(failed.Success);
        Assert.Contains("NameError", failed.ErrorType);
        Assert.Contains("22", python.PriorOutput);
        Assert.Equal("Python completed with no printed output. Use print() to emit final answer.", (await python.RunAsync("y = 1")).Output);
    }

    [Fact]
    public async Task PythonAnswersInputCallsAndCannotHangOnThem()
    {
        await using PythonSession python = Session();

        PythonExecutionResult result = await python.RunAsync("import sys\n\nage = int(input('age'))\nprint(age > 0, sys.stdin.read() == '')");

        Assert.True(result.Success, result.Output);
        Assert.Equal(1, result.InputSubstitutionCount);
        Assert.Equal("False True", result.Output);
    }

    [Fact]
    public async Task PythonRunsInItsOwnFolderWithoutTheAppsEnvironment()
    {
        Environment.SetEnvironmentVariable("AXIOM_TEST_SECRET", "not-a-real-secret");
        string folder;
        await using (PythonSession python = Session())
        {
            PythonExecutionResult result = await python.RunAsync("import os\nprint(os.getcwd())\nprint('AXIOM_TEST_SECRET' in os.environ)\nopen('made.txt','w').write('x')");
            string[] lines = result.Output.Split('\n');
            folder = lines[0].Trim();
            Assert.Equal("False", lines[1].Trim());
            Assert.Contains("axiom-python-", folder);
        }
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task PythonOutputIsLimited()
    {
        await using PythonSession python = Session();

        PythonExecutionResult result = await python.RunAsync("for i in range(100000): print('0123456789')");

        Assert.True(result.Success);
        Assert.EndsWith("[output truncated]", result.Output);
        Assert.True(result.Output.Length < 200_100);
    }

    [Fact]
    public async Task ATimeLimitEndsPythonAndWhatItStarted()
    {
        await using PythonSession python = Session();
        string mark = Path.Combine(Path.GetTempPath(), "axiom-test-" + Guid.NewGuid().ToString("N")).Replace('\\', '/');
        // A child that would leave a mark three seconds from now, if it were still alive then.
        string code = "import subprocess, sys, time\n"
            + $"subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(3); open(r\"{mark}\", \"w\")'])\n"
            + "time.sleep(60)";

        PythonExecutionResult result = await python.RunAsync(code, timeoutMs: 1500);

        Assert.True(result.TimedOut);
        Assert.Equal("Python execution timed out after 1500ms.", result.Output);
        await Task.Delay(3000);
        Assert.False(File.Exists(mark));
        Assert.Equal("1", (await python.RunAsync("print(1)")).Output);
    }

    [Theory]
    [InlineData(false, "/usr/bin/python3", true, "/usr/bin/python3")]
    [InlineData(true, "/opt/homebrew/bin/python3", false, "/opt/homebrew/bin/python3")]
    [InlineData(true, "/usr/bin/python3", true, "/usr/bin/python3")]
    [InlineData(true, "/usr/bin/python3", false, null)]
    public void FindsPythonWithoutOpeningTheMacInstaller(bool mac, string installed, bool commandLineTools, string? expected) =>
        Assert.Equal(expected, PythonInterpreter.Find(mac, windows: false, ["/usr/bin", "relative"], path => path == installed, () => commandLineTools));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheIncludedPythonComesBeforeTheComputersOwn(bool mac)
    {
        Assert.Equal("/app/python", PythonInterpreter.Find(mac, windows: false, ["/usr/bin"], _ => true, () => true, "/app/python"));
        Assert.Equal(mac ? "/opt/homebrew/bin/python3" : "/usr/bin/python3",
            PythonInterpreter.Find(mac, windows: false, ["/usr/bin"], path => path != "/app/python", () => true, "/app/python"));
    }

    [Fact]
    public async Task TheIncludedPythonReadsItsOwnFolderAndNothingBesideIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || PythonInterpreter.Find() != PythonInterpreter.Included, "No included Python in this build.");
        await using PythonSession python = Session();

        string beside = Path.Combine(AppContext.BaseDirectory, "Axiom.Core.Tests.dll");
        Assert.True(File.Exists(beside));
        PythonExecutionResult result = await python.RunAsync(
            "import os, sys, ssl, sqlite3, ctypes, decimal\nprint(os.__file__.startswith(sys.prefix))\n"
            + $"try:\n    open(r'{beside}', 'rb').read(1)\n    print('read')\nexcept OSError:\n    print('refused')");

        Assert.Equal("True\nrefused", result.Output);
    }

    [Fact]
    public void WhatAnEndedAppLeftBehindIsDeletedAfterADay()
    {
        string temp = TestSetup.NewFolder();
        string Made(string name, int hours)
        {
            string folder = Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
            File.WriteAllText(Path.Combine(folder, "left.txt"), "x");
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddHours(-hours));
            return folder;
        }
        string[] old = [Made("axiom-python-a", 30), Made("axiom-java-b", 30), Made(Path.Combine("Axiom", "JavaSandbox", "c"), 30)];
        string[] stays = [Made("axiom-python-new", 2), Made("someone-elses", 30)];

        CodeFolders.Clean(temp, DateTime.UtcNow.AddDays(-1));

        Assert.All(old, folder => Assert.False(Directory.Exists(folder)));
        Assert.All(stays, folder => Assert.True(Directory.Exists(folder)));
    }

    [Fact]
    public async Task JavaRunsWhenAJdkIsThere()
    {
        string result = await JavaExecutionService.ExecuteAsync("public class Sum { public static void main(String[] a) { System.out.println(2 + 3); } }", default);
        Assert.SkipWhen(result.StartsWith("Java execution is unavailable", StringComparison.Ordinal), "No JDK on this computer.");

        Assert.Equal("5", result.Trim());
    }
}
