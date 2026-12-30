using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Malx_AI.Agent
{
    public enum CommandReviewMode
    {
        /// <summary>Automatically approves safe project commands and declines unsafe/destructive ones on the user's behalf.</summary>
        AutoReview,

        /// <summary>Asks the user before running every command or file edit.</summary>
        ManualReview,

        /// <summary>Runs commands automatically (still enforces hard safety blocks and project scope confinement).</summary>
        AutoApprove
    }

    /// <summary>
    /// Remembers which processes the agent's shells started. Every shell joins one Windows job
    /// object, which its children inherit and keep after the shell exits, so a program launched
    /// with Start-Process is still known to be the agent's. The job sets no limits.
    /// </summary>
    public static class AgentProcessOwnership
    {
        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const int BasicLimitInformationClass = 2;
        private const uint BreakawayAllowed = 0x800;
        private static readonly IntPtr Job = CreateJob();

        private static IntPtr CreateJob()
        {
            if (!OperatingSystem.IsWindows())
                return IntPtr.Zero;
            IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
            // A program that asks to leave its parent's job (some installers do) must still start.
            var limits = new BasicLimits { LimitFlags = BreakawayAllowed };
            if (job != IntPtr.Zero)
                SetInformationJobObject(job, BasicLimitInformationClass, ref limits, (uint)Marshal.SizeOf<BasicLimits>());
            return job;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicLimits
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref BasicLimits info, uint length);

        public static void Claim(System.Diagnostics.Process process)
        {
            if (Job == IntPtr.Zero)
                return;
            try { AssignProcessToJobObject(Job, process.Handle); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // It already exited. An unclaimed process is simply not stoppable here.
            }
        }

        public static bool IsOwned(int processId)
        {
            if (Job == IntPtr.Zero || processId <= 0 || processId == Environment.ProcessId)
                return false;
            IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (handle == IntPtr.Zero)
                return false;
            try { return IsProcessInJob(handle, Job, out bool inJob) && inJob; }
            finally { CloseHandle(handle); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }

    /// <summary>
    /// Fast deterministic safety & scope reviewer for commands and tool calls in Workplace.
    /// Enforces strict folder confinement and decides safe vs unsafe commands autonomously in Auto-Review mode.
    /// </summary>
    public static class CommandSafetyReviewer
    {
        private sealed record RiskRule(Regex Pattern, string Reason);

        private static readonly RiskRule[] AutoDenyCommandRules =
        [
            new(new Regex(@"(?<![\w-])(Set-ExecutionPolicy|New-Service|Stop-Service|Stop-Process|taskkill)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                "modifies system processes, services, or execution policy"),
            new(new Regex(@"(?<![\w-])(reg\s+(add|delete|import)|regedit|schtasks|netsh|icacls|takeown)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                "alters Windows registry, permissions, or scheduled tasks"),
            new(new Regex(@"(?<![\w-])(winget|choco|scoop|msiexec)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                "installs or removes system-wide software"),
            new(new Regex(@"\b(npm|pnpm|yarn)\s+(?:install|i|add|uninstall|remove)\b[^\r\n]*\s(?:-g|--global)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                "installs or removes global software packages"),
            new(new Regex(@"\b(pip|npm|pnpm|yarn)\s+uninstall\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                "uninstalls packages"),
            new(new Regex(@"(?<![\w-])(Invoke-Expression|iex)\b|\s-(?:EncodedCommand|enc)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
                "runs dynamically evaluated or encoded shell code")
        ];

        private static readonly Regex DeleteCommandRegex = new(
            @"(?<![\w-])(Remove-Item|del|erase|rd|rmdir|rm)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UnsafeDeleteTargetRegex = new(
            @"(?:^|[\s""'])(?:\.git(?=[\\/]|$|\s|""|')|\.{1,2}[\\/]?(?=\s|""|'|$)|\*|\.[\\/]\*)(?:$|[\s""'])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex NetworkCommandRegex = new(
            @"(?<![\w-])(Invoke-WebRequest|Invoke-RestMethod|iwr|irm|curl|wget)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HttpUrlRegex = new(
            @"https?://(?<host>[^\s/""'`;|><:]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PipeToShellRegex = new(
            @"\|\s*(?:iex|Invoke-Expression|powershell|pwsh|cmd|sh|bash)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex StartProcessRegex = new(
            @"(?<![\w-])Start-Process\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UnsafeStartProcessArgsRegex = new(
            @"-Verb\s+RunAs\b|Start-Process\s+[""']?(?:powershell|pwsh|cmd|wscript|cscript|msiexec)(?:\.exe)?\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex LocalInstallRegex = new(
            @"\b(pip|pip3|npm|pnpm|yarn)\s+(install|add|i)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex MoveRenameClearRegex = new(
            @"(?<![\w-])(Move-Item|Rename-Item|Clear-Content)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex WindowsAbsolutePathRegex = new(
            @"""(?<path>(?<![A-Za-z0-9_])[A-Za-z]:(?!//)[\\/][^""\r\n]+)""|'(?<path>(?<![A-Za-z0-9_])[A-Za-z]:(?!//)[\\/][^'\r\n]+)'|(?<path>(?<![A-Za-z0-9_])[A-Za-z]:(?!//)[\\/][^\s""'`;|><\r\n]*)",
            RegexOptions.Compiled);

        private static readonly Regex RelativeEscapeRegex = new(
            @"(?:^|[\s""'=])(?<rel>(?:\.\.[\\/])+[^\s""'`;|><\r\n]*)",
            RegexOptions.Compiled);

        private static readonly string[] AllowedSystemExecutablePrefixes =
        [
            @"c:\windows\system32\",
            @"c:\windows\syswow64\",
            @"c:\program files\",
            @"c:\program files (x86)\"
        ];

        /// <summary>
        /// Ways of ending a process other than Stop-Process and taskkill. A logged run was refused
        /// those two and then succeeded with Invoke-CimMethod, so they are reviewed alike.
        /// </summary>
        private static readonly Regex OtherProcessKillRegex = new(
            @"\b(?:Invoke-CimMethod|Invoke-WmiMethod|icim|iwmi)\b[\s\S]*\bTerminate\b|\.(?:Kill|Terminate)\s*\(|\bwmic\b[\s\S]*\bprocess\b[\s\S]*\b(?:delete|terminate)\b|(?<![\w-])(?:spps|pskill|tskill)(?![\w-])|(?<![\w-])kill\s+(?:-\w+\s+)*\d",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>One whole statement that stops processes named only by literal id.</summary>
        private static readonly Regex StopByIdStatementRegex = new(
            @"^(?:Stop-Process(?:\s+-Id)?\s+(?<ids>\d+(?:\s*,\s*\d+)*)(?:\s+(?:-Force|-ErrorAction\s+\w+))*|taskkill(?:\.exe)?(?:\s+(?:/PID\s+(?<ids>\d+)|/T|/F))+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal const string StopOwnProcessAdvice =
            " To stop a process this agent started, use stop_background_task, or send a command that only does "
            + "Stop-Process -Id <id>[,<id>] -Force (or taskkill /PID <id> /T /F) with literal process ids.";

        /// <summary>
        /// True when every statement stops processes by literal id and every id belongs to a
        /// process the agent started. Anything else in the command (a pipe, a variable, a name)
        /// makes it false.
        /// </summary>
        internal static bool StopsOnlyOwnedProcesses(string command, Func<int, bool> isOwned)
        {
            string[] statements = (command ?? string.Empty).Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool stops = false;
            foreach (string statement in statements)
            {
                // Waiting a moment and looking the process up again changes nothing.
                if (HarmlessFollowUpRegex.IsMatch(statement))
                    continue;
                Match match = StopByIdStatementRegex.Match(statement);
                if (!match.Success)
                    return false;
                stops = true;
                foreach (Capture capture in match.Groups["ids"].Captures)
                {
                    foreach (string id in capture.Value.Split(',', StringSplitOptions.TrimEntries))
                    {
                        if (!int.TryParse(id, out int pid) || !isOwned(pid))
                            return false;
                    }
                }
            }

            return stops;
        }

        private static readonly Regex HarmlessFollowUpRegex = new(
            @"^(?:Start-Sleep(?:\s+-(?:Seconds|Milliseconds|s))?\s+\d+|Get-Process\s+-Id\s+\d+(?:\s*,\s*\d+)*(?:\s+-ErrorAction\s+\w+)?)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static AgentPermissionDecision Evaluate(
            AgentToolCall call,
            AgentScope scope,
            CommandReviewMode mode,
            IReadOnlyCollection<string>? sessionAllowList = null,
            Func<int, bool>? isOwnedProcess = null)
        {
            ArgumentNullException.ThrowIfNull(call);

            // First apply baseline hard blocks & manual/auto checks.
            AgentApprovalMode baselineMode = mode == CommandReviewMode.ManualReview
                ? AgentApprovalMode.Manual
                : AgentApprovalMode.Auto;
            AgentPermissionDecision baseline = AgentPermissionPolicy.Evaluate(call, baselineMode, sessionAllowList);
            if (baseline.Permission == AgentPermission.Deny)
                return baseline;

            if (string.Equals(call.Tool, AgentToolNames.RunCommand, StringComparison.OrdinalIgnoreCase)
                || string.Equals(call.Tool, AgentToolNames.StartBackgroundTask, StringComparison.OrdinalIgnoreCase))
            {
                string command = call.Arg("command");
                if (!scope.EntireComputer && !string.IsNullOrWhiteSpace(scope.RootPath))
                {
                    // What runs is the command without a shell wrapped around it, so that is what is checked and shown.
                    string runs = AgentToolExecutor.NormalizeCommand(command);
                    CommandScopeVerdict verdict = CheckScope(runs, scope.RootPath, scope.AllowsRead, call.Arg("cwd"), scope.Temp);
                    if (runs != command && CheckScope(command, scope.RootPath, scope.AllowsRead, call.Arg("cwd"), scope.Temp) is { Closed: not null } wrapped)
                        verdict = verdict.With(wrapped);
                    if (!verdict.StaysInside)
                    {
                        if (NeverRuns(verdict, scope) is { } never)
                            return new AgentPermissionDecision(AgentPermission.Deny, "Blocked by strict project scope: " + never);
                        // A command that is refused for what it is stays refused.
                        if (mode == CommandReviewMode.AutoReview && EvaluateAutoReviewDangerReason(command, scope) is { } danger)
                            return new AgentPermissionDecision(AgentPermission.Deny, $"Auto-Review declined this command because it {danger}.");
                        var outside = new OutsideCommand(call.Tool, runs, call.Arg("cwd"), verdict.Findings);
                        return new AgentPermissionDecision(AgentPermission.Ask, outside.Explain(scope.RootPath)) { Outside = outside, NoPush = mode == CommandReviewMode.AutoReview };
                    }
                }

                // Without the lock nothing holds a script in the project, so the person decides, in every mode.
                bool declined = mode == CommandReviewMode.AutoReview && !AgentPermissionPolicy.MatchesAllowList(command, sessionAllowList)
                    && !StopsOnlyOwnedProcesses(command, isOwnedProcess ?? AgentProcessOwnership.IsOwned) && EvaluateAutoReviewDangerReason(command, scope) != null;
                if (!declined && WindowsBox.UnlockedQuestion(scope) is { } question)
                    return new AgentPermissionDecision(AgentPermission.Ask, question) { Unlocked = true, NoPush = mode == CommandReviewMode.AutoReview };

                if (mode == CommandReviewMode.ManualReview)
                    return new AgentPermissionDecision(AgentPermission.Ask, "Review Every Command: waiting for your approval.");

                if (mode == CommandReviewMode.AutoApprove)
                    return new AgentPermissionDecision(AgentPermission.Allow, "Auto-Run enabled.");

                // AutoReview: decide autonomously on the user's behalf without interrupting them.
                if (AgentPermissionPolicy.MatchesAllowList(command, sessionAllowList))
                    return new AgentPermissionDecision(AgentPermission.Allow, "Allowed for this session.");

                if (StopsOnlyOwnedProcesses(command, isOwnedProcess ?? AgentProcessOwnership.IsOwned))
                    return new AgentPermissionDecision(AgentPermission.Allow, "Auto-Review: stops only processes this agent started.");

                if (EvaluateAutoReviewDangerReason(command, scope) is string denyReason)
                {
                    return new AgentPermissionDecision(
                        AgentPermission.Deny,
                        $"Auto-Review declined this command because it {denyReason}."
                        + (OperatingSystem.IsWindows() && denyReason.Contains("processes", StringComparison.Ordinal) ? StopOwnProcessAdvice : string.Empty));
                }

                return new AgentPermissionDecision(AgentPermission.Allow, "Auto-Review: approved safe project command.") { NoPush = true };
            }

            if (string.Equals(call.Tool, AgentToolNames.BrowserControl, StringComparison.OrdinalIgnoreCase))
            {
                string action = call.Arg("action", "open").Trim().ToLowerInvariant();
                string destination = call.Arg("destination");
                if (!scope.EntireComputer
                    && !string.IsNullOrWhiteSpace(destination)
                    && action is "download" or "install")
                {
                    string resolvedDest = Path.IsPathRooted(destination)
                        ? Path.GetFullPath(destination)
                        : Path.GetFullPath(Path.Combine(scope.WorkingDirectory, destination));
                    if (!scope.Allows(resolvedDest))
                    {
                        return new AgentPermissionDecision(
                            AgentPermission.Deny,
                            $"Blocked by strict project scope: destination '{resolvedDest}' is outside '{scope.RootPath}'.");
                    }
                }

                if (action == "install")
                {
                    if (mode == CommandReviewMode.AutoApprove)
                        return new AgentPermissionDecision(AgentPermission.Allow, "Auto-Run enabled for browser install.");
                    if (mode == CommandReviewMode.AutoReview)
                        return new AgentPermissionDecision(AgentPermission.Deny, "Auto-Review declined running an external installer automatically.");
                    return new AgentPermissionDecision(AgentPermission.Ask, "Review required before running an installer.");
                }

                if (mode == CommandReviewMode.ManualReview && action is "download" or "open" or "navigate")
                    return new AgentPermissionDecision(AgentPermission.Ask, $"Review Every Command: waiting for your approval for browser {action}.");

                return new AgentPermissionDecision(AgentPermission.Allow, "Browser lookup/navigation allowed.");
            }

            return baseline;
        }

        private static string? EvaluateAutoReviewDangerReason(string command, AgentScope scope)
        {
            if (!OperatingSystem.IsWindows())
            {
                bool unscoped = scope.EntireComputer || string.IsNullOrWhiteSpace(scope.RootPath);
                return PosixCommandScope.RiskReason(command, unscoped, scope.RootPath);
            }

            RiskRule? alwaysDanger = AutoDenyCommandRules.FirstOrDefault(r => r.Pattern.IsMatch(command));
            if (alwaysDanger != null)
                return alwaysDanger.Reason;

            if (GitCommands.FindsRisky(command))
                return "runs a potentially destructive or remote-mutating git operation";

            if (OtherProcessKillRegex.IsMatch(command))
                return "modifies system processes, services, or execution policy";

            bool isUnscoped = scope.EntireComputer || string.IsNullOrWhiteSpace(scope.RootPath);

            if (DeleteCommandRegex.IsMatch(command))
            {
                if (isUnscoped)
                    return "deletes files without a confined project folder";
                if (UnsafeDeleteTargetRegex.IsMatch(command))
                    return "targets the project root, wildcards, or repository metadata for deletion";
            }

            if (MoveRenameClearRegex.IsMatch(command) && isUnscoped)
                return "modifies or clears files without a confined project folder";

            if (LocalInstallRegex.IsMatch(command) && isUnscoped)
                return "installs packages without a confined project folder";

            if (NetworkCommandRegex.IsMatch(command))
            {
                if (PipeToShellRegex.IsMatch(command))
                    return "pipes network content into a shell interpreter";

                MatchCollection urls = HttpUrlRegex.Matches(command);
                if (urls.Count == 0 || urls.Any(m => !IsLoopbackHost(m.Groups["host"].Value)))
                    return "makes external network requests or downloads content";
            }

            if (StartProcessRegex.IsMatch(command) && (isUnscoped || UnsafeStartProcessArgsRegex.IsMatch(command)))
                return "launches a privileged or external host process";

            return null;
        }

        private static bool IsLoopbackHost(string host)
            => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "[::1]", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);

        /// <summary>The same as <see cref="CheckScope"/>, as a yes or no with the first place found.</summary>
        public static bool ReferencesPathOutsideScope(string command, string scopeRoot, out string? offendingPath, Func<string, bool>? readableOutside = null, string? workingDirectory = null)
        {
            ScopeFinding? first = CheckScope(command, scopeRoot, readableOutside, workingDirectory).Findings.FirstOrDefault();
            offendingPath = first == null ? null : first.Reach == ScopeReach.Unclear ? first.What + WindowsCommandScope.Unclear : first.What;
            return first != null;
        }

        /// <summary>
        /// Which places outside <paramref name="scopeRoot"/> a shell command would reach, or may.
        /// Read-only invocation of standard system/Program Files binaries is allowed unless paired with write/delete commands.
        /// </summary>
        /// <param name="readableOutside">Paths outside the scope the command may still read (files the user attached).</param>
        /// <param name="workingDirectory">Where the command starts, when not the scope root.</param>
        /// <param name="temp">The project's own temporary folder, where TEMP leads for the command.</param>
        internal static CommandScopeVerdict CheckScope(string command, string scopeRoot, Func<string, bool>? readableOutside = null, string? workingDirectory = null, string? temp = null)
        {
            if (string.IsNullOrWhiteSpace(command) || string.IsNullOrWhiteSpace(scopeRoot))
                return CommandScopeVerdict.Inside;

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!OperatingSystem.IsWindows())
            {
                // The Mac's usual file system ignores case; Linux does not.
                return PosixCommandScope.Check(
                    command, scopeRoot, home,
                    PosixCommandScope.DefaultResolveLink, readableOutside,
                    AgentShellHost.Posix is { } shell ? shell.Variable : Environment.GetEnvironmentVariable, OperatingSystem.IsMacOS(),
                    workingDirectory: workingDirectory, temp: temp);
            }

            string normalizedRoot;
            try
            {
                normalizedRoot = Path.GetFullPath(scopeRoot).TrimEnd(Path.DirectorySeparatorChar);
            }
            catch
            {
                return new([new ScopeFinding(scopeRoot, ScopeReach.Unclear)]);
            }

            bool changesFiles = Regex.IsMatch(command, @"\b(Remove-Item|del|rm|rd|rmdir|Write|Set-Content|Add-Content|Out-File|Copy-Item|Move-Item)\b", RegexOptions.IgnoreCase);
            // Installed programs may be started, and a file the user attached may be read by a command, never changed by one.
            bool AllowedOutside(string path) =>
                !changesFiles && (AllowedSystemExecutablePrefixes.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && ClosedPlaces.At(path, home, all: false) == null
                    || (readableOutside != null && !AgentChurn.CommandWrites(command) && readableOutside(path)));

            // Follow what the command would do.
            CommandScopeVerdict verdict = WindowsCommandScope.Check(
                command, normalizedRoot, workingDirectory, new WindowsCommandScope.Context { AllowedOutside = AllowedOutside, Temp = temp }, out IReadOnlyCollection<string> visited, out IReadOnlyCollection<string> content);

            // Then look for paths in its text once more, without the parts that are only a message or a pattern.
            string text = content.OrderByDescending(part => part.Length).Aggregate(command, (rest, part) => rest.Replace(part, " ", StringComparison.Ordinal));
            bool Inside(string full) => new[] { normalizedRoot, temp }.OfType<string>().Any(own =>
                full.TrimEnd('\\').Equals(own.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || full.StartsWith(own.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
            var more = new List<ScopeFinding>();
            if (WindowsBox.WhyRefused(command, normalizedRoot) is { } refused)
                more.Add(new ScopeFinding(refused, ScopeReach.Unclear));
            foreach (Match match in WindowsAbsolutePathRegex.Matches(text))
            {
                string rawPath = match.Groups["path"].Value.TrimEnd('.', ',', ';', ')', ']', '}');
                if (rawPath.StartsWith("http", StringComparison.OrdinalIgnoreCase) || rawPath.Contains("://", StringComparison.Ordinal))
                    continue;
                string? full = FullPath(rawPath);
                if (full == null)
                    more.Add(new ScopeFinding(rawPath, ScopeReach.Unclear));
                else if (!Inside(full) && !AllowedOutside(full) && !verdict.Findings.Any(f => f.Path != null && f.Path.Equals(full.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
                    more.Add(new ScopeFinding(rawPath, ClosedPlaces.At(full, home, all: verdict.StaysInside) != null ? ScopeReach.Closed : ScopeReach.Outside, full.TrimEnd('\\')));
            }
            // A step up counts from wherever the command may stand by then.
            foreach (Match match in RelativeEscapeRegex.Matches(text))
            {
                string rel = match.Groups["rel"].Value;
                if (visited.Append(normalizedRoot).All(folder => FullPath(Path.Combine(folder, rel)) is not { } full || !Inside(full)) && verdict.StaysInside)
                    more.Add(new ScopeFinding(rel, ScopeReach.Outside, FullPath(Path.Combine(normalizedRoot, rel))));
            }
            return verdict.With(more.Count == 0 ? CommandScopeVerdict.Inside : CommandScopeVerdict.Of(more, command, normalizedRoot));
        }

        private static string? FullPath(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                return null;
            }
        }

        /// <summary>Why nobody can approve this command, or null when the user may.</summary>
        internal static string? NeverRuns(CommandScopeVerdict verdict, AgentScope scope)
        {
            if (verdict.Closed is { } closed)
                return $"'{closed.What}' leads to keys, saved sign-ins, browser data or Yardcat's own data, or hides what it does. No command may do that, and it cannot be approved. Do not look for another way there.";
            // Files the user attached or named may be read by a command, never changed by one.
            if (verdict.Findings.Select(f => f.Path ?? f.What).FirstOrDefault(scope.AllowsRead) is { } given)
                return $"'{given}' was given to you to read, not change. Read it with read_file, and write results inside '{scope.RootPath}'.";
            return null;
        }

        internal static string DescribeOffence(CommandScopeVerdict verdict, string root)
        {
            ScopeFinding first = verdict.Findings[0];
            return DescribeOffence(first.Reach == ScopeReach.Unclear ? first.What + WindowsCommandScope.Unclear : first.What, root);
        }

        /// <summary>Tells the model why a command was refused, and what to do instead.</summary>
        internal static string DescribeOffence(string? offending, string root)
        {
            if (WindowsCommandScope.IsUnclear(offending))
                return $"'{offending![..^WindowsCommandScope.Unclear.Length]}' cannot be checked before it runs, so it might reach outside '{root}'. "
                    + (OperatingSystem.IsWindows() ? "Use plain Windows PowerShell with paths written out inside that folder, or the file tools." : "Use a plainer command with paths written out inside that folder, or the file tools.");
            return $"command references '{offending}', which is outside '{root}'.";
        }
    }
}
