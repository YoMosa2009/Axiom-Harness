using System;
using System.Diagnostics;

namespace Malx_AI.Agent
{
    /// <summary>The seam between the shared agent and the Linux and macOS shell in Axiom.Core. Windows never uses it.</summary>
    internal static class AgentShellHost
    {
        /// <summary>THE SWITCH. While it is false no agent command runs on Linux or macOS. The app sets it at its start, and the tests.</summary>
        internal static bool PosixCommandsEnabled { get; set; }

        internal static IPosixShell? Posix { get; set; }

        internal static bool CanRunPosix => PosixCommandsEnabled && Posix != null;

        internal const string OffReason = "Commands are turned off on this system.";

        internal static string ShellName => Posix?.ShellName ?? "bash";

        internal static string SystemName => OperatingSystem.IsMacOS() ? "macOS" : "Linux";

        /// <summary>The command in this system's sandbox. Null on Windows where it runs as the person (see <see cref="WindowsBox.ForProject"/>).</summary>
        internal static PosixRun? Confine(string command, Func<ProcessStartInfo> onWindows, AgentScope scope, string workingDirectory, OutsideCommand? approved, Action<string>? unlocked = null)
        {
            if (!OperatingSystem.IsWindows())
                return Posix!.Prepare(command, scope, workingDirectory, approved);
            PosixRun? run = WindowsBox.ForProject(onWindows(), scope, approved, out string? why);
            if (why != null)
            {
                if (!WindowsBox.MayRunUnlocked(scope.RootPath))
                    throw new InvalidOperationException($"The command did not run: Windows could not lock it in, because {why.TrimEnd('.')}. Send it again, and the user is asked whether it may run without the lock.");
                _ = BackendLogService.LogEventAsync("CommandSandbox", "A command ran without the Windows lock: " + why);
                unlocked?.Invoke($"[Windows could not lock this command in, because {why.TrimEnd('.')}. It ran with your user account's full rights.]");
            }
            return run;
        }

        internal static string ForSystem(string windows, string posix) => OperatingSystem.IsWindows() ? windows : posix;
    }

    internal interface IPosixShell
    {
        string ShellName { get; }

        /// <summary>A variable as commands will see it, for the text check.</summary>
        string? Variable(string name);

        /// <summary>Prepares one command. Throws, with a message for the model, when it cannot be confined.</summary>
        /// <param name="approved">A command that leaves the project and that the user said yes to.</param>
        PosixRun Prepare(string command, AgentScope scope, string workingDirectory, OutsideCommand? approved = null);
    }

    /// <summary>One prepared command, on any system. Dispose after it has ended.</summary>
    internal abstract class PosixRun(ProcessStartInfo startInfo) : IDisposable
    {
        public ProcessStartInfo StartInfo { get; } = startInfo;

        /// <summary>Ends the command and everything it started.</summary>
        public abstract void Kill(Process process);

        public abstract void Dispose();
    }
}
