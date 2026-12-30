using Avalonia;
using Axiom.Core.Platform;
using Axiom.Core.Platform.Sandbox;
using Axiom.Core.Updates;
using Malx_AI;

namespace Axiom.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows() && args is [Malx_AI.Agent.WindowsBox.Argument, ..])
            return Malx_AI.Agent.WindowsBox.RunHelper(args);
        if (args is [GraphicsCards.Argument])
            return GraphicsCards.RunHelper();
        if (args is [SandboxHelper.Argument, ..])
            return SandboxHelper.Run(args);
        if (args is [FolderExchange.Argument, var first, var second])
            return FolderExchange.Run(first, second);
        // On Windows this app runs for development only. Without its own folder it would open the WPF app's profile.
        if (OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AXIOM_DATA_DIR")))
        {
            Console.Error.WriteLine("Set AXIOM_DATA_DIR to a test folder before running this build on Windows.");
            return 2;
        }
        if (OperatingSystem.IsWindows())
            (Malx_AI.Agent.WindowsBox.Helper, Malx_AI.Agent.WindowsBox.Data) = (Environment.ProcessPath, AppDataPaths.Root);
        GraphicsCards.Helper = Environment.ProcessPath;
        using InstanceLock? instance = InstanceLock.TryTake(AppDataPaths.Root);
        if (instance == null)
        {
            SecondCopy.AskToShow(AppDataPaths.Root);
            Console.Error.WriteLine("Yardcat is already running. Its window comes to the front.");
            return 1;
        }
        if (OwnLibraries.Load(AppContext.BaseDirectory) is { Count: > 0 } failed)
            _ = BackendLogService.LogEventAsync("OwnLibraries", "Not loaded early: " + string.Join(", ", failed));
        PortUpdater.ReportStarting();
        int code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        instance.Dispose();
        AppExit.Now(code);
        return code;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
#if DEV_SCRIPT
        // Test builds: what Avalonia and the web view complain about goes to the log, and AXIOM_WAYLAND=1 tries
        // Avalonia's native Wayland backend (experimental, and no fallback) in place of X11 through XWayland.
        System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.ConsoleTraceListener(useErrorStream: true));
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("AXIOM_WAYLAND") == "1")
            builder = builder.UseWayland();
#endif
        return builder;
    }
}

/// <summary>One running copy per data folder. The system releases the lock even when the app crashes.</summary>
internal sealed class InstanceLock : IDisposable
{
    private readonly FileStream _file;

    private InstanceLock(FileStream file) => _file = file;

    public static InstanceLock? TryTake(string folder)
    {
        Directory.CreateDirectory(folder);
        try
        {
            return new(new FileStream(Path.Combine(folder, "axiom.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose() => _file.Dispose();
}
