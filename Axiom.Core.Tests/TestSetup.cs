using System.Runtime.CompilerServices;
using Axiom.Core.Platform.Sandbox;
using System.Xml.Linq;

namespace Axiom.Core.Tests;

internal static class TestSetup
{
    public static string DataFolder { get; } = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));

    /// <summary>AppDataPaths reads the folder once, so it must be set before any test touches the app's code.</summary>
    [ModuleInitializer]
    internal static void UseTestDataFolder()
    {
        // The sandbox starts the running program as its helper, which here is the test program.
        if (Environment.GetCommandLineArgs() is [_, SandboxHelper.Argument, ..] line)
            Environment.Exit(SandboxHelper.Run(line[1..]));
        if (Environment.GetCommandLineArgs() is [_, Malx_AI.GraphicsCards.Argument])
            Environment.Exit(Malx_AI.GraphicsCards.RunHelper());
        Malx_AI.GraphicsCards.Helper = Environment.ProcessPath;
        Malx_AI.GraphicsCards.AcceptSoftware = Environment.GetEnvironmentVariable("AXIOM_SOFTWARE_CARD") == "1";
        // And as a made-up MCP server.
        if (Environment.GetCommandLineArgs() is [_, FakeMcp.Argument, ..] mcp)
            Environment.Exit(FakeMcp.RunStdio(mcp[2]));
        if (OperatingSystem.IsWindows() && Environment.GetCommandLineArgs() is [_, Malx_AI.Agent.WindowsBox.Argument, ..] boxed)
            Environment.Exit(Malx_AI.Agent.WindowsBox.RunHelper(boxed[1..]));
        if (OperatingSystem.IsWindows())
        {
            Malx_AI.Agent.WindowsBox.Helper = Environment.ProcessPath;
            Malx_AI.Agent.WindowsBox.Data = DataFolder + "-box";
            Malx_AI.PythonInterpreter.OnWindows = CopyOfPython();
        }
        else
        {
            Malx_AI.PythonSession.Confine = CodeSandbox.Python;
            Malx_AI.JavaExecutionService.Confine = CodeSandbox.Java;
        }
        Directory.CreateDirectory(DataFolder);
        Environment.SetEnvironmentVariable("AXIOM_DATA_DIR", DataFolder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (string folder in new[] { DataFolder, DataFolder + "-box" }.Where(Directory.Exists))
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        };
    }

    // The lock changes who may read the interpreter's folder, so the tests use their own copy of the installed app's.
    private static string CopyOfPython()
    {
        string installed = Path.GetDirectoryName(Malx_AI.PythonInterpreter.OnWindows)!, copy = Path.Combine(AppContext.BaseDirectory, "test-python");
        if (Directory.Exists(installed) && !File.Exists(Path.Combine(copy, "python.exe")))
        {
            Directory.CreateDirectory(copy);
            foreach (string file in Directory.GetFiles(installed).OrderBy(file => Path.GetFileName(file) == "python.exe"))
                File.Copy(file, Path.Combine(copy, Path.GetFileName(file)), overwrite: true);
        }
        return Path.Combine(copy, "python.exe");
    }

    public static string NewFolder()
    {
        string folder = Path.Combine(DataFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Null when the tests run away from the repository, e.g. inside the Linux test root.</summary>
    public static string? RepositoryRoot()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Axiom.Core", "Axiom.Core.csproj")))
                return folder.FullName;
        return null;
    }

    public static HashSet<string> LinkedSources(string project) => XDocument.Load(project).Descendants("Compile")
        .Select(item => item.Attribute("Include")?.Value.Replace('\\', '/'))
        .OfType<string>().Where(path => path.StartsWith("../Malx_AI/", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
