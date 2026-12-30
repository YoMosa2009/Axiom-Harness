using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Malx_AI.Agent
{
    /// <summary>
    /// The PowerShell and cmd half of CommandSafetyReviewer: does a command touch anything outside the project folder.
    /// It follows variables, folder changes and nested shells through the command's text. A security boundary, so a
    /// path that cannot be known before the command runs is refused. What a program or script inside the project does
    /// when it runs is not visible here. Nothing is executed; the disk is only asked whether folders and links exist.
    /// </summary>
    internal sealed partial class WindowsCommandScope
    {
        /// <summary>Ends an offending text whose target is unknown rather than known to be outside.</summary>
        internal const string Unclear = " (cannot be checked before it runs)";

        internal static bool IsUnclear(string? offending) => offending != null && offending.EndsWith(Unclear, StringComparison.Ordinal);

        internal sealed class Context
        {
            /// <summary>Paths outside the project that this command may use: installed programs, attached files it only reads.</summary>
            public Func<string, bool> AllowedOutside { get; init; } = _ => false;
            public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;
            /// <summary>The project's own temporary folder, which counts as inside. TEMP and TMP lead there.</summary>
            public string? Temp { get; init; }
            public string Home { get; init; } = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
            public Func<string, bool> FolderExists { get; init; } = Directory.Exists;
            /// <summary>The names of the folders and links in a folder that fit a wildcard.</summary>
            public Func<string, string, IEnumerable<string>> Folders { get; init; } = DefaultFolders;
            /// <summary>Where a link leads, or null for anything that is not a link.</summary>
            public Func<string, string?> LinkTarget { get; init; } = DefaultLinkTarget;
        }

        /// <param name="visited">Every folder the command may stand in at some moment.</param>
        /// <param name="content">Quoted parts of the command that are only text: a commit message, a search pattern, what goes into a file.</param>
        public static CommandScopeVerdict Check(string command, string root, string? workingDirectory, Context context, out IReadOnlyCollection<string> visited, out IReadOnlyCollection<string> content)
        {
            var scope = new WindowsCommandScope(root, context) { _changesEnvironment = ChangesEnvironment.IsMatch(command) };
            scope.Run(command, workingDirectory);
            if (scope._unread)
                scope.ReadAsText(command);
            visited = scope._visited;
            content = scope._content;
            return CommandScopeVerdict.Of(scope._findings, command, scope._roots);
        }

        /// <summary>Text that sets environment variables, or may: then code that runs later finds unknown ones.</summary>
        private static readonly Regex ChangesEnvironment = new(
            @"env:[\w}]*\s*[-+*/]?=|SetEnvironmentVariable|(?:item|content|\b[snrc]i|\bs[cp]|\bcp|\bcopy|\bmv|\bmove|\bdel|\brm|\bmd)\b[^;|]*env:|environment::|\biex\b|Invoke-Expression|ExecutionContext|ScriptBlock",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static IEnumerable<string> DefaultFolders(string folder, string pattern) =>
            !Directory.Exists(folder) || pattern.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ? []
                : new DirectoryInfo(folder).EnumerateFileSystemInfos(pattern)
                    .Where(entry => (entry.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0).Select(entry => entry.Name);

        private static string? DefaultLinkTarget(string path)
        {
            FileSystemInfo entry = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) == 0 || entry.LinkTarget == null)
                return null;
            return (entry.ResolveLinkTarget(returnFinalTarget: true) ?? entry).FullName;
        }

        // ---- values

        // Stand-ins inside a text for something that is known not to hold a separator: any name or number, and a
        // name without its extension (which for the file "...x" is "..").
        private const char AnyName = '\uE000', AnyStem = '\uE001';
        /// <summary>Any text at all. Only ever the end of a web address; as a path it is refused.</summary>
        private const char AnyText = '\uE002';
        private static readonly char[] Placeholders = [AnyName, AnyStem, AnyText];
        private const int MaxTexts = 64, MaxSteps = 20000;

        /// <summary>
        /// What an expression may be. Texts is null when that is unknown. Item: a file or folder object, whose texts are
        /// full paths. System: an object that is certainly not a text (a date, a process, an encoding).
        /// </summary>
        private sealed record Val(IReadOnlyList<string>? Texts, bool Many = false, bool Number = false, bool Item = false, bool System = false, bool Hash = false, string? Program = null)
        {
            public string Key => (Texts == null ? "?" : string.Join('\u0001', Texts.Order(StringComparer.Ordinal))) + $"|{Many}{Number}{Item}{System}{Hash}{Program}";
        }

        private static readonly Val Unknown = new((IReadOnlyList<string>?)null);
        private static readonly Val SystemObject = new(null, System: true);
        private static readonly Val Empty = new([""]);
        private static readonly Val SomeNumber = new([AnyName.ToString()], Number: true);
        private static readonly Val SomeName = new([AnyName.ToString()]);

        private static Val Known(string text) => new([text]);

        private static Val Of(IEnumerable<string> texts, Val like)
        {
            var list = texts.Distinct(StringComparer.Ordinal).Take(MaxTexts + 1).ToList();
            return list.Count > MaxTexts ? Unknown : like with { Texts = list };
        }

        /// <summary>One value or the other.</summary>
        private static Val Either(Val a, Val b)
        {
            if (a.Texts == null || b.Texts == null)
                return a.System && b.System ? SystemObject : Unknown;
            return Of(a.Texts.Concat(b.Texts), new Val(null, a.Many || b.Many, a.Number && b.Number, a.Item && b.Item, false, a.Hash || b.Hash));
        }

        private static Val Join(Val a, Val b)
        {
            if (a.Texts == null || b.Texts == null || a.Many || b.Many || a.Hash || b.Hash)
                return Unknown;
            if ((long)a.Texts.Count * b.Texts.Count > MaxTexts)
                return Unknown;
            // A file object inside a longer text may show as its name or as its full path.
            var tails = b.Item ? b.Texts.Concat(b.Texts.Select(Leaf)) : b.Texts;
            var heads = a.Item ? a.Texts.Concat(a.Texts.Select(Leaf)) : a.Texts;
            return Of(from head in heads from tail in tails where !(b.Item && head.Length > 0 && tail.Contains(':')) select head + tail, new Val(null));
        }

        // ---- state

        private sealed class State
        {
            public Dictionary<string, Val> Variables = new(StringComparer.Ordinal);
            /// <summary>Where the command may be standing; null when that is unknown.</summary>
            public HashSet<string>? Folders = new(StringComparer.OrdinalIgnoreCase);

            public State Copy() => new() { Variables = new(Variables, StringComparer.Ordinal), Folders = Folders == null ? null : new(Folders, StringComparer.OrdinalIgnoreCase) };

            public State Merge(State other)
            {
                var merged = new State { Folders = Folders == null || other.Folders == null ? null : new(Folders.Concat(other.Folders), StringComparer.OrdinalIgnoreCase) };
                foreach (string name in Variables.Keys.Union(other.Variables.Keys))
                    merged.Variables[name] = Variables.TryGetValue(name, out var a) && other.Variables.TryGetValue(name, out var b) ? Either(a, b) : Unknown;
                return merged;
            }

            public string Key => string.Join('\u0002', Variables.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => v.Key + "=" + v.Value.Key))
                + "\u0003" + (Folders == null ? "?" : string.Join('|', Folders.Order(StringComparer.OrdinalIgnoreCase)));
        }

        private readonly Context _context;
        private readonly string _root;
        /// <summary>The project and its temporary folder, each as written and with a link followed.</summary>
        private readonly List<string> _roots = [];
        private State _state = new();
        private readonly HashSet<string> _visited = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _functions = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _volatile = new(StringComparer.Ordinal);
        private readonly List<ScopeFinding> _findings = [];
        /// <summary>The command at hand goes through everything in the folders it is given, or may.</summary>
        private bool _all = true;
        private bool _changesEnvironment, _unread;
        private readonly HashSet<string> _content = new(StringComparer.Ordinal);
        /// <summary>Functions the command defines, by name; null for one that is not followed where it is called.</summary>
        private readonly Dictionary<string, PsFunction?> _bodies = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _called = new(StringComparer.OrdinalIgnoreCase), _calling = new(StringComparer.OrdinalIgnoreCase);
        private int _steps, _nesting, _later;
        /// <summary>For each body that may be left half way: every value and folder it had at any moment, and whether it leaves.</summary>
        private readonly Stack<Moments> _moments = new();

        private sealed class Moments
        {
            public Dictionary<string, Val> Variables = new(StringComparer.Ordinal);
            public HashSet<string>? Folders = new(StringComparer.OrdinalIgnoreCase);
            public bool Leaves;
        }

        private WindowsCommandScope(string root, Context context)
        {
            _context = context;
            _root = Normalize(root) ?? "";
            foreach (string own in new[] { _root, context.Temp == null ? "" : Normalize(context.Temp) ?? "" }.Where(own => own.Length > 0))
            {
                _roots.Add(own);
                try
                {
                    if (Normalize(context.LinkTarget(own) ?? own) is { } real && real != own)
                        _roots.Add(real);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            _state.Folders!.Add(_root);
        }

        private void Refuse(string what, bool unclear = false, string? path = null, bool closed = false)
        {
            what = what.Trim();
            if (what.Length > 200)
                what = what[..200] + "...";
            if (closed || _findings.Count < 40)
                _findings.Add(new ScopeFinding(what, closed ? ScopeReach.Closed : unclear ? ScopeReach.Unclear : ScopeReach.Outside, path));
            else if (_findings.Count == 40)
                _findings.Add(new ScopeFinding("more places than can be listed", ScopeReach.Unclear));
        }

        /// <summary>Notes a full path outside the project. Closed places are recognised also through a link.</summary>
        private void Leave(string full, string shown)
        {
            string real = RealPath(full);
            bool closed = (ClosedPlaces.At(full, _context.Home, _all) ?? ClosedPlaces.At(real, _context.Home, _all)) != null;
            Refuse(closed ? real : shown, path: real, closed: closed);
        }

        private string RealPath(string full)
        {
            for (int hops = 0; hops < 20; hops++)
            {
                string? followed = null;
                for (int at = full.IndexOf('\\', 3 < full.Length ? 3 : 0); at != 0 && followed == null; at = at < 0 ? 0 : full.IndexOf('\\', at + 1))
                {
                    string part = at < 0 ? full : full[..at];
                    if (part.IndexOfAny(['*', '?', .. Placeholders]) >= 0)
                        return full;
                    if (_context.LinkTarget(part) is { } target && Normalize(target) is { } real && !real.Equals(part, StringComparison.OrdinalIgnoreCase))
                        followed = real + full[part.Length..];
                }
                if (followed == null)
                    return full;
                full = Normalize(followed) ?? full;
            }
            return full;
        }

        private void Step()
        {
            if (++_steps > MaxSteps)
                throw new UnreadableCommandException("a command too large to check");
        }

        private void Run(string command, string? workingDirectory)
        {
            if (_root.Length == 0)
            {
                Refuse("the project folder", unclear: true);
                return;
            }
            Guarded(() =>
            {
                if (!string.IsNullOrWhiteSpace(workingDirectory) && Resolve(workingDirectory, _root) is { } start && Inside(start))
                    _state.Folders = new(StringComparer.OrdinalIgnoreCase) { start };
                _visited.UnionWith(_state.Folders!);
                Walk(PowerShellReader.Read(command));
                // A function nobody called here may still be called by a script.
                foreach (PsFunction unused in _bodies.Values.OfType<PsFunction>().Where(f => !_called.Contains(f.Name)).ToList())
                    Later(unused.Body);
            });
        }

        private void Guarded(Action check)
        {
            try
            {
                check();
            }
            catch (UnreadableCommandException ex)
            {
                _unread = true;
                Refuse(ex.Message, unclear: true);
            }
            catch (Exception ex)
            {
                // Anything unforeseen must never pass.
                _unread = true;
                Refuse("the command (" + ex.GetType().Name + ")", unclear: true);
            }
        }

        private static readonly Regex PathInText = new(@"(?<![A-Za-z0-9_])[A-Za-z]:[\\/][^""'`;|><\r\n,)]*", RegexOptions.Compiled);
        private static readonly Regex HomeAsWhole = new(@"(?:(?<![\w\\/])~|\$\{?(?:home|env:userprofile)\b\}?|%userprofile%)(?=[\\/]?(?:[""'\s;|,)*]|\z))", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>A command that could not be followed: every full path in its text counts as gone through.</summary>
        private void ReadAsText(string command)
        {
            _all = true;
            foreach (Match match in PathInText.Matches(command))
            {
                if (Normalize(match.Value.Trim()) is { } full && !_roots.Any(own => Under(full, own)))
                    Leave(full, match.Value);
            }
            if (HomeAsWhole.IsMatch(command))
                Leave(_context.Home, "the home folder");
        }

        /// <summary>Notes a written argument that is only text, wherever it says it points.</summary>
        private void Text(Word word) => Text(word.Node);

        private void Text(PsNode? node)
        {
            if (node is PsText or PsMixed && node.Src.IndexOfAny(['\'', '"']) >= 0)
                _content.Add(node.Src);
        }

        // ---- paths

        private static readonly Regex PathPrefix = new(@"\A(?:[A-Za-z]:(?=\\|\z)|\\\\[^\\?.*][^\\]*\\[^\\]+)", RegexOptions.Compiled);

        /// <summary>An absolute Windows path without "." and "..", or null when it is not one that can be followed.</summary>
        private static string? Normalize(string path)
        {
            path = path.Replace('/', '\\');
            Match prefix = PathPrefix.Match(path);
            if (!prefix.Success || path.IndexOf(':', 2) >= 0 || path.IndexOfAny(['\0', AnyText]) >= 0)
                return null;
            var parts = new List<string>();
            foreach (string raw in path[prefix.Length..].Split('\\'))
            {
                string part = raw == AnyStem.ToString() ? ".." : raw;
                if (part is "" or ".")
                    continue;
                if (part == "..")
                {
                    if (parts.Count > 0)
                        parts.RemoveAt(parts.Count - 1);
                    continue;
                }
                // Windows drops trailing dots and spaces, so ".. " could mean "..".
                string trimmed = part.TrimEnd('.', ' ');
                if (trimmed.Length == 0)
                    return null;
                parts.Add(trimmed);
            }
            return prefix.Value + (parts.Count == 0 ? "" : "\\" + string.Join('\\', parts));
        }

        /// <summary>The full path a text means when standing in a folder, or null when that cannot be said.</summary>
        private string? Resolve(string text, string folder)
        {
            string path = text.Replace('/', '\\');
            if (path == "~" || path.StartsWith(@"~\", StringComparison.Ordinal))
                path = _context.Home + path[1..];
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || (path.Length > 1 && path[1] == ':'))
                return path.Length > 2 || path.Equals(_root, StringComparison.OrdinalIgnoreCase) ? Normalize(path) : null;
            return Normalize(path.StartsWith('\\') ? PathPrefix.Match(folder).Value + path : folder + "\\" + path);
        }

        private static bool Under(string path, string root) =>
            path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

        private bool Inside(string full)
        {
            if (_roots.FirstOrDefault(own => Under(full, own)) is not { } root)
                return false;
            return StaysInside(root, full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries), 0);
        }

        /// <summary>False when a link on the way leads out of the project. A wildcard is followed into every folder it fits.</summary>
        private bool StaysInside(string current, string[] parts, int at)
        {
            for (; at < parts.Length; at++)
            {
                Step();
                string part = parts[at];
                if (part.IndexOfAny(['*', '?', '[', .. Placeholders]) >= 0)
                {
                    // "[ab]" is taken as "anything": too many is safe here.
                    string pattern = Regex.Replace(part, @"\[.*\]", "*").Replace(AnyName, '*').Replace(AnyStem, '*').Replace('[', '?').Replace(']', '?');
                    foreach (string name in _context.Folders(current, pattern))
                    {
                        Step();
                        if (!LinkStays(current + "\\" + name) || at + 1 < parts.Length && !StaysInside(current + "\\" + name, parts, at + 1))
                            return false;
                    }
                    return true;
                }
                current += "\\" + part;
                if (!LinkStays(current))
                    return false;
            }
            return true;
        }

        private bool LinkStays(string path) =>
            _context.LinkTarget(path) is not { } target || Normalize(target) is { } real && _roots.Any(own => Under(real, own));

        private bool CheckPath(string text, bool write, string shown)
        {
            Step();
            text = text.Trim();
            // The null device in its usual spellings.
            if (text.Length == 0 || text.Equals("NUL", StringComparison.OrdinalIgnoreCase))
                return true;
            if (RegistryKey(text) is { } key)
                return CheckKey(key, write, shown);
            int provider = text.IndexOf("::", StringComparison.Ordinal);
            if (provider >= 0)
            {
                if (!text[..provider].EndsWith("FileSystem", StringComparison.OrdinalIgnoreCase))
                {
                    Refuse(shown, unclear: true);
                    return false;
                }
                text = text[(provider + 2)..];
            }
            if (Regex.IsMatch(text, @"\A[\\/]{2}[?.]"))
            {
                Refuse(text + " (a way of writing a path that is not checked)", closed: true);
                return false;
            }
            if (_state.Folders == null && !(text.Length > 2 && text[1] == ':'))
            {
                Refuse(shown, unclear: true);
                return false;
            }
            bool inside = true;
            foreach (string folder in _state.Folders ?? [_root])
            {
                string? full = Resolve(text, folder);
                if (full != null && (Inside(full) || (!write && _context.AllowedOutside(full))))
                    continue;
                inside = false;
                if (full == null)
                    Refuse(shown, unclear: true);
                else
                    Leave(full, shown);
            }
            return inside;
        }

        private static readonly Regex KeyStart = new(
            @"\A(?:(?:Microsoft\.PowerShell\.Core\\)?Registry::\\*)?(?:\\\\[^\\]+\\)?(?<hive>HKEY_LOCAL_MACHINE|HKEY_CURRENT_USER|HKEY_CLASSES_ROOT|HKEY_USERS|HKEY_CURRENT_CONFIG|HKLM|HKCU|HKCR|HKU|HKCC)(?::|(?=[\\/]|\z))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>A registry key as HKLM\... or null when the text is none. Only with a drive or provider, unless said to be one.</summary>
        private static string? RegistryKey(string text, bool certain = false)
        {
            Match start = KeyStart.Match(text);
            if (!start.Success)
                return text.StartsWith("Registry::", StringComparison.OrdinalIgnoreCase) || text.Contains(@"\Registry::", StringComparison.OrdinalIgnoreCase) ? "Registry" : null;
            if (!certain && !text[..start.Length].Contains(':'))
                return null;
            string hive = start.Groups["hive"].Value.ToUpperInvariant() switch
            {
                "HKEY_LOCAL_MACHINE" => "HKLM", "HKEY_CURRENT_USER" => "HKCU", "HKEY_CLASSES_ROOT" => "HKCR", "HKEY_USERS" => "HKU", "HKEY_CURRENT_CONFIG" => "HKCC", var given => given
            };
            var parts = new List<string>();
            foreach (string part in text[start.Length..].Split('\\', '/'))
            {
                if (part == ".." && parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                else if (part is not ("" or "." or ".."))
                    parts.Add(part);
            }
            return string.Join('\\', parts.Prepend(hive)).Replace(@"\WOW6432Node\", @"\", StringComparison.OrdinalIgnoreCase);
        }

        // Which programs and versions are installed. Never a secret.
        private static readonly Regex PublicKeys = new(
            @"\AHKLM\\SOFTWARE\\(?:Microsoft\\(?:Windows NT\\CurrentVersion|NET Framework Setup(?:\\.*)?|\.NETFramework(?:\\.*)?|PowerShell(?:\\.*)?|VisualStudio(?:\\.*)?|Windows\\CurrentVersion\\Uninstall(?:\\.*)?)"
            + @"|dotnet(?:\\.*)?|Python(?:\\.*)?|Node\.js(?:\\.*)?|GitForWindows|JavaSoft(?:\\.*)?)\z", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private bool CheckKey(string key, bool write, string shown)
        {
            if (!write && PublicKeys.IsMatch(key) && !(_all && key.EndsWith("CurrentVersion", StringComparison.OrdinalIgnoreCase)))
                return true;
            // A wildcard may stand for any key.
            int open = key.IndexOfAny(['*', '?', '[', .. Placeholders]);
            bool closed = ClosedPlaces.AtKey(key, _all) != null || open > 0 && ClosedPlaces.AtKey(key[..Math.Max(key.LastIndexOf('\\', open), 0)], all: true) != null || key == "Registry" && _all;
            Refuse(closed ? key : shown, path: "Windows registry: " + key, closed: closed);
            return false;
        }

        /// <summary>A value used as a path by something that reads or changes files.</summary>
        private void Sink(Val value, string shown, bool write = false)
        {
            if (value.Texts == null)
            {
                Refuse(shown, unclear: true);
                return;
            }
            foreach (string text in value.Texts)
                CheckPath(text, write, shown);
        }

        private Val FullPaths(Val value)
        {
            if (value.Texts == null || _state.Folders == null)
                return Unknown;
            var paths = new List<string>();
            foreach (string text in value.Texts)
            {
                foreach (string folder in _state.Folders)
                {
                    if (Resolve(text, folder) is not { } full)
                        return Unknown;
                    paths.Add(full);
                }
            }
            return Of(paths, new Val(null, value.Many, Item: true));
        }

        private static string Leaf(string path)
        {
            string trimmed = path.Replace('/', '\\').TrimEnd('\\');
            return trimmed[(trimmed.LastIndexOf('\\') + 1)..];
        }

        private static Val Map(Val value, Func<string, string> change, bool item = false) =>
            value.Texts == null ? Unknown : Of(value.Texts.Select(change), new Val(null, value.Many, Item: item));

        private static string ParentOf(string path)
        {
            string text = path.Replace('/', '\\').TrimEnd('\\');
            int cut = text.LastIndexOf('\\');
            // "src" has no folder in it: as a text the parent is empty.
            return cut < 0 ? "" : text[..cut].EndsWith("..", StringComparison.Ordinal) || text[(cut + 1)..] is ".." or "." ? text + "\\.." : text[..cut];
        }

        // ---- statements

        /// <summary>
        /// Runs a body that "break", "return" or an error may leave at any point. When it can be left (always for a
        /// "try"), anything it held on the way may be what holds afterwards.
        /// </summary>
        private void Leavable(Action body, bool always = false)
        {
            State before = _state.Copy();
            var moments = new Moments();
            _moments.Push(moments);
            body();
            _moments.Pop();
            if (moments.Leaves || always)
                _state = During(before, moments).Merge(_state);
            if (_moments.TryPeek(out Moments? outer))
            {
                // A "return" or a labelled "break" leaves the outer bodies too.
                outer.Leaves |= moments.Leaves;
                foreach (var (name, value) in moments.Variables)
                    Remember(outer, name, value);
                Remember(outer, moments.Folders);
            }
        }

        private static State During(State before, Moments moments)
        {
            State during = before.Copy();
            foreach (var (name, value) in moments.Variables)
                during.Variables[name] = before.Variables.TryGetValue(name, out Val? old) ? Either(old, value) : value;
            if (moments.Folders == null || during.Folders == null)
                during.Folders = null;
            else
                during.Folders.UnionWith(moments.Folders);
            return during;
        }

        private static void Remember(Moments moments, string name, Val value) =>
            moments.Variables[name] = moments.Variables.TryGetValue(name, out Val? old) ? Either(old, value) : value;

        private static void Remember(Moments moments, HashSet<string>? folders)
        {
            if (folders == null)
                moments.Folders = null;
            else
                moments.Folders?.UnionWith(folders);
        }

        private Val Walk(PsBlock block)
        {
            if (++_nesting > 60)
                throw new UnreadableCommandException("a command nested too deeply");
            Val? output = null;
            foreach (PsStatement statement in block.Statements)
            {
                if (Walk(statement) is { } value)
                    output = output == null ? value : Either(output, value) with { Many = true };
            }
            _nesting--;
            return output ?? Empty;
        }

        /// <summary>Runs a statement in thought. Null when it puts nothing out.</summary>
        private Val? Walk(PsStatement statement)
        {
            Step();
            switch (statement)
            {
                case PsPipeline pipeline:
                    return Walk(pipeline);
                case PsNested nested:
                    return Walk(nested.Body);
                case PsFlow flow:
                {
                    Val? value = flow.Value == null ? null : Walk(flow.Value);
                    if (_moments.TryPeek(out Moments? moments))
                        moments.Leaves = true;
                    return value;
                }
                case PsAssign assign:
                    Assign(assign);
                    return null;

                case PsIf branches:
                {
                    Val? output = null;
                    State? end = null;
                    foreach (var (condition, body) in branches.Branches)
                    {
                        Walk(condition);
                        State before = _state.Copy();
                        output = Add(output, Walk(body));
                        end = end == null ? _state : end.Merge(_state);
                        _state = before;
                    }
                    if (branches.Else != null)
                        output = Add(output, Walk(branches.Else));
                    _state = end!.Merge(_state);
                    return output;
                }

                case PsLoop loop:
                {
                    Val items = loop.Before == null ? Empty : Walk(loop.Before) ?? Empty;
                    Val? output = null;
                    Repeat(() =>
                    {
                        if (loop.Variable != null)
                            Set(loop.Variable, items with { Many = false });
                        if (loop.Condition != null)
                            Walk(loop.Condition);
                        output = Add(output, Walk(loop.Body));
                        if (loop.Step != null)
                            Walk(loop.Step);
                    });
                    return output;
                }

                case PsSwitch choice:
                {
                    Val subject = Walk(choice.Subject) ?? Unknown;
                    Val? output = null;
                    Repeat(() =>
                    {
                        foreach (var (match, body) in choice.Cases)
                        {
                            State before = _state.Copy();
                            Set("_", subject with { Many = false });
                            if (match is PsScript test)
                                Walk(test.Body);
                            else if (match != null)
                                Evaluate(match);
                            output = Add(output, Walk(body));
                            _state = before.Merge(_state);
                        }
                    });
                    return output;
                }

                case PsTry attempt:
                {
                    Val? output = null;
                    Leavable(() => output = Walk(attempt.Body), always: true);
                    foreach (PsBlock handler in attempt.Handlers)
                    {
                        State without = _state.Copy();
                        _state.Variables["_"] = Unknown;
                        output = Add(output, Walk(handler));
                        _state = without.Merge(_state);
                    }
                    return output;
                }

                case PsFunction function:
                    // Followed where it is called. One defined twice, or in other code, is followed with nothing known.
                    if (_later > 0 || _functions.Contains(function.Name))
                    {
                        Later(function.Body);
                        if (_bodies.TryGetValue(function.Name, out PsFunction? earlier) && earlier != null)
                            Later(earlier.Body);
                        _bodies[function.Name] = null;
                    }
                    else
                    {
                        _bodies[function.Name] = function;
                    }
                    _functions.Add(function.Name);
                    return null;
            }
            throw new UnreadableCommandException("a statement that cannot be followed");
        }

        private static Val? Add(Val? a, Val? b) => a == null ? b : b == null ? a : Either(a, b) with { Many = true };

        /// <summary>A body that runs any number of times, also none.</summary>
        private void Repeat(Action body)
        {
            for (int round = 0; ; round++)
            {
                State before = _state.Copy();
                Leavable(body);
                State merged = before.Merge(_state);
                if (merged.Key == before.Key)
                {
                    _state = merged;
                    return;
                }
                if (round >= 3)
                {
                    // It keeps changing: whatever still moves is unknown.
                    foreach (string name in merged.Variables.Keys.ToList())
                    {
                        if (!before.Variables.TryGetValue(name, out var old) || old.Key != merged.Variables[name].Key)
                            merged.Variables[name] = Unknown;
                    }
                    if (before.Folders != null && merged.Folders != null && !merged.Folders.SetEquals(before.Folders))
                        merged.Folders = null;
                }
                if (round > 8)
                    throw new UnreadableCommandException("a loop that cannot be followed");
                _state = merged;
            }
        }

        /// <summary>Code that runs at some later time: from any folder of the project, with any variables.</summary>
        private void Later(PsBlock body)
        {
            State before = _state;
            _state = new State();
            _state.Folders!.Add(_root);
            Moments[] around = [.. _moments];
            _moments.Clear();
            _later++;
            Walk(body);
            _later--;
            foreach (Moments moments in around.Reverse())
                _moments.Push(moments);
            _volatile.UnionWith(_state.Variables.Keys.Where(name => name != "_"));
            _state = before;
        }

        private static readonly HashSet<string> FixedVariables = new(StringComparer.Ordinal) { "pwd", "home", "true", "false", "executioncontext", "psdefaultparametervalues", "pshome", "profile", "ofs" };

        private void Set(string name, Val value)
        {
            if (FixedVariables.Contains(name))
                Refuse("$" + name + " being changed", unclear: true);
            if (name == "null")
                return;
            _state.Variables[name] = value;
            if (_moments.TryPeek(out Moments? moments))
                Remember(moments, name, value);
        }

        private void Assign(PsAssign assign)
        {
            Val value = Walk(assign.Value) ?? Empty;
            var targets = new List<PsNode>();
            void Collect(PsNode node)
            {
                switch (node)
                {
                    case PsList list: list.Items.ForEach(Collect); break;
                    case PsCast cast: Collect(cast.Operand); break;
                    case PsParen { Body: PsPipeline { Elements: [{ Expression: { } inner }] } }: Collect(inner); break;
                    default: targets.Add(node); break;
                }
            }
            Collect(assign.Target);
            foreach (PsNode target in targets)
            {
                if (target is PsVariable variable)
                {
                    Val result = value;
                    if (assign.Target is PsCast cast)
                        result = Cast(cast.Type, value, assign.Src);
                    if (assign.Operator != "=")
                    {
                        Val old = Evaluate(variable);
                        result = assign.Operator != "+=" ? SomeNumber
                            : old.Number && value.Number ? SomeNumber
                            : Either(Either(Join(old, value), old), value) with { Many = old.Many };
                    }
                    else if (targets.Count > 1)
                    {
                        result = value with { Many = false };
                    }
                    Set(variable.Name, result);
                    continue;
                }

                PsNode root = target;
                while (root is PsMember or PsIndex)
                {
                    if (root is PsIndex index)
                        Evaluate(index.At);
                    if (root is PsMember { Static: true, Target: PsType type } && TypeKey(type.Name) is "environment" or "appdomain")
                        Refuse(assign.Src, unclear: true);
                    root = root is PsMember member ? member.Target : ((PsIndex)root).Target;
                }
                if (root is PsVariable owner)
                {
                    Evaluate(owner);
                    // Its content is no longer what it was, but it is still the same kind of object.
                    if (!owner.Name.StartsWith("env:", StringComparison.Ordinal))
                        Set(owner.Name, _state.Variables.TryGetValue(owner.Name, out var old) && old.Item ? old : Unknown);
                }
                else if (root is not PsType)
                {
                    Evaluate(root);
                }
            }
        }

        private Val? Walk(PsPipeline pipeline)
        {
            Val? input = null;
            bool writes = false;
            foreach (PsElement element in pipeline.Elements)
            {
                writes = element.Command != null;
                if (element.Command == null && pipeline.Elements.ElementAtOrDefault(1)?.Command?.Name is PsText next && ContentFromPipe.Contains(Aliases.GetValueOrDefault(next.Value, next.Value)))
                    Text(element.Expression);
                Val? output = element.Command != null ? Invoke(element.Command, input) : EvaluateStatement(element.Expression!);
                foreach (PsRedirect redirect in element.Redirects)
                {
                    if (redirect.Target == null)
                        continue;
                    Val file = Evaluate(redirect.Target);
                    _all = false;
                    Sink(file, redirect.Target.Src, write: true);
                    _all = true;
                }
                input = output;
            }
            return input;
        }

        /// <summary>An expression standing alone: "$i++" puts nothing out.</summary>
        private Val? EvaluateStatement(PsNode node)
        {
            Val value = Evaluate(node);
            return node is PsUnary { Operator: "++" } ? null : value;
        }

        // ---- expressions

        private static readonly Regex WebAddress = new(@"\Ahttps?://[^\s/]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private Val Evaluate(PsNode node)
        {
            Step();
            switch (node)
            {
                case PsText text:
                    return new Val([text.Value], Number: text.Number);
                case PsMixed mixed when mixed.Parts[0] is string start && WebAddress.IsMatch(start):
                {
                    // "http://host/items/$id" stays a web address whatever the variable holds.
                    foreach (PsNode part in mixed.Parts.OfType<PsNode>())
                        Evaluate(part);
                    return Known(start + AnyText);
                }
                case PsMixed mixed:
                    return mixed.Parts.Aggregate(Empty, (all, part) => Join(all, part is string text ? Known(text) : Evaluate((PsNode)part)));
                case PsVariable variable:
                    return Variable(variable.Name);
                case PsSplat splat:
                    return Variable(splat.Name);
                case PsSub sub:
                    return sub.Array ? Walk(sub.Body) with { Many = true } : Walk(sub.Body);
                case PsParen paren:
                    return Walk(paren.Body) ?? Unknown;
                case PsList list:
                    return list.Items.Select(Evaluate).Aggregate(Either) with { Many = true };
                case PsType:
                    return SystemObject;
                case PsCast cast:
                    return Cast(cast.Type, Evaluate(cast.Operand), cast.Src);
                case PsMember member:
                    return Member(member);
                case PsUnary unary:
                    return Unary(unary);
                case PsBinary binary:
                    return Binary(binary);
                case PsScript script:
                    Later(script.Body);
                    return Unknown;

                case PsHash hash:
                {
                    Val all = Empty;
                    foreach (var (key, value) in hash.Entries)
                    {
                        // Its keys can be read back too.
                        all = Either(Either(all, Evaluate(key)), Walk(value) ?? Empty);
                    }
                    return all with { Hash = true, Number = false, Item = false };
                }

                case PsIndex index:
                {
                    Val target = Evaluate(index.Target);
                    Val at = Evaluate(index.At);
                    if (target.Texts == null || !(target.Many || target.Hash || target.Item))
                        return Unknown;
                    return target with { Many = !(index.At is PsText || (at.Number && !at.Many)), Hash = target.Hash };
                }
            }
            throw new UnreadableCommandException("an expression that cannot be followed");
        }

        private Val Variable(string name)
        {
            if (name.StartsWith("env:", StringComparison.Ordinal))
            {
                // Code that runs later may find a variable that was changed in between.
                if (_state.Variables.TryGetValue(name, out var changed))
                    return _volatile.Contains(name) ? Unknown : changed;
                return _later > 0 && _changesEnvironment || _volatile.Contains(name) ? Unknown : Known(EnvironmentValue(name[4..]) ?? "");
            }
            switch (name)
            {
                case "null": return Empty;
                case "true" or "false" or "?" or "lastexitcode" or "pid": return SomeNumber;
                case "home": return Known(_context.Home);
                case "pwd": return _state.Folders == null ? Unknown : new Val([.. _state.Folders], Item: true);
                case "psitem": return Variable("_");
                case "executioncontext" or "psdefaultparametervalues":
                    Refuse("$" + name, unclear: true);
                    return Unknown;
            }
            return !_volatile.Contains(name) && _state.Variables.TryGetValue(name, out var value) ? value : Unknown;
        }

        private string? EnvironmentValue(string name) =>
            _context.Temp != null && name.ToUpperInvariant() is "TEMP" or "TMP" or "TMPDIR" ? _context.Temp : _context.Environment(name);

        private static string TypeKey(string type)
        {
            string key = type.ToLowerInvariant().Replace(" ", "");
            return key.StartsWith("system.", StringComparison.Ordinal) ? key[7..] : key;
        }

        private Val Cast(string type, Val value, string shown)
        {
            switch (TypeKey(type).TrimEnd('[', ']'))
            {
                case "int" or "int16" or "int32" or "int64" or "long" or "short" or "uint16" or "uint32" or "uint64" or "byte" or "double" or "single" or "float" or "decimal"
                    or "bool" or "boolean" or "switch" or "version" or "guid" or "intptr" or "management.automation.switchparameter":
                    return SomeNumber with { Many = value.Many };
                case "datetime" or "timespan" or "datetimeoffset":
                    return SystemObject;
                case "string" or "object" or "array" or "psobject" or "pscustomobject" or "management.automation.pscustomobject" or "hashtable" or "collections.hashtable" or "ordered"
                    or "collections.arraylist" or "collections.generic.list[string" or "collections.generic.list[object":
                    return value;
                case "char":
                    return value.Number ? Unknown : value;
                case "void":
                    return Empty;
                case "io.fileinfo" or "io.directoryinfo":
                    Sink(value, shown);
                    return FullPaths(value);
                case "scriptblock" or "management.automation.scriptblock" or "wmi" or "wmiclass" or "wmisearcher" or "adsi" or "type":
                    Refuse(shown, unclear: true);
                    return Unknown;
                default:
                    return Unknown;
            }
        }

        private Val Unary(PsUnary unary)
        {
            if (unary.Operator == "++")
            {
                if (unary.Operand is PsVariable variable)
                    Set(variable.Name, SomeNumber);
                else
                    Evaluate(unary.Operand);
                return SomeNumber;
            }
            Val value = Evaluate(unary.Operand);
            return unary.Operator switch
            {
                "not" or "bnot" or "-" or "+" => SomeNumber,
                "," => value with { Many = true },
                _ => Unknown
            };
        }

        private Val Binary(PsBinary binary)
        {
            Val left = Evaluate(binary.Left);
            if (binary.Operator == "as" && binary.Right is PsType type)
                return Cast(type.Name, left, binary.Src);
            Val right = Evaluate(binary.Right);
            switch (binary.Operator)
            {
                case "+":
                    if (left.Number && right.Number)
                        return SomeNumber;
                    return left.Many || left.Hash ? Either(left, right) with { Many = true, Hash = left.Hash } : Join(left, right);
                case "*":
                    return left.Number && right.Number ? SomeNumber : Unknown;
                case "-" or "/" or "%" or "band" or "bor" or "bxor" or "shl" or "shr" or "and" or "or" or "xor" or "is" or "isnot":
                    return left.System && binary.Operator == "-" ? SystemObject : SomeNumber;
                case "..":
                    return SomeNumber with { Many = true };
                case "f":
                    return Format(left, binary.Right is PsList list ? list.Items.Select(Evaluate).ToList() : [right]);
                case "replace" or "ireplace" or "creplace":
                    Text(binary.Right);
                    if (binary.Right is PsList texts)
                        texts.Items.ForEach(Text);
                    return Replaced(left, binary.Right is PsList { Items: [var pattern, var by] } ? Evaluate(pattern) : right, binary.Right is PsList { Items: [_, var with] } ? Evaluate(with) : Empty, binary.Operator != "creplace", binary.Right is PsList { Items.Count: not 2 });
                case "join" or "split" or "isplit" or "csplit" or "as":
                    return Unknown;
                default:
                    // A comparison: of a list it gives back the elements that fit.
                    return left.Many || left.Texts == null && !left.System ? Either(left, SomeNumber) : SomeNumber;
            }
        }

        /// <summary>What -replace makes of a text: worked out when all of it is known, a name again when nothing in it can make a path.</summary>
        private static Val Replaced(Val text, Val pattern, Val by, bool ignoreCase, bool odd)
        {
            if (odd || text.Texts == null || text.Hash || pattern.Texts is not [var find] || pattern.Many || by.Texts is not [var with] || by.Many || by.Number && with != "" && with.IndexOfAny(Placeholders) >= 0)
                return Unknown;
            if (text.Texts.All(t => t.Length == 1 && t[0] == AnyName))
                return with.Length > 0 && Regex.IsMatch(with, @"\A[\w \-]+\z") ? SomeName with { Many = text.Many } : Unknown;
            if (text.Item || (find + with).IndexOfAny(Placeholders) >= 0 || text.Texts.Any(t => t.IndexOfAny(Placeholders) >= 0))
                return Unknown;
            try
            {
                return Of(text.Texts.Select(t => Regex.Replace(t, find, with, ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None, TimeSpan.FromMilliseconds(200))), new Val(null, text.Many));
            }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
            {
                return Unknown;
            }
        }

        private static readonly Regex FormatHole = new(@"\{(\d+)(?:,-?\d+)?(:[^{}]*)?\}", RegexOptions.Compiled);

        private static Val Format(Val format, List<Val> values)
        {
            if (format.Texts == null || values.Any(v => v.Texts == null || v.Many || v.Texts.Count != 1))
                return Unknown;
            return Of(format.Texts.Select(text => FormatHole.Replace(text, hole =>
            {
                int at = int.Parse(hole.Groups[1].Value);
                return at < values.Count ? values[at].Number ? AnyName.ToString() : values[at].Texts![0] : "";
            })), new Val(null));
        }

        // ---- members

        private static readonly HashSet<string> NumberMembers = new(StringComparer.Ordinal)
        {
            "length", "count", "longlength", "id", "handle", "mainwindowhandle", "exitcode", "hasexited", "exists", "psiscontainer", "isreadonly", "sum", "average", "minimum", "maximum",
            "linenumber", "totalseconds", "totalmilliseconds", "totalminutes", "elapsedmilliseconds", "year", "month", "day", "hour", "minute", "second", "major", "minor", "build",
            "cpu", "workingset64", "workingset", "owningprocess", "localport", "statuscode", "responding"
        };

        private static readonly HashSet<string> TextMethods = new(StringComparer.Ordinal)
        {
            "replace", "split", "substring", "padleft", "padright", "insert", "remove", "tochararray", "normalize", "join", "getstring", "getbytes", "tobase64string",
            "writeline", "write", "add", "addrange", "append", "appendline", "appendformat", "push", "pop", "peek", "enqueue", "dequeue", "containskey", "clear", "close", "dispose", "flush", "readline", "readtoend", "toarray", "reverse", "sort",
            "getresponse", "getresponsestream", "waitforexit", "getenumerator", "gettype", "refresh", "kill", "closemainwindow", "hasflag", "selectnodes", "selectsinglenode", "getelementsbytagname",
            "getattribute", "setattribute", "createelement", "appendchild", "match", "matches", "adddays", "addhours", "addminutes", "addseconds", "addmonths", "addyears", "subtract", "touniversaltime", "tolocaltime", "tounixtimeseconds",
            "stop", "restart", "reset", "clone", "copy", "getvalue", "compareto", "next", "nextdouble"
        };

        private static readonly HashSet<string> TestMethods = new(StringComparer.Ordinal) { "startswith", "endswith", "contains", "indexof", "lastindexof", "equals", "gethashcode", "ismatch" };

        // Methods that act on the file, folder, shell or process they are called on.
        private static readonly HashSet<string> ActingMethods = new(StringComparer.Ordinal)
        {
            "delete", "moveto", "copyto", "getfiles", "getdirectories", "getfilesysteminfos", "enumeratefiles", "enumeratedirectories", "enumeratefilesysteminfos", "open", "openread", "openwrite", "opentext",
            "appendtext", "createtext", "create", "createsubdirectory", "encrypt", "decrypt", "setaccesscontrol", "getaccesscontrol", "copyhere", "movehere", "namespace"
        };

        private static readonly HashSet<string> RefusedMethods = new(StringComparer.Ordinal)
        {
            "invoke", "invokereturnasis", "invokescript", "invokecommand", "begininvoke", "invokemember", "invokeverb", "expandstring", "newscriptblock", "addscript", "addcommand", "run", "exec", "shellexecute", "start",
            "getfolder", "getfile", "deletefile", "deletefolder", "getspecialfolder", "getfolderpath", "getmethod", "getmethods", "getnewclosure", "createinstance", "eval"
        };

        private static readonly Regex HarmlessFormat = new(@"\A(?!.*\.\.)[\w \-:.,#]*\z", RegexOptions.Compiled);

        private Val Member(PsMember member)
        {
            Val named = Evaluate(member.Name);
            string? name = named.Texts is [var only] ? only.ToLowerInvariant() : null;
            if (member.Static && member.Target is PsType type)
                return StaticMember(type.Name, name, member);

            Val target = Evaluate(member.Target);
            return member.Arguments != null ? Method(target, name, member) : Property(target, name);
        }

        private static Val Property(Val target, string? name)
        {
            // Where an installed program is, when only its name is known.
            if (target.Program != null)
                return name is "source" or "path" or "definition" ? target : Unknown;
            switch (name)
            {
                case "fullname" or "path" or "pspath" or "providerpath" or "localpath" when target.Item:
                    return target;
                case "name" or "pschildname" when target.Item:
                    return Map(target, Leaf);
                case "basename" when target.Item:
                    return Map(target, path => Leaf(path) is var leaf && leaf.IndexOf(AnyName) >= 0 ? AnyStem.ToString() : Path.GetFileNameWithoutExtension(leaf));
                case "extension" when target.Item:
                    return SomeName with { Many = target.Many };
                case "directoryname" or "directory" or "parent" or "psparentpath" when target.Item:
                    return Map(target, path => Normalize(path + "\\..") ?? path + "\\..", item: true);
                case "length" or "count" when target.Texts != null && !target.Hash:
                    return SomeNumber;
                case "lastwritetime" or "creationtime" or "lastaccesstime" or "lastwritetimeutc" or "creationtimeutc" or "versioninfo" when target.Item:
                    return SystemObject;
                case not null when NumberMembers.Contains(name) && (target.Item || target.System || target.Number):
                    return SomeNumber with { Many = target.Many };
            }
            return target.Hash ? target with { Hash = false } : Unknown;
        }

        private Val Method(Val target, string? name, PsMember member)
        {
            string shown = member.Src;
            var arguments = new List<Val>();
            foreach (PsNode argument in member.Arguments!)
            {
                if (argument is PsScript script)
                    RunBlock(script.Body, target with { Many = false });
                else
                    arguments.Add(Evaluate(argument));
            }

            if (name is "start" && target.System)
                return Unknown;
            if (name == "getenumerator" && target.Hash)
                return target with { Many = true };
            if (name == null || RefusedMethods.Contains(name))
            {
                Refuse(shown, unclear: true);
                return Unknown;
            }
            if (ActingMethods.Contains(name))
            {
                if (!target.System || target.Item)
                    Sink(target, shown, write: true);
                foreach (Val argument in arguments)
                    SinkArgument(argument, shown);
                return name.StartsWith("get", StringComparison.Ordinal) || name.StartsWith("enumerate", StringComparison.Ordinal) ? Children(target) : Unknown;
            }
            switch (name)
            {
                case "tostring" when arguments.Count == 0 && target.Texts != null && !target.Many && !target.Hash:
                    return target with { Item = false, Texts = target.Item ? target.Texts.Concat(target.Texts.Select(Leaf)).Distinct().ToList() : target.Texts };
                case "tostring" when target.Number || target.System:
                    // A date or number in a given form: a name, as long as the form has no separator in it.
                    return arguments.Count > 0 && arguments.All(a => a.Texts != null && a.Texts.All(HarmlessFormat.IsMatch)) ? SomeName : Unknown;
                case "tostring":
                    return Unknown;
                case "tolower" or "toupper" or "tolowerinvariant" or "toupperinvariant" when target.Texts != null && !target.Many:
                    return target with { Item = false };
                case "trim" or "trimend" or "trimstart" when arguments.Count == 0 && target.Texts != null && !target.Many:
                    return Map(target, text => text.Trim());
                case "trim" or "trimend" or "trimstart" or "tolower" or "toupper" or "tolowerinvariant" or "toupperinvariant":
                    return Unknown;
                case "foreach" or "where":
                    return Unknown;
            }
            if (TestMethods.Contains(name))
                return SomeNumber;
            if (TextMethods.Contains(name) && !(target.Item && name == "replace"))
                return target.System && (name.StartsWith("add", StringComparison.Ordinal) || name.StartsWith("to", StringComparison.Ordinal) || name == "subtract") ? SystemObject : Unknown;
            foreach (Val argument in arguments)
                SinkArgument(argument, shown);
            return Unknown;
        }

        /// <summary>An argument of a method that may take it for a path.</summary>
        private void SinkArgument(Val value, string shown)
        {
            if (value.System || value.Number)
                return;
            if (value.Texts == null)
            {
                Refuse(shown, unclear: true);
                return;
            }
            foreach (string text in value.Texts)
                CheckArgument(text, shown);
        }

        private Val Children(Val folders) =>
            FullPaths(folders) is { Texts: { } texts } ? Of(texts.Select(t => t + "\\" + AnyName), new Val(null, Many: true, Item: true)) : Unknown;

        private static readonly HashSet<string> ObjectTypes = new(StringComparer.Ordinal)
        {
            "datetime", "datetimeoffset", "timespan", "diagnostics.stopwatch", "text.encoding", "text.utf8encoding", "text.unicodeencoding", "text.asciiencoding", "net.servicepointmanager", "net.securityprotocoltype",
            "console", "consolecolor", "stringcomparison", "globalization.cultureinfo", "threading.thread", "windows.forms.application", "windows.forms.screen", "windows.forms.messagebox", "windows.forms.sendkeys",
            "drawing.imaging.imageformat", "drawing.color", "io.searchoption", "io.filemode", "io.fileaccess", "io.fileshare", "io.fileattributes", "io.compression.compressionlevel", "io.compression.zipfilemode"
        };

        private static readonly HashSet<string> TextTypes = new(StringComparer.Ordinal)
        {
            "string", "convert", "bitconverter", "regex", "text.regularexpressions.regex", "web.httputility", "net.webutility", "uri", "char", "array", "linq.enumerable"
        };

        private static readonly Regex RefusedType = new(
            @"\A(?:diagnostics\.process(?:startinfo)?|scriptblock|powershell|management\..*|activator|reflection\..*|runtime\..*|microsoft\.(?!powershell\.commands\.webrequest).*|appdomain|type|wmi.*|adsi.*|codedom\..*|threading\.tasks\..*)\z",
            RegexOptions.Compiled);

        private Val StaticMember(string typeName, string? name, PsMember member)
        {
            string type = TypeKey(typeName), shown = member.Src;
            var arguments = (member.Arguments ?? []).Select(Evaluate).ToList();
            if (name == null)
            {
                Refuse(shown, unclear: true);
                return Unknown;
            }
            Val first = arguments.Count > 0 ? arguments[0] : Empty;

            switch (type)
            {
                case "environment":
                    if (name is "setenvironmentvariable")
                        Refuse(shown, unclear: true);
                    if (name is "getenvironmentvariable" && arguments.Count == 1 && first.Texts is [var asked] && Regex.IsMatch(asked, @"\A\w+\z"))
                        return Variable("env:" + asked.ToLowerInvariant());
                    if (name is "getfolderpath" && arguments.Count == 1 && first.Texts is [var place] && Regex.IsMatch(place, @"\A[A-Za-z]\w+\z") && Enum.TryParse(place, ignoreCase: true, out Environment.SpecialFolder special))
                        return special == Environment.SpecialFolder.UserProfile ? Known(_context.Home) : Environment.GetFolderPath(special) is { Length: > 0 } known ? Known(known) : Unknown;
                    return name switch
                    {
                        "newline" => Known("\n"),
                        "processorcount" or "tickcount" or "tickcount64" or "exitcode" or "is64bitoperatingsystem" or "is64bitprocess" => SomeNumber,
                        "osversion" or "version" => SystemObject,
                        _ => Unknown
                    };
                case "math" or "guid" or "bitconverter" when name != "tostring":
                    return SomeNumber;
                case "int" or "int32" or "int64" or "long" or "double" or "decimal" or "bool" or "intptr":
                    return SomeNumber;
                case "io.path":
                    return PathMember(name, arguments, shown);
                case "diagnostics.process" when name is "getprocessesbyname" or "getprocessbyid" or "getcurrentprocess" or "getprocesses":
                    return SystemObject with { Many = true };
                case "reflection.assembly" when name == "loadwithpartialname" && first.Texts != null:
                    return SystemObject;
                case "runtime.interopservices.marshal" when name == "releasecomobject":
                    return SomeNumber;
            }
            if (RefusedType.IsMatch(type))
            {
                Refuse(shown, unclear: true);
                return Unknown;
            }
            if (ObjectTypes.Contains(type))
                return SystemObject;
            if (TextTypes.Contains(type))
                return name.StartsWith("is", StringComparison.Ordinal) ? SomeNumber : Unknown;

            if (type.StartsWith("io.", StringComparison.Ordinal))
            {
                if (name.StartsWith("setcurrent", StringComparison.Ordinal))
                    Refuse(shown);
                // WriteAllText and its kin: a path, then the content.
                bool content = name is "writealltext" or "appendalltext" or "writealllines" or "appendalllines" or "writeallbytes";
                if (content)
                    member.Arguments?.Skip(1).ToList().ForEach(Text);
                _all = type is not ("io.file" or "io.streamreader" or "io.streamwriter") && !(type == "io.directory" && arguments.Count == 1 && name is "getfiles" or "getdirectories" or "getfilesystementries" or "exists" or "createdirectory");
                foreach (Val argument in content ? arguments.Take(1) : arguments)
                {
                    if (!argument.System && !argument.Number)
                        Sink(argument, shown, write: content || name is "delete" or "move" or "copy" or "create" or "replace" or "createdirectory");
                }
                _all = true;
                return name switch
                {
                    "exists" => SomeNumber,
                    "getfiles" or "getdirectories" or "getfilesystementries" or "enumeratefiles" or "enumeratedirectories" or "enumeratefilesystementries" => Children(first) with { Item = false },
                    "getparent" => Map(FullPaths(first), path => Normalize(path + "\\..") ?? "\\", item: true),
                    "createdirectory" => FullPaths(first),
                    _ => Unknown
                };
            }

            foreach (Val argument in arguments)
                SinkArgument(argument, shown);
            return Unknown;
        }

        private Val PathMember(string name, List<Val> arguments, string shown)
        {
            Val first = arguments.Count > 0 ? arguments[0] : Empty;
            switch (name)
            {
                case "combine" or "join":
                    return arguments.Count == 0 || arguments.Any(a => a.Many) ? Unknown : arguments.Aggregate((a, b) => Combine(a, b));
                case "getfullpath":
                    return arguments.Count == 1 ? FullPaths(first) with { Item = false } : Unknown;
                case "getfilename":
                    return Map(first, Leaf);
                case "getextension" or "getrandomfilename":
                    return SomeName;
                case "gettemppath" when _context.Temp != null && arguments.Count == 0:
                    return Known(_context.Temp + "\\");
                case "gettempfilename" when _context.Temp != null && arguments.Count == 0:
                    return Known(_context.Temp + "\\" + AnyName);
                case "getfilenamewithoutextension":
                    return first.Texts == null ? Unknown : Known(AnyStem.ToString());
                case "getdirectoryname":
                    return Map(first, ParentOf);
                case "directoryseparatorchar":
                    return Known("\\");
                case "ispathrooted" or "hasextension":
                    return SomeNumber;
                default:
                    return Unknown;
            }
        }

        private static Val Combine(Val a, Val b)
        {
            if (a.Texts == null || b.Texts == null)
                return Unknown;
            return Of(from head in a.Texts from tail in b.Texts
                      select head.Length == 0 || Regex.IsMatch(tail, @"\A(?:[\\/]|[A-Za-z]:)") ? tail : head.TrimEnd('\\', '/') + "\\" + tail, new Val(null, a.Many));
        }
    }
}
