using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Malx_AI.Agent
{
    /// <summary>
    /// Messages the user sends while a run is working, delivered to the agent at its next step.
    /// </summary>
    /// <remarks>
    /// Correcting a running agent used to mean pressing Stop and sending again. On a Hybrid Local
    /// server that is the worst possible move: the server keeps generating the abandoned reply
    /// after the connection closes, so the new run sat behind it on "Starting..." for minutes.
    /// Like a terminal agent, the message now joins the conversation between steps instead.
    /// </remarks>
    public sealed class AgentUserMessageInbox
    {
        private readonly ConcurrentQueue<string> _pending = new();

        /// <summary>
        /// Raised (on the posting thread) when a message arrives, so a model turn that has not
        /// started a tool call yet can be paused and asked again with the message included.
        /// </summary>
        public event Action? MessagePosted;

        public void Post(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;
            _pending.Enqueue(message.Trim());
            try { MessagePosted?.Invoke(); }
            catch { /* a listener failure must not lose the message */ }
        }

        public bool HasPending => !_pending.IsEmpty;

        /// <summary>Takes every waiting message, oldest first.</summary>
        public IReadOnlyList<string> TakeAll()
        {
            var messages = new List<string>();
            while (_pending.TryDequeue(out string? message))
                messages.Add(message);
            return messages;
        }

        /// <summary>
        /// How a user's mid-run message is put to the model: as the user's own words at a step
        /// boundary (never inside a tool result, which models rightly treat as untrusted), with
        /// the original task restated so the message adds to it instead of replacing it. This is
        /// how Codex (steer input queue) and Claude Code (queued message) deliver it.
        /// </summary>
        internal static string FormatForModel(IReadOnlyList<string> messages, string? originalTask = null)
        {
            string quoted = messages.Count == 1
                ? $"\"{messages[0]}\""
                : string.Join("\n", messages.Select(message => $"- \"{message}\""));
            string task = string.IsNullOrWhiteSpace(originalTask)
                ? string.Empty
                : "\nYour original task is still: \"" + Clip(originalTask.Trim(), 600) + "\"";
            return "The user sent a new message while you were working:\n"
                + quoted + "\n"
                + "It takes priority over earlier instructions where they conflict. If it is a question, answer it briefly in your next "
                + "message and keep working. Otherwise adjust what you are doing to match it (for example, move or redo work in the place "
                + "they now ask for), then carry on until the whole task is done. Do not drop the original task unless the user says to stop it."
                + task;
        }

        private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "…";
    }

    /// <summary>
    /// Keeps a copy of every file that existed before the agent changed it, once per task.
    /// </summary>
    /// <remarks>
    /// A "make me an animation on F:" run wrote its index.html, style.css and README.md over an
    /// unrelated project that happened to be on that drive. The prompt now says to build new
    /// work in a new folder, but a prompt is a request, not a guarantee; this makes an overwrite
    /// recoverable no matter what the model decides.
    /// </remarks>
    public sealed class AgentFileBackup
    {
        private const long MaxBackupBytes = 200L * 1024 * 1024;

        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<AgentBackedUpFile> _saved = new();
        private readonly object _gate = new();

        public AgentFileBackup(string root)
        {
            Root = root ?? throw new ArgumentNullException(nameof(root));
        }

        /// <summary>The folder this task's copies go into.</summary>
        public string Root { get; }

        /// <summary>The current run's undo record, when one is being kept.</summary>
        public AgentRunJournal? Journal { get; set; }

        public IReadOnlyList<AgentBackedUpFile> Saved
        {
            get
            {
                lock (_gate)
                    return _saved.ToList();
            }
        }

        /// <summary>
        /// Call before changing <paramref name="path"/>. The first change in a task decides: a file
        /// that already existed is copied, a file the agent is creating is not, and later changes
        /// to either are the agent's own work. Returns the copy's path when one was made.
        /// </summary>
        public string? BeforeChange(string path, AgentScope? scope = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            // The run's undo record keeps its own "first change in this run" state, separate from
            // the task-wide safety copy below.
            Journal?.BeforeChange(path, scope);

            lock (_gate)
            {
                if (!_seen.Add(path))
                    return null;
            }

            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxBackupBytes)
                    return null;

                string copy = Path.Combine(Root, RelativeLocationFor(path));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                if (scope != null && ConfinedFiles.Needed(scope))
                    File.WriteAllBytes(copy, ConfinedFiles.ReadAllBytes(scope, path));
                else
                    File.Copy(path, copy, overwrite: true);
                lock (_gate)
                    _saved.Add(new AgentBackedUpFile(path, copy));
                return copy;
            }
            catch
            {
                // A copy that cannot be made must not block the change the user asked for.
                return null;
            }
        }

        /// <summary>F:\site\index.html becomes F\site\index.html under the backup root.</summary>
        internal static string RelativeLocationFor(string path)
        {
            string full = Path.GetFullPath(path);
            string withoutColon = full.Replace(":", string.Empty, StringComparison.Ordinal);
            return withoutColon.TrimStart('\\', '/');
        }

        /// <summary>Removes backup folders older than <paramref name="maxAge"/>; never throws.</summary>
        public static void PruneOld(string backupsFolder, TimeSpan maxAge)
        {
            try
            {
                if (!Directory.Exists(backupsFolder))
                    return;

                DateTime cutoff = DateTime.UtcNow - maxAge;
                foreach (string folder in Directory.EnumerateDirectories(backupsFolder))
                {
                    if (Directory.GetCreationTimeUtc(folder) < cutoff)
                    {
                        try { Directory.Delete(folder, recursive: true); }
                        catch { /* in use or locked: try again next time */ }
                    }
                }
            }
            catch
            {
                // Housekeeping only.
            }
        }
    }

    public sealed record AgentBackedUpFile(string OriginalPath, string CopyPath);

    /// <summary>
    /// What one agent run did to files, so the run can be undone: each file's content before the
    /// run first changed it, or the fact that the run created it.
    /// </summary>
    /// <remarks>
    /// Undo never destroys anything. A restored file's run-time version and a removed new file
    /// are both moved into <c>undone\</c> under <see cref="Root"/>, so undoing an undo is a copy
    /// away. A file that changed again after the run (the user edited it) is left alone and
    /// reported, rather than silently losing that edit. What commands change in the project is found by
    /// <see cref="AgentCommandChanges"/>; what that cannot cover is in <see cref="Notes"/>.
    /// </remarks>
    public sealed class AgentRunJournal
    {
        private const long MaxCopyBytes = 200L * 1024 * 1024;
        /// <summary>A command can make thousands of files. Undo covers all of them; the list on the answer stays readable.</summary>
        private const int MaxListed = 300;

        private readonly Dictionary<string, Entry> _entries = new(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _order = new();
        private readonly List<string> _createdFolders = new();
        private readonly List<string> _deletedFolders = new();
        private readonly List<string> _notes = new();
        private readonly object _gate = new();
        private int _noticed;

        private sealed class Entry
        {
            public required string Path { get; init; }
            public bool ExistedBefore { get; init; }
            public string? CopyPath { get; init; }
            public bool TooLargeToCopy { get; init; }
            public DateTime? SealedWriteTimeUtc { get; set; }
            public long? SealedLength { get; set; }
            public string? SealedHash { get; set; }
            /// <summary>Linux and macOS: the resolved project folder that undo must stay in.</summary>
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string? Root { get; set; }
            /// <summary>Windows: the project folder the file was in. A command can put a link in its place later.</summary>
            public string? Project { get; set; }
            /// <summary>When it was noticed, for a background command's change that is added later. Not saved.</summary>
            public int Order { get; set; }
        }

        /// <summary>A change a command made, with the copy from before it.</summary>
        internal sealed class CommandChange
        {
            public required string Path { get; init; }
            internal required object Entry { get; init; }
            /// <summary>Counts up with every change that is noticed.</summary>
            internal int Order { get; init; }
        }

        private const string ManifestName = "journal.json";
        private const long MaxHashBytes = 64L * 1024 * 1024;

        private sealed record ManifestEntry(string Path, bool ExistedBefore, string? CopyPath, bool TooLargeToCopy,
            DateTime? SealedWriteTimeUtc, long? SealedLength, string? SealedHash,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Root = null,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Project = null);

        private sealed record Manifest(List<ManifestEntry> Entries, List<string> CreatedFolders, bool IsUndone, bool Sealed,
            List<string>? DeletedFolders = null, List<string>? Notes = null);

        /// <summary>True once <see cref="Seal"/> ran: the run is over and its record is on disk.</summary>
        public bool IsSealed { get; private set; }

        /// <summary>
        /// A sealed journal read back from disk, so checkpoints survive a restart. Null when the
        /// folder or its record is gone (backups are pruned after two weeks) or unreadable.
        /// </summary>
        public static AgentRunJournal? Load(string root)
        {
            try
            {
                string path = System.IO.Path.Combine(root, ManifestName);
                if (!File.Exists(path))
                    return null;
                Manifest? manifest = System.Text.Json.JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path));
                if (manifest == null)
                    return null;
                var journal = new AgentRunJournal(root) { IsUndone = manifest.IsUndone, IsSealed = manifest.Sealed };
                foreach (ManifestEntry e in manifest.Entries ?? [])
                {
                    string same = Same(e.Path);
                    if (journal._entries.TryAdd(same, new Entry
                        {
                            Path = e.Path, ExistedBefore = e.ExistedBefore, CopyPath = e.CopyPath, TooLargeToCopy = e.TooLargeToCopy,
                            SealedWriteTimeUtc = e.SealedWriteTimeUtc, SealedLength = e.SealedLength, SealedHash = e.SealedHash, Root = e.Root, Project = e.Project
                        }))
                        journal._order.Add(same);
                }
                journal._createdFolders.AddRange(manifest.CreatedFolders ?? []);
                journal._deletedFolders.AddRange(manifest.DeletedFolders ?? []);
                journal._notes.AddRange(manifest.Notes ?? []);
                return journal;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Writes the record and flushes it to disk, so a crash cannot leave a half-written one.</summary>
        private void SaveManifest()
        {
            try
            {
                Manifest manifest;
                lock (_gate)
                {
                    manifest = new Manifest(
                        _order.Select(p => _entries[p]).Select(e => new ManifestEntry(e.Path, e.ExistedBefore, e.CopyPath, e.TooLargeToCopy,
                            e.SealedWriteTimeUtc, e.SealedLength, e.SealedHash, e.Root, e.Project)).ToList(),
                        _createdFolders.ToList(), IsUndone, IsSealed, _deletedFolders.ToList(), _notes.ToList());
                }
                Directory.CreateDirectory(Root);
                string target = System.IO.Path.Combine(Root, ManifestName);
                string temp = target + ".tmp";
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    System.Text.Json.JsonSerializer.Serialize(stream, manifest);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temp, target, overwrite: true);
            }
            catch
            {
                // Without the record the run can still be undone this session, just not after a restart.
            }
        }

        internal static string? HashFile(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > MaxHashBytes)
                    return null;
                using var stream = File.OpenRead(path);
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Copies with a flush to disk: a power cut after a checkpoint must not leave a zero-filled copy.</summary>
        private static void CopyDurably(string source, string target, AgentScope? from = null, AgentScope? into = null)
        {
            using (var input = from != null ? ConfinedFiles.Read(from, source)
                : new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = into != null ? ConfinedFiles.Write(into, target)
                : new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
                // Through the open file: the path may mean something else by now.
                try { File.SetLastWriteTimeUtc(output.SafeFileHandle, File.GetLastWriteTimeUtc(input.SafeFileHandle)); }
                catch { /* the timestamp is a hint; the hash decides */ }
                // A script must still be executable after its copy is put back.
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(output.SafeFileHandle, File.GetUnixFileMode(input.SafeFileHandle) & (UnixFileMode)0x1FF);
            }
        }

        public AgentRunJournal(string root)
        {
            Root = root ?? throw new ArgumentNullException(nameof(root));
        }

        public string Root { get; }

        public bool IsUndone { get; private set; }

        /// <summary>
        /// True when the two runs wrote any of the same files. An earlier run whose files a later
        /// run also changed cannot be undone on its own: putting them back would throw away the
        /// later run's work too.
        /// </summary>
        public static bool TouchedSameFiles(AgentRunJournal earlier, AgentRunJournal later)
        {
            var laterFiles = new HashSet<string>(later.Keys(), StringComparer.OrdinalIgnoreCase);
            return earlier.Keys().Any(laterFiles.Contains);
        }

        /// <summary>Files this run changed or created, in the order it first touched them.</summary>
        public IReadOnlyList<string> ChangedFiles
        {
            get
            {
                lock (_gate)
                    return _order.Select(path => _entries[path].Path).ToList();
            }
        }

        private List<string> Keys()
        {
            lock (_gate)
                return _order.ToList();
        }

        public int CreatedCount
        {
            get
            {
                lock (_gate)
                    return _entries.Values.Count(e => !e.ExistedBefore);
            }
        }

        /// <summary>What this run changed that Undo cannot put back, in words for the user.</summary>
        public IReadOnlyList<string> Notes
        {
            get
            {
                lock (_gate)
                    return _notes.ToList();
            }
        }

        internal void Note(string note)
        {
            lock (_gate)
            {
                if (!IsSealed && !_notes.Contains(note))
                    _notes.Add(note);
            }
        }

        /// <summary>Call before a command starts, not on the UI thread; end what it returns when the command is over.</summary>
        internal AgentCommandChanges.Window WatchCommand(AgentScope scope, bool background = false, bool leavesProject = false) =>
            AgentCommandChanges.Begin(this, scope, background, leavesProject);

        internal bool Has(string path)
        {
            lock (_gate)
                return IsSealed || _entries.ContainsKey(Same(path));
        }

        /// <param name="pending">A background command's: kept apart from the copy that a file tool may make of the same file meanwhile.</param>
        /// <summary>Takes over the copy from before a command's change. It counts only once <see cref="Add"/> is called.</summary>
        internal CommandChange Keep(string path, bool existed, string? copy, AgentScope scope, bool pending = false)
        {
            int order = System.Threading.Interlocked.Increment(ref _noticed);
            string? kept = null;
            if (copy != null)
            {
                try
                {
                    kept = System.IO.Path.Combine(Root, pending ? System.IO.Path.Combine("before-background", order.ToString()) : "before", AgentFileBackup.RelativeLocationFor(path));
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(kept)!);
                    // No flush for each: a command can change thousands of files.
                    File.Copy(copy, kept, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    kept = null;
                }
            }
            return new CommandChange
            {
                Path = path,
                Order = order,
                Entry = new Entry
                {
                    Order = order, Path = path, ExistedBefore = existed, CopyPath = kept, TooLargeToCopy = existed && kept == null,
                    Root = ConfinedFiles.Needed(scope) ? AgentScope.RealPath(scope.RootPath) : null, Project = ProjectOf(scope, path)
                }
            };
        }

        /// <summary>The change that was noticed first counts: its copy is what the file was before the run.</summary>
        internal void Add(CommandChange change)
        {
            lock (_gate)
            {
                string same = Same(change.Path);
                if (!IsSealed && _entries.TryAdd(same, (Entry)change.Entry))
                    _order.Add(same);
                else if (!IsSealed && change.Order < _entries[same].Order)
                    _entries[same] = (Entry)change.Entry;
            }
        }

        /// <summary>One name for a file. Linux and macOS: a project opened through a link gives its files two, and macOS' /tmp and /var are links.</summary>
        private static string Same(string path)
        {
            if (OperatingSystem.IsWindows())
                return path;
            // Only its folders are followed: a file that is a link itself is another file than the one it leads to.
            try { return System.IO.Path.GetDirectoryName(path) is { } folder ? System.IO.Path.Combine(AgentScope.RealPath(folder), System.IO.Path.GetFileName(path)) : path; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return path; }
        }

        internal void AddFolders(IEnumerable<string> created, IEnumerable<string> deleted)
        {
            lock (_gate)
            {
                if (IsSealed)
                    return;
                _createdFolders.AddRange(created.Except(_createdFolders, StringComparer.OrdinalIgnoreCase).ToList());
                // One the run made itself does not come back.
                _deletedFolders.AddRange(deleted.Except(_deletedFolders, StringComparer.OrdinalIgnoreCase)
                    .Where(folder => !_createdFolders.Any(made => folder.Equals(made, StringComparison.OrdinalIgnoreCase)
                        || folder.StartsWith(made + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList());
            }
        }

        private static string? ProjectOf(AgentScope? scope, string path) =>
            OperatingSystem.IsWindows() && scope is { EntireComputer: false, RootPath: { Length: > 0 } root }
                && path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root)) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? root : null;

        /// <summary>A file and the project folder with the links resolved, when the file was named by another way than the project.</summary>
        private static (string Path, string? Root) InProject(string path, string? root) =>
            OperatingSystem.IsWindows() || root == null || path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(root) + "/", StringComparison.Ordinal)
                ? (path, root) : (Same(path), AgentScope.RealPath(root));

        /// <summary>Captures observed run changes while its before-copies still exist.</summary>
        public IReadOnlyList<WorkplaceFileChange> CaptureFileChanges(string? projectRoot = null)
        {
            List<Entry> entries;
            lock (_gate) entries = _order.Select(path => _entries[path]).ToList();
            return entries.Take(MaxListed).Select(entry =>
                {
                    var (path, root) = InProject(entry.Path, projectRoot);
                    return WorkplaceFileChange.FromFiles(path, entry.CopyPath, entry.ExistedBefore, root);
                })
                .OfType<WorkplaceFileChange>().ToArray();
        }

        /// <summary>Call before the run changes <paramref name="path"/>; only the first call per file counts.</summary>
        public void BeforeChange(string path, AgentScope? scope = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            string? root = scope != null && ConfinedFiles.Needed(scope) ? AgentScope.RealPath(scope.RootPath) : null;

            string full;
            try
            {
                full = System.IO.Path.GetFullPath(path);
            }
            catch
            {
                return;
            }

            string same = Same(full);
            AgentCommandChanges.BeforeFileTool(same);
            lock (_gate)
            {
                if (_entries.ContainsKey(same))
                    return;
            }

            Entry entry;
            try
            {
                var info = new FileInfo(full);
                if (!info.Exists)
                {
                    entry = new Entry { Path = full, ExistedBefore = false };
                    RecordFoldersAboutToBeCreated(info.DirectoryName);
                }
                else if (info.Length > MaxCopyBytes)
                {
                    entry = new Entry { Path = full, ExistedBefore = true, TooLargeToCopy = true };
                }
                else
                {
                    string copy = System.IO.Path.Combine(Root, "before", AgentFileBackup.RelativeLocationFor(full));
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(copy)!);
                    CopyDurably(full, copy, from: root == null ? null : scope);
                    entry = new Entry { Path = full, ExistedBefore = true, CopyPath = copy };
                }
            }
            catch
            {
                // Without a copy the file can't be put back; record it so undo says so.
                entry = new Entry { Path = full, ExistedBefore = true, TooLargeToCopy = true };
            }

            entry.Root = root;
            entry.Project = ProjectOf(scope, full);
            entry.Order = System.Threading.Interlocked.Increment(ref _noticed);
            lock (_gate)
            {
                if (_entries.TryAdd(same, entry))
                    _order.Add(same);
            }
        }

        /// <summary>
        /// Call when the run ends. Remembers each file's state at that moment, so a later undo can
        /// tell whether something else changed the file since.
        /// </summary>
        public void Seal()
        {
            AgentCommandChanges.EndRun(this);
            lock (_gate)
            {
                foreach (Entry entry in _entries.Values)
                {
                    try
                    {
                        var info = new FileInfo(entry.Path);
                        entry.SealedWriteTimeUtc = info.Exists ? info.LastWriteTimeUtc : null;
                        entry.SealedLength = info.Exists ? info.Length : null;
                        entry.SealedHash = info.Exists ? HashFile(entry.Path) : null;
                    }
                    catch
                    {
                        entry.SealedWriteTimeUtc = null;
                        entry.SealedLength = null;
                    }
                }
                if (_order.Count > MaxListed)
                    _notes.Insert(0, $"The list shows the first {MaxListed} of {_order.Count} changed files. Undo covers all of them.");
                IsSealed = true;
            }
            SaveManifest();
        }

        /// <summary>Puts every file back the way it was before the run. Runs once.</summary>
        public AgentUndoResult Undo()
        {
            var restored = new List<string>();
            var removed = new List<string>();
            var skipped = new List<string>();

            List<Entry> entries;
            lock (_gate)
            {
                if (IsUndone)
                    return new AgentUndoResult(restored, removed, skipped, System.IO.Path.Combine(Root, "undone"));
                IsUndone = true;
                entries = _order.Select(path => _entries[path]).Reverse().ToList();
            }

            foreach (Entry entry in entries)
            {
                try
                {
                    if (entry.Project != null && !AgentScope.Folder(entry.Project).Allows(entry.Path))
                    {
                        skipped.Add($"{entry.Path} (a link there now leads out of the project)");
                        continue;
                    }

                    if (ChangedSinceSeal(entry))
                    {
                        skipped.Add($"{entry.Path} (changed after the run, left as it is)");
                        continue;
                    }

                    if (entry.ExistedBefore)
                    {
                        if (entry.CopyPath == null || !File.Exists(entry.CopyPath))
                        {
                            skipped.Add($"{entry.Path} (no saved copy: the file was too large or couldn't be copied)");
                            continue;
                        }

                        MoveAside(entry);
                        AgentScope? into = entry.Root == null ? null : AgentScope.Folder(entry.Root);
                        if (into == null)
                            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(entry.Path)!);
                        CopyDurably(entry.CopyPath, entry.Path, into: into);
                        restored.Add(entry.Path);
                    }
                    else if (File.Exists(entry.Path))
                    {
                        MoveAside(entry);
                        removed.Add(entry.Path);
                    }
                }
                catch (Exception ex)
                {
                    skipped.Add($"{entry.Path} ({ex.Message})");
                }
            }

            string? confined = entries.FirstOrDefault(e => e.Root != null)?.Root, project = entries.FirstOrDefault(e => e.Project != null)?.Project;
            RemoveCreatedFoldersIfEmpty(confined);
            foreach (string folder in _deletedFolders)
            {
                try
                {
                    if (confined != null)
                        ConfinedFiles.CreateDirectory(AgentScope.Folder(confined), folder);
                    else if (project != null && AgentScope.Folder(project).Allows(folder))
                        Directory.CreateDirectory(folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Its files are back or reported; an empty folder is not worth a message.
                }
            }
            SaveManifest();
            return new AgentUndoResult(restored, removed, skipped, System.IO.Path.Combine(Root, "undone"), Notes);
        }

        /// <summary>
        /// Remembers the top-most missing folder above a file the run is creating, so undo can
        /// remove a project folder the run made, but only once nothing is left in it.
        /// </summary>
        private void RecordFoldersAboutToBeCreated(string? folder)
        {
            string? topMissing = null;
            for (string? current = folder; !string.IsNullOrEmpty(current) && !Directory.Exists(current);
                 current = System.IO.Path.GetDirectoryName(current))
            {
                topMissing = current;
            }

            if (topMissing == null)
                return;

            lock (_gate)
            {
                if (!_createdFolders.Contains(topMissing, StringComparer.OrdinalIgnoreCase))
                    _createdFolders.Add(topMissing);
            }
        }

        private void RemoveCreatedFoldersIfEmpty(string? root)
        {
            List<string> folders;
            lock (_gate)
                folders = _createdFolders.ToList();

            foreach (string folder in folders)
            {
                try
                {
                    if (root != null)
                        ConfinedFiles.RemoveEmptyFolders(AgentScope.Folder(root), folder);
                    else if (Directory.Exists(folder)
                        && !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any())
                    {
                        Directory.Delete(folder, recursive: true);
                    }
                }
                catch
                {
                    // An empty folder left behind is harmless.
                }
            }
        }

        private static bool ChangedSinceSeal(Entry entry)
        {
            var info = new FileInfo(entry.Path);
            if (entry.SealedWriteTimeUtc == null)
                return info.Exists;
            if (!info.Exists || info.Length != entry.SealedLength)
                return true;
            // The content decides. A later run that was undone first puts the same bytes back with a new time (rewinding
            // several runs undoes them newest first), and a copy that keeps the times brings other bytes with the same one.
            if (entry.SealedHash == null)
                return info.LastWriteTimeUtc != entry.SealedWriteTimeUtc;
            return !string.Equals(HashFile(entry.Path), entry.SealedHash, StringComparison.Ordinal);
        }

        /// <summary>Moves the run's version of a file into <c>undone\</c> instead of deleting it.</summary>
        private void MoveAside(Entry entry)
        {
            string path = entry.Path;
            if (!File.Exists(path))
                return;

            string target = System.IO.Path.Combine(Root, "undone", AgentFileBackup.RelativeLocationFor(path));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            if (File.Exists(target))
                File.Delete(target);
            if (entry.Root == null)
                File.Move(path, target);
            else
            {
                AgentScope scope = AgentScope.Folder(entry.Root);
                File.WriteAllBytes(target, ConfinedFiles.ReadAllBytes(scope, path));
                ConfinedFiles.Delete(scope, path);
            }
        }
    }

    public sealed record AgentUndoResult(
        IReadOnlyList<string> Restored,
        IReadOnlyList<string> Removed,
        IReadOnlyList<string> Skipped,
        string UndoneFolder,
        IReadOnlyList<string>? NotCovered = null);
}
