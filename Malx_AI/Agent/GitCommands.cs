using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Malx_AI.Agent
{
    /// <summary>
    /// Finds Git commands that publish work or throw it away, however they are written, and keeps a command that nobody
    /// was asked about from pushing at all: a push can also hide in a script, a hook or a build step.
    /// </summary>
    internal static class GitCommands
    {
        private static readonly string[] OptionsWithValue = ["-C", "-c", "--git-dir", "--work-tree", "--namespace", "--exec-path", "--config-env", "--super-prefix"];
        private static readonly HashSet<string> OnlyPrints = new(StringComparer.OrdinalIgnoreCase)
            { "echo", "write", "write-host", "write-output", "select-string", "sls", "findstr", "rg", "grep", "set-content", "add-content", "#" };

        /// <summary>Whether <c>git</c> with these arguments changes a remote or loses work. What cannot be read counts as yes.</summary>
        public static bool IsRisky(IReadOnlyList<string> arguments)
        {
            int at = 0;
            while (at < arguments.Count && arguments[at].StartsWith('-'))
            {
                bool value = OptionsWithValue.Contains(arguments[at], StringComparer.Ordinal);
                string set = value ? arguments.ElementAtOrDefault(at + 1) ?? string.Empty : arguments[at];
                // A command under another name.
                if (Regex.IsMatch(set, @"\A(?:-c)?alias\.", RegexOptions.IgnoreCase))
                    return true;
                at += value ? 2 : 1;
            }
            if (at >= arguments.Count)
                return false;
            string[] first = arguments[at].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string sub = first.FirstOrDefault() ?? string.Empty;
            var rest = first.Skip(1).Concat(arguments.Skip(at + 1)).ToList();
            if (sub.IndexOfAny(['$', '@', '%', '!', '(', '+']) >= 0)
                return true;
            bool Any(params string[] options) => rest.Any(options.Contains);
            bool Short(char letter) => rest.Any(a => a.Length > 1 && a[0] == '-' && a[1] != '-' && a.Contains(letter));
            return sub.ToLowerInvariant() switch
            {
                "push" or "send-pack" or "http-push" or "rebase" or "filter-branch" or "restore" or "update-ref" => true,
                "subtree" or "lfs" => Any("push"),
                "svn" => Any("dcommit"),
                "submodule" => rest.FirstOrDefault() == "foreach" && rest.Any(a => a is "push" or "reset" or "clean" || a.Contains("push", StringComparison.Ordinal)),
                "config" => rest.Any(a => a.StartsWith("alias.", StringComparison.OrdinalIgnoreCase)) && !Any("--get", "--unset", "get", "unset"),
                "reset" => Any("--hard", "--merge", "--keep"),
                "clean" => Any("--force") || Short('f'),
                "branch" => Short('D') || (Any("--delete") || Short('d')) && (Any("--force") || Short('f')),
                "checkout" => Any("--", ".", "-f", "--force"),
                "switch" => Any("-f", "--force", "--discard-changes"),
                "stash" => rest.FirstOrDefault() is "drop" or "clear",
                "reflog" => Any("expire"),
                _ => false
            };
        }

        /// <summary>The same for a whole PowerShell or cmd command.</summary>
        public static bool FindsRisky(string command, int depth = 0)
        {
            // The push block below is set through these.
            if (command.Contains("GIT_CONFIG", StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (List<(string Text, bool Quoted)> statement in Statements(command))
            {
                string first = statement.Select(t => t.Text).FirstOrDefault(t => t is not ("&" or ".")) ?? string.Empty;
                if (OnlyPrints.Contains(first))
                    continue;
                bool isGit = false;
                for (int i = 0; i < statement.Count; i++)
                {
                    if (!IsGit(statement[i].Text))
                        continue;
                    isGit = true;
                    // "Set-Alias g git": from here on Git has another name.
                    if (Regex.IsMatch(first, @"\A(?:set-alias|new-alias|sal|nal|doskey)\z", RegexOptions.IgnoreCase))
                        return true;
                    // Start-Process passes Git's arguments as a list of its own.
                    var arguments = statement.Skip(i + 1).Select(t => t.Text)
                        .Where(t => !Regex.IsMatch(t, @"\A-(?:ArgumentList|Args|FilePath|Wait|NoNewWindow|PassThru|WindowStyle)\z", RegexOptions.IgnoreCase)).ToList();
                    if (IsRisky(arguments))
                        return true;
                    break;
                }
                // "& $g push": what runs is not known, but what it is told to do is.
                if (first.StartsWith('$') && !first.Contains('=') && statement.Any(t => t.Text is "push" or "send-pack"))
                    return true;
                // Text for another shell or a script: cmd /c "git push", python -c "run(['git','push'])".
                if (!isGit && depth < 4 && statement.Any(t => t.Quoted && t.Text.Contains("git", StringComparison.OrdinalIgnoreCase) && FindsRisky(t.Text, depth + 1)))
                    return true;
            }
            return false;
        }

        private static bool IsGit(string word)
        {
            string name = word[(word.LastIndexOfAny(['\\', '/']) + 1)..];
            return Regex.IsMatch(name, @"\Agit(?:\.exe|\.cmd)?\z", RegexOptions.IgnoreCase);
        }

        private static IEnumerable<List<(string Text, bool Quoted)>> Statements(string command)
        {
            var statement = new List<(string, bool)>();
            var word = new StringBuilder();
            bool quoted = false, any = false;
            char quote = '\0';
            void EndWord()
            {
                if (any)
                    statement.Add((word.ToString(), quoted));
                word.Clear();
                quoted = any = false;
            }
            // The signs that PowerShell and cmd drop from a word.
            string text = Regex.Replace(command, @"[`^]\r?\n", " ").Replace("`", string.Empty).Replace("^", string.Empty);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == '\\' && i + 1 < text.Length && text[i + 1] == quote && quote == '"')
                        word.Append(text[++i]);
                    else if (c == quote)
                        quote = '\0';
                    else
                        word.Append(c);
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                    quoted = any = true;
                }
                else if (c is '(' && statement.Count > 0 && !any && IsGit(statement[^1].Item1))
                {
                    word.Append(c); // git ('pu' + 'sh')
                    any = true;
                }
                else if (c is ';' or '|' or '\r' or '\n' or '{' or '}' || c == '&' && (statement.Count > 0 || any))
                {
                    EndWord();
                    if (statement.Count > 0)
                        yield return statement;
                    statement = [];
                }
                else if (char.IsWhiteSpace(c) || c is '(' or ')' or ',' or '[' or ']')
                    EndWord();
                else
                {
                    word.Append(c);
                    any = true;
                }
            }
            EndWord();
            if (statement.Count > 0)
                yield return statement;
        }

        /// <summary>Makes every push that this program or anything it starts attempts fail, whatever the remote is.</summary>
        public static void BlockPush(ProcessStartInfo start)
        {
            int count = start.Environment.TryGetValue("GIT_CONFIG_COUNT", out string? set) && int.TryParse(set, NumberStyles.None, CultureInfo.InvariantCulture, out int known) ? known : 0;
            start.Environment["GIT_CONFIG_COUNT"] = (count + 1).ToString(CultureInfo.InvariantCulture);
            start.Environment["GIT_CONFIG_KEY_" + count] = "url.push-needs-the-users-yes::.pushInsteadOf";
            start.Environment["GIT_CONFIG_VALUE_" + count] = string.Empty;
        }
    }
}
