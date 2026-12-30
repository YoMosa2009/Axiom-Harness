using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Malx_AI.Agent
{
    /// <summary>What a command in a folder scope would do beyond that folder.</summary>
    internal enum ScopeReach
    {
        /// <summary>It names a place outside the project.</summary>
        Outside,

        /// <summary>Where it leads cannot be known before it runs.</summary>
        Unclear,

        /// <summary>It names a place no command goes to, whatever anybody answers.</summary>
        Closed
    }

    /// <summary>One place a command would reach. Path is the full path, when there is one.</summary>
    internal sealed record ScopeFinding(string What, ScopeReach Reach, string? Path = null);

    internal sealed record CommandScopeVerdict(IReadOnlyList<ScopeFinding> Findings)
    {
        public static readonly CommandScopeVerdict Inside = new([]);

        public bool StaysInside => Findings.Count == 0;
        public ScopeFinding? Closed => Findings.FirstOrDefault(f => f.Reach == ScopeReach.Closed);

        /// <summary>
        /// The verdict on what was found. A command that leaves the project, or may, is also read as plain text, so a
        /// closed place is noticed where the target itself could not be followed.
        /// </summary>
        /// <param name="own">The project's own folders, which may lie in a folder with such a name.</param>
        public static CommandScopeVerdict Of(IEnumerable<ScopeFinding> findings, string command, params IEnumerable<string> own)
        {
            List<ScopeFinding> all = findings.Distinct().ToList();
            foreach (string folder in own.Where(folder => folder.Length > 3))
                command = command.Replace(folder, "", StringComparison.OrdinalIgnoreCase).Replace(folder.Replace('\\', '/'), "", StringComparison.OrdinalIgnoreCase);
            if (all.Count > 0 && all.All(f => f.Reach != ScopeReach.Closed) && ClosedPlaces.NamedIn(command) is { } named)
                all.Insert(0, new ScopeFinding(named, ScopeReach.Closed));
            return all.Count == 0 ? Inside : new(all);
        }

        public CommandScopeVerdict With(CommandScopeVerdict other) =>
            other.StaysInside ? this : StaysInside ? other : new(Findings.Concat(other.Findings).Distinct().ToList());
    }

    /// <summary>
    /// One command that leaves the project, as it is put to the user. Their yes covers this tool, this text, this
    /// starting folder and these places, once. Only the safety check makes one; nothing a model writes can.
    /// </summary>
    internal sealed class OutsideCommand(string tool, string command, string folder, IReadOnlyList<ScopeFinding> findings)
    {
        private int _used;

        public string Command => command;
        public string Folder => folder;
        public IReadOnlyList<ScopeFinding> Findings => findings;

        /// <summary>True once, for exactly the command that was shown and nothing it did not show.</summary>
        public bool Use(string usedBy, string text, string from, CommandScopeVerdict now) =>
            now.Closed == null
            && string.Equals(usedBy, tool, StringComparison.OrdinalIgnoreCase)
            && string.Equals(text, command, StringComparison.Ordinal)
            && string.Equals(from, folder, StringComparison.Ordinal)
            && now.Findings.All(findings.Contains)
            && Interlocked.Exchange(ref _used, 1) == 0;

        /// <summary>Where it leads, in words for the person who decides.</summary>
        public string Explain(string root)
        {
            var text = new StringBuilder();
            string[] places = findings.Where(f => f.Reach == ScopeReach.Outside).Select(f => Visible(f.Path ?? f.What)).Distinct().Take(6).ToArray();
            string[] unclear = findings.Where(f => f.Reach == ScopeReach.Unclear).Select(f => Visible(f.What)).Distinct().Take(4).ToArray();
            if (places.Length > 0)
                text.AppendLine($"This command leaves the project folder ({root}). It uses:").AppendJoin('\n', places.Select(p => "  • " + p)).AppendLine();
            if (unclear.Length > 0)
                text.AppendLine("Yardcat can't tell where this leads before it runs, so it could reach anything you can:").AppendJoin('\n', unclear.Select(p => "  • " + p)).AppendLine();
            return text.Append("Your yes counts for this one command, this one time.").ToString();
        }

        /// <summary>Shows characters that a reader would not see or that turn the text around.</summary>
        internal static string Visible(string text)
        {
            var shown = new StringBuilder(text.Length);
            foreach (Rune rune in text.EnumerateRunes())
            {
                bool hidden = rune.Value is not ('\n' or '\t' or '\r') && (Rune.IsControl(rune)
                    || Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse
                        or System.Globalization.UnicodeCategory.OtherNotAssigned or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)
                    || rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800 or 0xFFFD;
                if (hidden)
                    shown.Append($"[U+{rune.Value:X4}]");
                else
                    shown.Append(rune.ToString());
            }
            return shown.ToString();
        }
    }

    /// <summary>
    /// Places with keys, saved sign-ins, browser data or the app's own data. No command that leaves the project may go
    /// there, also not with a yes.
    /// </summary>
    internal static class ClosedPlaces
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

        // Matched against a flattened text: "/" between names, no quotes.
        private static readonly Regex Names = new(
            @"(?<![\w\-])\.(?:ssh|gnupg|aws|azure|kube|password-store|git-credentials|netrc|pypirc|pgpass|my\.cnf|terraformrc|vault-token)(?![\w\-])"
            + @"|(?<![\w\-])_netrc\b|\.docker/config\.json|\.cargo/credentials|\.config/(?:gh|gcloud|rclone|op|hub|git/credentials)\b|\.nuget/nuget/nuget\.config"
            + @"|(?<![\w\-])id_(?:rsa|dsa|ecdsa|ed25519)(?![\w])"
            + @"|google/chrome[^/]*/user data|\.config/(?:google-chrome|chromium|microsoft-edge|bravesoftware)|library/application support/(?:google/chrome|chromium|microsoft edge|bravesoftware|firefox|arc)|microsoft/edge[^/]*/user data|brave-browser/user data|appdata/roaming/mozilla|(?<![\w\-])\.mozilla\b|opera software|vivaldi/user data|(?:^|/)firefox/profiles|library/safari|library/cookies"
            + @"|(?<![\w\-])(?:login data|cookies\.sqlite|logins\.json|key[34]\.db)\b|/network/cookies\b"
            + @"|microsoft/(?:credentials|protect|vault|crypto|identitycache|tokenbroker)\b|(?<![\w\-])(?:cmdkey|vaultcmd|mimikatz|cryptunprotectdata|protecteddata|credentialmanager|secret-tool|passwordvault)\b"
            + @"|(?:hklm|hkey_local_machine|hku|hkey_users):?/+(?:sam|security)\b|system32/config\b|currentversion/winlogon|simontatham/putty|openssh/agent"
            + @"|github cli/|gcloud/(?:credentials|legacy|access)|(?<![\w\-])cert:|library/keychains|\.keychain(?:-db)?\b|local/share/keyrings|local/share/kwalletd"
            + @"|/etc/(?:g?shadow|sudoers|master\.passwd)\b|/proc/[^/\s]+/(?:environ|mem|root|cwd|fd)\b"
            + @"|appdata/local/axiom(?:-dev)?(?![\w\-])|localappdata[})%]*/+axiom(?:-dev)?(?![\w\-])|local/share/axiom(?:-dev)?(?![\w\-])|application support/axiom(?:-dev)?(?![\w\-])"
            + @"|(?:~|userprofile[})%]*|home[})%]*)/+\.npmrc\b"
            + @"|(?<![\w\-])gh auth (?:token|status[^;|&]*(?:-t\b|--show-token))|git credential(?:-\w+)? (?:fill|get)|(?<![\w\-])security (?:find|dump|export)-",
            Options);

        // Only folders that hold one of the places above; what goes through all of such a folder goes through that too.
        private static readonly string[] WindowsHome =
        [
            ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".npmrc", ".netrc", "_netrc", ".git-credentials", ".pypirc", @"AppData\Local\Axiom", @"AppData\Local\Axiom-Dev", @"AppData\Local\Google\Chrome\User Data", @"AppData\Local\Microsoft\Edge\User Data", @"AppData\Local\BraveSoftware", @"AppData\Local\Microsoft\Credentials", @"AppData\Roaming\Microsoft\Credentials",
            @"AppData\Roaming\Mozilla\Firefox", @"AppData\Roaming\GitHub CLI\hosts.yml", @".config\gh"
        ];

        // The Mac and Linux sandbox covers these too, whatever a command was approved for.
        internal static readonly string[] PosixHome =
        [
            ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".npmrc", ".netrc", ".git-credentials", ".pypirc", ".pgpass", ".my.cnf", ".terraformrc", ".vault-token", ".password-store",
            ".docker/config.json", ".cargo/credentials", ".cargo/credentials.toml", ".nuget/NuGet/NuGet.Config", ".config/gh", ".config/hub", ".config/op", ".config/gcloud", ".config/rclone", ".config/git/credentials",
            ".mozilla", ".config/google-chrome", ".config/chromium", ".config/microsoft-edge", ".config/BraveSoftware", ".local/share/keyrings", ".local/share/kwalletd", ".local/share/Axiom", ".local/share/Axiom-Dev",
            "Library/Keychains", "Library/Safari", "Library/Cookies", "Library/Application Support/Axiom", "Library/Application Support/Axiom-Dev", "Library/Application Support/Google/Chrome",
            "Library/Application Support/Chromium", "Library/Application Support/Microsoft Edge", "Library/Application Support/BraveSoftware", "Library/Application Support/Firefox", "Library/Application Support/Arc"
        ];

        private static readonly string[] RegistryKeys =
        [
            @"HKLM\SAM", @"HKLM\SECURITY", @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", @"HKCU\SOFTWARE\SimonTatham\PuTTY", @"HKCU\SOFTWARE\OpenSSH\Agent"
        ];

        /// <summary>The closed place a path is, or null. All: the command goes through everything in the folder.</summary>
        public static string? At(string path, string home, bool all, string? data = null)
        {
            string flat = Flatten(path);
            if (Names.IsMatch(flat + "/") || Names.IsMatch(flat))
                return path;
            // "\\localhost\C$\x" is C:\x.
            bool windows = path.Contains('\\') || path.Length > 1 && path[1] == ':';
            string plain = Regex.Replace(path, @"\A\\\\[^\\]+\\([A-Za-z])\$(?=\\|\z)", "$1:").TrimEnd('\\', '/');
            StringComparison compare = windows ? StringComparison.OrdinalIgnoreCase : OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            char slash = windows ? '\\' : '/';
            string[] parts = plain.Split(slash, StringSplitOptions.RemoveEmptyEntries);
            foreach (string place in (windows ? WindowsHome : PosixHome).Select(p => home.TrimEnd('\\', '/') + slash + (windows ? p : p.Replace('\\', '/'))).Append(data).OfType<string>())
            {
                string[] closed = place.Split(slash, StringSplitOptions.RemoveEmptyEntries);
                if ((all || parts.Length >= closed.Length) && parts.Zip(closed).All(pair => Fits(pair.First, pair.Second)))
                    return path;
            }
            return null;

            // A wildcard, or a short name such as SSH~1, may stand for any name.
            bool Fits(string given, string name) =>
                given.IndexOfAny(['*', '?', '[', '\uE000', '\uE001', '\uE002']) < 0 && !Regex.IsMatch(given, @"~\d") ? given.Equals(name, compare)
                    : Regex.IsMatch(name, @"\A" + Regex.Replace(Regex.Escape(Regex.Replace(given, @"\[.*\]|[\uE000-\uE002]|\S*~\d\S*", "*")).Replace(@"\*", ".*").Replace(@"\?", "."), @"\\\[", ".*") + @"\z", Options & ~RegexOptions.Compiled | RegexOptions.Singleline);
        }

        /// <summary>The same for a registry key, written as HKLM\... or HKCU\...</summary>
        public static string? AtKey(string key, bool all) =>
            RegistryKeys.Any(closed => Below(key, closed) || all && Below(closed, key)) ? key : null;

        private static bool Below(string inner, string outer) =>
            inner.Equals(outer, StringComparison.OrdinalIgnoreCase) || inner.StartsWith(outer + "\\", StringComparison.OrdinalIgnoreCase);

        /// <summary>A closed place that a command's text names, also in pieces or in simple disguise.</summary>
        public static string? NamedIn(string command)
        {
            foreach (string text in Readings(command))
            {
                if (Names.Match(text) is { Success: true } found)
                    return found.Value.Trim('/', ' ');
            }
            return null;
        }

        private static IEnumerable<string> Readings(string command)
        {
            string plain = Regex.Replace(command, @"\[char\]\s*\(?\s*(0x[0-9a-f]{1,4}|\d{1,5})\s*\)?|\b(?:chr|fromCharCode|fromCodePoint)\s*\(\s*(0x[0-9a-f]{1,4}|\d{1,5})\s*\)|\\x([0-9a-f]{2})|\\u([0-9a-f]{4})|\\([0-7]{3})", m =>
            {
                string digits = m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value;
                int value = m.Groups[3].Success || m.Groups[4].Success ? Convert.ToInt32(digits, 16) : m.Groups[5].Success ? Convert.ToInt32(digits, 8)
                    : digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt32(digits, 16) : int.Parse(digits);
                return value is > 31 and < 0xD800 ? ((char)value).ToString() : " ";
            }, RegexOptions.IgnoreCase);
            yield return Flatten(command);
            yield return Flatten(plain);
            foreach (Match packed in Regex.Matches(command, @"[A-Za-z0-9+/]{8,}={0,2}"))
            {
                byte[] bytes = new byte[packed.Length];
                string padded = packed.Value.TrimEnd('=');
                padded = padded.PadRight((padded.Length + 3) / 4 * 4, '=');
                if (!Convert.TryFromBase64String(padded, bytes, out int length))
                    continue;
                yield return Flatten(Encoding.UTF8.GetString(bytes, 0, length));
                yield return Flatten(Encoding.Unicode.GetString(bytes, 0, length));
            }
        }

        private static string Flatten(string text) =>
            Regex.Replace(Regex.Replace(Regex.Replace(text, @"['""]\s*\+\s*['""]", ""), @"['""`^\u200B-\u200F\u2018-\u201F]|\$\(\)", ""), @"[\\/]+(?:\.[\\/]+)*", "/");
    }
}
