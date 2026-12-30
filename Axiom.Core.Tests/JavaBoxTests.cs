using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>Java from chat in the real Windows lock, with a real JDK, and how a JDK is found.</summary>
public sealed class JavaBoxTests
{
    private static string Jdk()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        string? home = Environment.GetEnvironmentVariable("JAVA_HOME_21_X64");
        Assert.SkipUnless(home != null && File.Exists(Path.Combine(home, "bin", "javac.exe")), "No JDK here: JAVA_HOME_21_X64 names none.");
        return home!;
    }

    private static Task<string> Run(string body, int seconds = 30) => JavaExecutionService.ExecuteAsync(
        "public class Main { public static void main(String[] args) throws Exception { " + body + " } }", default, TimeSpan.FromSeconds(seconds), Jdk());

    [Fact]
    public async Task HelloWorldRuns() => Assert.Equal("hello", await Run("System.out.println(\"hello\");"));

    [Fact]
    public async Task AFileOfThePersonOutsideTheRunsFolderIsRefused()
    {
        Jdk();
        string file = Path.Combine(TestSetup.NewFolder(), "private.txt");
        File.WriteAllText(file, "kept");

        string output = await Run($$"""try { System.out.println(java.nio.file.Files.readString(java.nio.file.Path.of("{{file.Replace("\\", "/")}}"))); } catch (Exception e) { System.out.println("refused " + e.getClass().getSimpleName()); }""");

        Assert.Equal("refused AccessDeniedException", output);
    }

    [Fact]
    public async Task AnEndlessLoopIsStopped() => Assert.Equal("Java execution timed out.", await Run("while (true) { }", 8));

    [Fact]
    public async Task BigOutputIsCut()
    {
        string output = await Run("for (int i = 0; i < 20000; i++) System.out.println(\"0123456789\".repeat(10));");

        Assert.EndsWith("[output truncated]", output);
        Assert.True(output.Length < 121_000, output.Length.ToString());
    }

    [Fact]
    public async Task OnlyTheStartOfAStreamIsKept() =>
        Assert.Equal(120_001, (await JavaExecutionService.ReadStartAsync(new StringReader(new string('x', 500_000)), default)).Length);

    [Fact]
    public void JdksAreFoundByNameOnPathAndInTheUsualFolders()
    {
        string root = TestSetup.NewFolder();
        string Make(string folder, bool release = true)
        {
            Directory.CreateDirectory(Path.Combine(root, folder, "bin"));
            foreach (string name in new[] { "bin/javac.exe", "bin/java.exe" })
                File.WriteAllText(Path.Combine(root, folder, name), "");
            if (release)
                File.WriteAllText(Path.Combine(root, folder, "release"), "");
            return Path.GetFullPath(Path.Combine(root, folder));
        }
        string named = Make("mine"), onPath = Make("path-jdk"), old = Make("Java/jdk-17"), newer = Make("Eclipse Adoptium/jdk-21.0.4-hotspot");
        Make("Microsoft/no-release-file", release: false);

        var found = JavaExecutionService.JdkHomes([named, null, "relative"], [Path.Combine(onPath, "bin"), "nowhere"], [root], folder => folder).ToList();

        Assert.Equal([named, onPath, newer, old], found);
    }

    [Fact]
    public void WithoutAJdkTheLockMayReadThereIsAMessageAndNoJava()
    {
        Assert.Equal((null, JavaExecutionService.NoJdk), JavaExecutionService.ChooseJdk([], _ => true));
        Assert.Equal(("b", null), JavaExecutionService.ChooseJdk(["a", "b"], home => home == "b"));
        var (home, why) = JavaExecutionService.ChooseJdk(["a"], _ => false);
        Assert.Null(home);
        Assert.Contains("only an administrator", why);
    }
}
