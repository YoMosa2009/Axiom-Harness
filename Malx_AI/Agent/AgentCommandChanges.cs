using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Malx_AI.Agent
{
    /// <summary>
    /// What commands do to the files of a project, for Undo and Rewind. A command does not say what it is going to
    /// change, so a copy of the project's own files is kept, brought up to date before each command, and compared with
    /// the folder afterwards. What changed outside a command (the user's own edits) is not counted as the agent's.
    /// </summary>
    /// <remarks>
    /// Left out, and said so when a command touches them: Git's own folder, downloaded packages and build output, and
    /// everything outside the project. Links are never followed.
    /// </remarks>
    internal sealed class AgentCommandChanges
    {
        internal const int MaxFiles = 30_000;
        internal const long MaxFileBytes = 50L * 1024 * 1024;
        internal const long MaxTotalBytes = 300L * 1024 * 1024;

        internal const string NoProject = "What commands changed can't be undone: the agent worked without a project folder.";
        internal const string TooLarge = "What commands changed can't be undone: this folder has too many files to keep copies of.";
        internal const string BecameTooLarge = "A command made more files than Yardcat can keep track of. Undo puts back the files it changed or deleted; the new ones stay.";
        internal const string GitChanged = "Commits, branches and other changes a command made in Git stay.";
        internal const string StillRunning = "A background command was still running when the agent finished. What it changes later can't be undone.";

        /// <summary>For tests: a smaller number than <see cref="MaxFiles"/>.</summary>
        internal static readonly System.Threading.AsyncLocal<int?> Limit = new();

        private static readonly StringComparer Paths = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".hg", ".svn", "node_modules", "__pycache__", ".venv", ".gradle", ".vs", ".next", ".nuxt", ".tox", ".pytest_cache", ".mypy_cache", ".turbo", ".parcel-cache"
        };
        private static readonly Dictionary<string, AgentCommandChanges> Known = new(Paths);

        /// <summary>A command, or several at once, whose changes belong to one run.</summary>
        internal sealed class Window : IAsyncDisposable
        {
            private readonly AgentCommandChanges? _changes;
            internal AgentRunJournal Journal { get; }
            internal bool Background { get; }
            internal List<AgentRunJournal.CommandChange> Pending { get; } = [];

            internal Window(AgentCommandChanges? changes, AgentRunJournal journal, bool background) => (_changes, Journal, Background) = (changes, journal, background);

            /// <param name="itself">The command came to its end. One that was stopped (a server, a watcher) ran while the user could work on.</param>
            public Task EndAsync(bool itself) => _changes == null ? Task.CompletedTask : Task.Run(() => _changes.End(this, itself));

            public ValueTask DisposeAsync() => new(EndAsync(itself: true));

            internal void EndNow(bool itself) => _changes?.End(this, itself);
        }

        private readonly record struct Seen(long Size, long Written, bool HasCopy);

        private readonly object _gate = new();
        private readonly string _root, _copies, _shown; // _shown: the folder as the user opened it, perhaps through a link.
        private readonly AgentScope _scope;
        private readonly List<Window> _open = [];
        private Dictionary<string, Seen> _files = new(Paths);
        private HashSet<string> _folders = new(Paths), _skipped = new(Paths);
        private string _git = string.Empty;
        private long _copied;
        private bool _ready;
        private int _users; // Commands that watch or are about to. Changed under Known.

        private AgentCommandChanges(string root, string copies, AgentScope scope) =>
            (_root, _copies, _scope, _shown) = (root, copies, scope, OperatingSystem.IsWindows() ? root : Path.GetFullPath(scope.RootPath));

        /// <summary>Call before a command starts; end what it returns when the command is over.</summary>
        internal static Window Begin(AgentRunJournal journal, AgentScope scope, bool background, bool leavesProject)
        {
            if (leavesProject)
                journal.Note("What a command changed outside the project, with your permission, can't be undone.");
            if (scope.EntireComputer || string.IsNullOrWhiteSpace(scope.RootPath) || !Directory.Exists(scope.RootPath))
            {
                journal.Note(NoProject);
                return new Window(null, journal, background);
            }
            string root = OperatingSystem.IsWindows() ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(scope.RootPath)) : AgentScope.RealPath(scope.RootPath);
            AgentCommandChanges changes;
            lock (Known)
            {
                // <AgentBackups>\<task>\runs\<run> is where a run keeps its record.
                string all = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(journal.Root))) ?? journal.Root, "latest");
                string copies = Path.Combine(all, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16]);
                if (!Known.TryGetValue(copies, out changes!))
                {
                    // One project at a time is enough, and nothing is kept from before the app started.
                    foreach (var (folder, old) in Known.Where(pair => pair.Key.StartsWith(all, StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        if (old._users == 0)
                            Known.Remove(folder);
                    }
                    if (Directory.Exists(all))
                        foreach (string folder in Directory.EnumerateDirectories(all).Where(folder => !Known.ContainsKey(folder)))
                            TryDelete(folder);
                    Known[copies] = changes = new AgentCommandChanges(root, copies, scope);
                }
                changes._users++;
            }
            // The first look copies the project, so nothing else may wait for it.
            bool watching = false;
            try
            {
                var window = new Window(changes, journal, background);
                lock (changes._gate)
                {
                    if (!changes.Sync())
                    {
                        journal.Note(TooLarge);
                        return new Window(null, journal, background);
                    }
                    changes._open.Add(window);
                }
                watching = true;
                return window;
            }
            finally
            {
                if (!watching)
                    changes.Leave();
            }
        }

        private void Leave()
        {
            lock (Known)
                _users--;
        }

        /// <summary>A file tool is about to change this file: what a running background command did to it before comes first.</summary>
        internal static void BeforeFileTool(string path)
        {
            List<AgentCommandChanges> all;
            lock (Known)
                all = Known.Values.ToList();
            foreach (AgentCommandChanges changes in all)
                lock (changes._gate)
                    if (changes._open.Count > 0 && Under(changes._root, path))
                        changes.Sync();
        }

        /// <summary>The run is over: nothing that still runs can add to its record.</summary>
        internal static void EndRun(AgentRunJournal journal)
        {
            List<AgentCommandChanges> all;
            lock (Known)
                all = Known.Values.ToList();
            foreach (AgentCommandChanges changes in all)
            {
                List<Window> mine;
                lock (changes._gate)
                    mine = changes._open.Where(window => ReferenceEquals(window.Journal, journal)).ToList();
                foreach (Window window in mine)
                {
                    journal.Note(StillRunning);
                    window.EndNow(itself: false);
                }
            }
        }

        private void End(Window window, bool itself)
        {
            lock (_gate)
            {
                if (!_open.Contains(window))
                    return;
                bool complete, wasReady = _ready;
                try
                {
                    complete = Sync();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    (complete, _ready) = (false, false);
                }
                _open.Remove(window);
                Leave();
                if (!complete && !wasReady)
                    window.Journal.Note(TooLarge);
                if (window.Pending.Count == 0)
                    return;
                if (itself)
                    foreach (AgentRunJournal.CommandChange change in window.Pending)
                        window.Journal.Add(change);
                else
                {
                    // The user may have made these while a server ran. Leaving them loses nobody's work.
                    List<string> left = window.Pending.Select(change => change.Path).Where(path => !window.Journal.Has(path)).Distinct(Paths).ToList();
                    if (left.Count > 0)
                        window.Journal.Note($"Changed while a background command ran, and not undone because you may have changed {(left.Count == 1 ? "it" : "them")} yourself: "
                            + string.Join(", ", left.Take(5).Select(path => Path.GetRelativePath(_shown, path).Replace('\\', '/'))) + (left.Count > 5 ? $" and {left.Count - 5} more." : "."));
                }
            }
        }

        /// <summary>Finds what changed since the last look, gives it to the commands that run, and brings the copies up to date.</summary>
        private bool Sync()
        {
            var files = new Dictionary<string, Seen>(Paths);
            var folders = new HashSet<string>(Paths);
            var skipped = new HashSet<string>(Paths);
            if (!Scan(files, folders, skipped))
            {
                // The copies go with the next look, so what the commands did to known files is taken from them now.
                if (_ready && _open.Count > 0)
                {
                    foreach (var (path, before) in _files)
                    {
                        var now = new FileInfo(Full(path));
                        if (!now.Exists || now.Length != before.Size || now.LastWriteTimeUtc.Ticks != before.Written)
                            Give(path, existed: true, before.HasCopy ? CopyOf(path) : null);
                    }
                    foreach (Window window in _open)
                        window.Journal.Note(BecameTooLarge);
                }
                _ready = false;
                return false;
            }
            string git = GitState();
            if (!_ready || !Directory.Exists(_copies))
            {
                TryDelete(_copies);
                Directory.CreateDirectory(_copies);
                (_files, _copied, _ready) = (new Dictionary<string, Seen>(Paths), 0, true);
            }
            else if (_open.Count > 0)
            {
                foreach (var (path, before) in _files)
                {
                    if (files.TryGetValue(path, out Seen now) && now.Size == before.Size && now.Written == before.Written)
                        continue;
                    Give(path, existed: true, before.HasCopy ? CopyOf(path) : null);
                }
                // What lay beside build output that a command cleaned away was there before, although it was not looked at.
                List<string> shown = _skipped.Where(folder => !skipped.Contains(folder) && Directory.Exists(Full(folder))).ToList();
                bool WasThere(string path) => shown.Any(folder => Paths.Equals(folder, path) || Under(folder, path));
                foreach (string path in files.Keys.Where(path => !_files.ContainsKey(path) && !WasThere(path)))
                    Give(path, existed: false, null);
                List<string> made = folders.Where(folder => !_folders.Contains(folder) && !WasThere(folder)).ToList(), gone = _folders.Where(folder => !folders.Contains(folder)).ToList();
                foreach (AgentRunJournal journal in _open.Where(window => !window.Background).Select(window => window.Journal).Distinct())
                {
                    journal.AddFolders(made.Where(folder => !made.Contains(Path.GetDirectoryName(folder)!, Paths)).Select(Full), gone.Select(Full));
                    foreach (string folder in skipped.Where(folder => !_skipped.Contains(folder) && !folder.EndsWith("__pycache__", StringComparison.OrdinalIgnoreCase)))
                        journal.Note($"{folder.Replace('\\', '/')} was made by a command and stays.");
                    foreach (string folder in _skipped.Where(folder => !Directory.Exists(Full(folder)) && !folder.EndsWith("__pycache__", StringComparison.OrdinalIgnoreCase)))
                        journal.Note($"{folder.Replace('\\', '/')} was deleted by a command. Yardcat keeps no copy of it.");
                    foreach (string folder in shown)
                        journal.Note($"A command cleaned {folder.Replace('\\', '/')}. Yardcat keeps no copy of build output.");
                    if (git != _git)
                        journal.Note(GitChanged);
                }
            }

            long room = Math.Min(MaxTotalBytes, FreeSpace() / 4);
            foreach (string path in _files.Keys.Where(path => !files.ContainsKey(path)).ToList())
                Forget(path);
            foreach (var (path, now) in files.ToList())
            {
                if (_files.TryGetValue(path, out Seen before) && before.Size == now.Size && before.Written == now.Written)
                {
                    files[path] = before;
                    continue;
                }
                Forget(path);
                bool copied = now.HasCopy && now.Size <= MaxFileBytes && _copied + now.Size <= room && Copy(path);
                if (copied)
                    _copied += now.Size;
                files[path] = now with { HasCopy = copied };
            }
            (_files, _folders, _skipped, _git) = (files, folders, skipped, git);
            return true;

            void Forget(string path)
            {
                if (!_files.TryGetValue(path, out Seen old) || !old.HasCopy)
                    return;
                _copied -= old.Size;
                try { File.Delete(CopyOf(path)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        private void Give(string path, bool existed, string? copy)
        {
            // While a normal command runs, a change is most likely its own; only otherwise is it a background command's.
            List<Window> takers = _open.Where(window => !window.Background).ToList();
            bool direct = takers.Count > 0;
            foreach (Window window in (direct ? takers : _open).DistinctBy(window => window.Journal))
            {
                if (window.Journal.Has(Full(path)) || window.Pending.Any(change => Paths.Equals(change.Path, Full(path))))
                    continue;
                AgentRunJournal.CommandChange change = window.Journal.Keep(Full(path), existed, copy, _scope, pending: !direct);
                if (direct)
                    window.Journal.Add(change);
                else
                    window.Pending.Add(change);
            }
        }

        private string Full(string relative) => Path.Combine(_shown, relative);
        private string CopyOf(string relative) => Path.Combine(_copies, relative);

        private bool Copy(string relative)
        {
            try
            {
                string target = CopyOf(relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!ConfinedFiles.Needed(_scope))
                {
                    File.Copy(Full(relative), target, overwrite: true);
                    File.SetAttributes(target, FileAttributes.Normal);
                    return true;
                }
                using FileStream from = ConfinedFiles.Read(_scope, Full(relative));
                using FileStream to = new(target, FileMode.Create, FileAccess.Write);
                from.CopyTo(to);
                File.SetUnixFileMode(to.SafeFileHandle, File.GetUnixFileMode(from.SafeFileHandle) & (UnixFileMode)0x1FF | UnixFileMode.UserRead | UnixFileMode.UserWrite);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Undo says that there is no copy, should a command change it.
                return false;
            }
        }

        private long FreeSpace()
        {
            try { return new DriveInfo(Path.GetFullPath(_copies)).AvailableFreeSpace + _copied; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return MaxTotalBytes; }
        }

        private bool Scan(Dictionary<string, Seen> files, HashSet<string> folders, HashSet<string> skipped)
        {
            const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x400000; // Reading one would download it.
            static bool IsLink(ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0 && entry.ToFileSystemInfo().LinkTarget != null;
            bool Leave(ref FileSystemEntry entry)
            {
                if (IsLink(ref entry))
                    return true;
                string full = entry.ToFullPath(), name = Path.GetFileName(full);
                if (!Skipped.Contains(name) && !IsOutput(full, name))
                    return false;
                skipped.Add(Path.GetRelativePath(_root, full));
                return true;
            }
            var entries = new FileSystemEnumerable<(string Path, bool Folder, Seen File)>(_root,
                (ref FileSystemEntry entry) => (Path.GetRelativePath(_root, entry.ToFullPath()), entry.IsDirectory,
                    entry.IsDirectory ? default : new Seen(entry.Length, entry.LastWriteTimeUtc.UtcTicks, (entry.Attributes & OnlineOnly) == 0)),
                new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory ? !Leave(ref entry) : !IsLink(ref entry),
                ShouldRecursePredicate = (ref FileSystemEntry entry) => !Leave(ref entry)
            };
            foreach (var (path, folder, file) in entries)
            {
                if (folder)
                    folders.Add(path);
                else
                    files[path] = file;
                if (files.Count + folders.Count > (Limit.Value ?? MaxFiles))
                    return false;
            }
            return true;
        }

        // "bin" is also where some projects keep their own scripts, so the name alone does not decide.
        private static bool IsOutput(string folder, string name) => name.ToLowerInvariant() switch
        {
            "bin" => Directory.Exists(Path.Combine(folder, "Debug")) || Directory.Exists(Path.Combine(folder, "Release")),
            "obj" => File.Exists(Path.Combine(folder, "project.assets.json")) || Directory.Exists(Path.Combine(folder, "Debug")) || Directory.Exists(Path.Combine(folder, "Release")),
            "venv" or "env" => File.Exists(Path.Combine(folder, "pyvenv.cfg")),
            "target" => File.Exists(Path.Combine(folder, "CACHEDIR.TAG")) || Directory.Exists(Path.Combine(folder, "classes")),
            _ => false
        };

        // Not the index: "git status" alone rewrites it.
        private string GitState()
        {
            var state = new StringBuilder();
            foreach (string name in (string[])["HEAD", "packed-refs", "config", Path.Combine("logs", "HEAD"), Path.Combine("refs", "stash"), Path.Combine("refs", "heads"), Path.Combine("refs", "tags")])
            {
                string path = Path.Combine(_root, ".git", name);
                if (File.Exists(path))
                    state.Append(new FileInfo(path).Length).Append(':').Append(File.GetLastWriteTimeUtc(path).Ticks);
                else if (Directory.Exists(path))
                    state.Append(Directory.GetLastWriteTimeUtc(path).Ticks);
                state.Append('|');
            }
            return state.ToString();
        }

        private static bool Under(string root, string path) => path.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

        private static void TryDelete(string folder)
        {
            try
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
