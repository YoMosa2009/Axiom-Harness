using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Malx_AI.Agent
{
    internal sealed partial class WindowsCommandScope
    {
        /// <summary>One argument: its value, or the script block it is.</summary>
        private sealed record Word(Val Value, string Src, PsBlock? Block = null, PsNode? Node = null);

        /// <summary>One argument of a cmdlet, matched to a parameter name (null: by position).</summary>
        private sealed record Bound(string? Parameter, int Position, Word Word, bool Loose = false);

        // ---- names

        private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["gc"] = "Get-Content", ["cat"] = "Get-Content", ["type"] = "Get-Content", ["gci"] = "Get-ChildItem", ["ls"] = "Get-ChildItem", ["dir"] = "Get-ChildItem", ["gi"] = "Get-Item",
            ["ni"] = "New-Item", ["md"] = "New-Item", ["mkdir"] = "New-Item", ["ri"] = "Remove-Item", ["rm"] = "Remove-Item", ["del"] = "Remove-Item", ["erase"] = "Remove-Item", ["rd"] = "Remove-Item", ["rmdir"] = "Remove-Item",
            ["cp"] = "Copy-Item", ["copy"] = "Copy-Item", ["cpi"] = "Copy-Item", ["mv"] = "Move-Item", ["move"] = "Move-Item", ["mi"] = "Move-Item", ["ren"] = "Rename-Item", ["rni"] = "Rename-Item",
            ["sc"] = "Set-Content", ["ac"] = "Add-Content", ["clc"] = "Clear-Content", ["cli"] = "Clear-Item", ["si"] = "Set-Item", ["ii"] = "Invoke-Item", ["echo"] = "Write-Output", ["write"] = "Write-Output",
            ["cd"] = "Set-Location", ["chdir"] = "Set-Location", ["sl"] = "Set-Location", ["pushd"] = "Push-Location", ["popd"] = "Pop-Location", ["pwd"] = "Get-Location", ["gl"] = "Get-Location",
            ["%"] = "ForEach-Object", ["foreach"] = "ForEach-Object", ["?"] = "Where-Object", ["where"] = "Where-Object", ["select"] = "Select-Object", ["sort"] = "Sort-Object", ["group"] = "Group-Object",
            ["measure"] = "Measure-Object", ["sls"] = "Select-String", ["iwr"] = "Invoke-WebRequest", ["curl"] = "Invoke-WebRequest", ["wget"] = "Invoke-WebRequest", ["irm"] = "Invoke-RestMethod",
            ["iex"] = "Invoke-Expression", ["icm"] = "Invoke-Command", ["saps"] = "Start-Process", ["start"] = "Start-Process", ["sajb"] = "Start-Job", ["spps"] = "Stop-Process", ["kill"] = "Stop-Process",
            ["gps"] = "Get-Process", ["ps"] = "Get-Process", ["gsv"] = "Get-Service", ["gcm"] = "Get-Command", ["gm"] = "Get-Member", ["gal"] = "Get-Alias", ["gv"] = "Get-Variable", ["sleep"] = "Start-Sleep",
            ["ft"] = "Format-Table", ["fl"] = "Format-List", ["fw"] = "Format-Wide", ["tee"] = "Tee-Object", ["compare"] = "Compare-Object", ["diff"] = "Compare-Object", ["gu"] = "Get-Unique",
            ["gp"] = "Get-ItemProperty", ["sp"] = "Set-ItemProperty", ["rp"] = "Remove-ItemProperty", ["rvpa"] = "Resolve-Path", ["cvpa"] = "Convert-Path", ["ipcsv"] = "Import-Csv", ["epcsv"] = "Export-Csv",
            ["cls"] = "Clear-Host", ["clear"] = "Clear-Host", ["h"] = "Get-History", ["history"] = "Get-History", ["man"] = "Get-Help", ["help"] = "Get-Help", ["ipmo"] = "Import-Module", ["gmo"] = "Get-Module",
            ["gjb"] = "Get-Job", ["rcjb"] = "Receive-Job", ["wjb"] = "Wait-Job", ["rjb"] = "Remove-Job", ["spjb"] = "Stop-Job", ["gcim"] = "Get-CimInstance", ["gwmi"] = "Get-WmiObject", ["ogv"] = "Out-GridView", ["oh"] = "Out-Host",
            ["sv"] = "Set-Variable", ["set"] = "Set-Variable", ["nv"] = "New-Variable", ["rv"] = "Remove-Variable", ["clv"] = "Clear-Variable", ["sal"] = "Set-Alias", ["nal"] = "New-Alias", ["mount"] = "New-PSDrive", ["ndr"] = "New-PSDrive",
            ["icim"] = "Invoke-CimMethod", ["iwmi"] = "Invoke-WmiMethod", ["pause"] = "Clear-Host"
        };

        /// <summary>Commands that only compute, print or look at the system. Their arguments are never paths they open.</summary>
        private static readonly HashSet<string> Quiet = new(StringComparer.OrdinalIgnoreCase)
        {
            "Write-Output", "Write-Host", "Write-Error", "Write-Warning", "Write-Verbose", "Write-Debug", "Write-Information", "Write-Progress", "Out-String", "Out-Null", "Out-Default", "Out-Host", "Out-GridView",
            "Format-Table", "Format-List", "Format-Wide", "Format-Custom", "Select-Object", "Sort-Object", "Group-Object", "Measure-Object", "Compare-Object", "Get-Unique", "Where-Object", "ForEach-Object",
            "ConvertTo-Json", "ConvertFrom-Json", "ConvertTo-Csv", "ConvertFrom-Csv", "ConvertTo-Html", "ConvertTo-Xml", "ConvertFrom-StringData", "Start-Sleep", "Get-Date", "Get-Random", "New-Guid", "New-TimeSpan", "Get-Host", "Clear-Host",
            "Get-Process", "Stop-Process", "Wait-Process", "Get-Service", "Get-Command", "Get-Help", "Get-Member", "Get-Module", "Get-Alias", "Get-Variable", "Get-History", "Get-Job", "Receive-Job", "Wait-Job", "Remove-Job", "Stop-Job",
            "Get-CimInstance", "Get-WmiObject", "Get-NetTCPConnection", "Get-NetUDPEndpoint", "Get-NetIPAddress", "Test-NetConnection", "Test-Connection", "Resolve-DnsName", "Get-ComputerInfo", "Get-Culture", "Get-Counter", "Get-PSDrive", "Get-Volume",
            "Set-StrictMode", "Read-Host", "Measure-Command", "Get-Error", "Get-Clipboard", "Set-Clipboard", "Get-EventLog", "Get-ExecutionPolicy", "New-TemporaryFile", "Get-FormatData", "Wait-Event", "Get-Event", "Remove-Variable", "Clear-Variable",
            "ConvertTo-SecureString", "ConvertFrom-SecureString", "Get-TypeData", "Set-PSDebug"
        };

        /// <summary>Commands of the file system provider: every argument that is not plainly text is a path.</summary>
        private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
        {
            "Get-Content", "Get-ChildItem", "Get-Item", "New-Item", "Remove-Item", "Copy-Item", "Move-Item", "Rename-Item", "Set-Content", "Add-Content", "Clear-Content", "Clear-Item", "Set-Item", "Invoke-Item",
            "Get-ItemProperty", "Get-ItemPropertyValue", "Set-ItemProperty", "New-ItemProperty", "Remove-ItemProperty", "Copy-ItemProperty", "Move-ItemProperty", "Rename-ItemProperty", "Clear-ItemProperty", "Test-Path", "Resolve-Path", "Convert-Path", "Out-File", "Tee-Object",
            "Select-String", "Select-Xml", "Import-Csv", "Export-Csv", "Import-Clixml", "Export-Clixml", "Get-FileHash", "Unblock-File", "Compress-Archive", "Expand-Archive", "Get-Acl", "Set-Acl", "Start-Transcript", "Format-Hex",
            "Import-PowerShellDataFile", "Get-AuthenticodeSignature", "Set-AuthenticodeSignature", "New-ModuleManifest", "Test-ModuleManifest", "Export-ModuleMember"
        };

        private static readonly HashSet<string> Writers = new(StringComparer.OrdinalIgnoreCase)
        {
            "New-Item", "Remove-Item", "Copy-Item", "Move-Item", "Rename-Item", "Set-Content", "Add-Content", "Clear-Content", "Clear-Item", "Set-Item", "Invoke-Item", "Set-ItemProperty", "New-ItemProperty", "Remove-ItemProperty",
            "Copy-ItemProperty", "Move-ItemProperty", "Rename-ItemProperty", "Clear-ItemProperty", "Out-File", "Tee-Object", "Export-Csv", "Export-Clixml", "Unblock-File", "Compress-Archive", "Expand-Archive", "Set-Acl", "Start-Transcript",
            "Set-AuthenticodeSignature", "New-ModuleManifest"
        };

        /// <summary>What these take from the pipeline is content, not a path.</summary>
        private static readonly HashSet<string> ContentFromPipe = new(StringComparer.OrdinalIgnoreCase)
        {
            "Set-Content", "Add-Content", "Out-File", "Tee-Object", "Export-Csv", "Export-Clixml", "Select-String", "New-Item", "Format-Hex", "Invoke-WebRequest", "Invoke-RestMethod", "Add-Type", "Start-Transcript"
        };

        /// <summary>Commands that hide what a later command means, or act beyond files in a way this cannot follow.</summary>
        private static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase)
        {
            "Set-Alias", "New-Alias", "Import-Alias", "New-PSDrive", "Invoke-CimMethod", "Invoke-WmiMethod", "Register-ObjectEvent", "Register-WmiEvent", "Register-CimIndicationEvent", "Register-EngineEvent", "Register-ScheduledTask",
            "Register-ScheduledJob", "New-PSSession", "Enter-PSSession", "Import-PSSession", "Export-Alias", "New-CimInstance", "Set-CimInstance", "Set-WmiInstance", "Trace-Command", "Invoke-History", "Use-Transaction", "Start-BitsTransfer"
        };

        private static readonly HashSet<string> RefusedPrograms = new(StringComparer.OrdinalIgnoreCase)
        {
            "forfiles", "subst", "setx", "runas", "sudo", "gsudo", "psexec", "psexec64", "mshta", "regsvr32", "rundll32", "wmic", "bitsadmin", "xargs", "find", "env", "nohup", "eval", "exec", "conhost", "wt", "pcalua", "scriptrunner"
        };

        private static readonly HashSet<string> TextParameters = new(StringComparer.OrdinalIgnoreCase)
        {
            "Value", "Pattern", "InputObject", "Encoding", "ErrorAction", "EA", "WarningAction", "WA", "InformationAction", "Depth", "First", "Last", "Skip", "Head", "Tail", "TotalCount", "ReadCount", "Context", "Property", "ExpandProperty",
            "Delimiter", "Width", "Stream", "Algorithm", "CompressionLevel", "Attributes", "Body", "Headers", "Method", "ContentType", "UserAgent", "TimeoutSec", "MaximumRedirection", "Form", "WebSession", "SessionVariable", "Uri",
            "Culture", "Header", "XPath", "PropertyType", "Type", "AssemblyName", "Language", "Namespace", "MemberType"
        };

        private static readonly HashSet<string> Switches = new(StringComparer.OrdinalIgnoreCase)
        {
            "Force", "Recurse", "R", "S", "NoNewline", "Raw", "PassThru", "WhatIf", "Confirm", "Verbose", "Debug", "Append", "NoClobber", "File", "Directory", "Hidden", "ReadOnly", "System", "CaseSensitive", "SimpleMatch", "Quiet", "List", "AllMatches",
            "NotMatch", "NoTypeInformation", "UseBasicParsing", "Wait", "Leaf", "Parent", "Resolve", "Container", "Update", "NoNewWindow", "SkipCertificateCheck", "UseDefaultCredentials", "DisableKeepAlive", "Name", "Relative", "AsByteStream", "Unique"
        };

        private static readonly string[] VariableParameters = ["outvariable", "errorvariable", "warningvariable", "informationvariable", "pipelinevariable", "variable", "sessionvariable"];
        private static readonly HashSet<string> VariableShort = new(StringComparer.Ordinal) { "ov", "ev", "wv", "iv", "pv", "sv" };

        // ---- calling

        private static readonly Regex ParameterText = new(@"\A-([A-Za-z_?][\w?\-]*)(:?)(.*)\z", RegexOptions.Singleline | RegexOptions.Compiled);

        private Val? Invoke(PsCommand command, Val? input)
        {
            Step();
            var words = new List<Word>();

            // "& { ... }" runs in its own scope but moves the whole session's folder; ". { ... }" runs right here.
            if (command.Name is PsScript direct)
            {
                foreach (PsNode argument in command.Arguments)
                    Evaluate(argument);
                State outer = _state.Copy();
                Set("_", input ?? Unknown);
                Val result = Empty;
                Leavable(() => result = Walk(direct.Body));
                if (command.Call == '.')
                    return result;
                foreach (var (name, value) in _state.Variables)
                {
                    if (name.StartsWith("env:", StringComparison.Ordinal))
                        outer.Variables[name] = value;
                }
                outer.Folders = _state.Folders;
                _state = outer;
                return result;
            }

            Val named = Evaluate(command.Name);
            // "& (Get-Command python).Source" runs what "python" runs.
            if (named.Program != null)
                named = Known(named.Program);
            bool found = named.Item && named.Texts?.All(t => t.IndexOfAny(Placeholders) >= 0) == true;
            if (found)
            {
                // A file found in the project a moment ago; which one is not known.
                Sink(named, command.Name.Src);
                named = Known("a-file-in-the-project");
            }
            if (named.Texts is not [var text] || named.Many || string.IsNullOrWhiteSpace(text) || text != "?" && text.IndexOfAny(['*', '?', '[', .. Placeholders]) >= 0)
            {
                Refuse(command.Name.Src, unclear: true);
                return Unknown;
            }
            foreach (PsNode argument in command.Arguments)
                words.Add(argument is PsScript script ? new Word(Unknown, argument.Src, script.Body, argument) : new Word(Evaluate(argument), argument.Src, null, argument));

            text = Regex.Replace(text.Trim(), @"\AMicrosoft\.PowerShell\.\w+\\", "", RegexOptions.IgnoreCase);
            // "cd.." and "cd\" are commands of their own.
            if (Regex.Match(text, @"\Acd([.\\/~].*)\z", RegexOptions.IgnoreCase) is { Success: true } glued)
            {
                words.Insert(0, new Word(Known(glued.Groups[1].Value), text));
                text = "cd";
            }

            string canonical = Aliases.GetValueOrDefault(text, text);
            bool isCmdlet = Regex.IsMatch(canonical, @"\A[A-Za-z]+-[A-Za-z]+\z") && (Quiet.Contains(canonical) || Files.Contains(canonical) || Refused.Contains(canonical) || VerbNoun.IsMatch(canonical));
            Val output;
            if (isCmdlet)
            {
                MarkVariables(words);
                output = Cmdlet(canonical, text, words, input, command.Src);
            }
            else
            {
                Program(text, words, input, command.Src);
                output = text.Equals("git", StringComparison.OrdinalIgnoreCase) && GitNames.IsMatch(string.Join(' ', words.Select(w => w.Value.Texts is [var word] ? word : "?"))) ? SomeName : Unknown;
            }
            if (_bodies.TryGetValue(Aliases.ContainsKey(text) ? canonical : text, out PsFunction? function) && function != null)
                Call(function, words, input);
            return _functions.Contains(text) || _functions.Contains(canonical) ? Unknown : output;
        }

        // Git commands that print one commit or one branch. Git allows no "..", ":" or leading "-" or "/" in such a name.
        private static readonly Regex GitNames = new(
            @"\A(?:rev-parse (?:--verify )?(?:--short(?:=\d+)? )?(?:--abbrev-ref )?HEAD|branch --show-current|describe --tags(?: --always)?(?: --abbrev=0)?|rev-list --count \w+|log -1 --(?:format|pretty)=(?:format:)?%[hH])\z", RegexOptions.Compiled);

        /// <summary>Follows a function of the command with what it is called with here.</summary>
        private void Call(PsFunction function, List<Word> words, Val? input)
        {
            _called.Add(function.Name);
            if (!_calling.Add(function.Name))
            {
                // It calls itself: with anything.
                if (_calling.Add(function.Name + " (again)"))
                    Later(function.Body);
                return;
            }
            State outer = _state.Copy();
            List<Val> given = words.Where(w => ParameterOf(w) is not { Attached: null }).Select(w => w.Block != null ? Unknown : ParameterOf(w)?.Attached ?? w.Value).ToList();
            bool byName = words.Any(w => ParameterOf(w) != null || w.Node is PsSplat);
            Val any = given.Count == 0 ? Unknown : given.Aggregate(Either);
            Set("args", any with { Many = true });
            Set("_", input ?? Unknown);
            for (int i = 0; i < function.Body.Parameters.Count; i++)
                Set(function.Body.Parameters[i], !byName ? given.ElementAtOrDefault(i) ?? Unknown : i < given.Count || given.Count == 1 ? any : Unknown);
            Leavable(() => Walk(function.Body));
            HashSet<string>? folders = _state.Folders;
            // It may have set a variable of the script as well as its own.
            _state = outer.Merge(_state);
            _state.Folders = folders;
            _calling.Remove(function.Name);
        }

        private static readonly Regex VerbNoun = new(
            @"\A(?:Add|Clear|Close|Compare|Compress|Confirm|Convert|ConvertFrom|ConvertTo|Copy|Debug|Disable|Enable|Enter|Exit|Expand|Export|Find|Format|Get|Import|Initialize|Install|Invoke|Join|Limit|Lock|Measure|Merge|Mount|Move|New|Open|Out|Pop|Protect|Publish|Push|Read|Receive|Register|Remove|Rename|Repair|Reset|Resolve|Restart|Restore|Resume|Save|Search|Select|Send|Set|Show|Split|Start|Stop|Submit|Suspend|Switch|Sync|Test|Trace|Unblock|Uninstall|Unlock|Unprotect|Unpublish|Unregister|Update|Use|Wait|Watch|Write|Where|Tee|Sort|Group|ForEach)-",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>-OutVariable and its kin fill a variable with something this does not follow.</summary>
        private void MarkVariables(List<Word> words)
        {
            for (int i = 0; i < words.Count; i++)
            {
                if (ParameterOf(words[i]) is not { } found)
                    continue;
                string name = found.Name.ToLowerInvariant();
                if (!VariableShort.Contains(name) && !(name.Length >= 2 && VariableParameters.Any(p => p.StartsWith(name, StringComparison.Ordinal))))
                    continue;
                Val? target = found.Attached ?? (i + 1 < words.Count ? words[i + 1].Value : null);
                if (target == null)
                    continue;
                if (target.Texts == null)
                    Refuse(words[i].Src, unclear: true);
                else
                    foreach (string variable in target.Texts)
                    {
                        _state.Variables[variable.TrimStart('+').ToLowerInvariant()] = Unknown;
                        _volatile.Add(variable.TrimStart('+').ToLowerInvariant());
                    }
            }
        }

        private (string Name, Val? Attached)? ParameterOf(Word word)
        {
            if (word.Node is PsText { Bare: true } text && ParameterText.Match(text.Value) is { Success: true } plain)
                return (plain.Groups[1].Value, plain.Groups[3].Length > 0 ? Known(plain.Groups[3].Value) : null);
            if (word.Node is PsMixed { Bare: true } mixed && mixed.Parts[0] is string head && ParameterText.Match(head) is { Success: true } start)
            {
                var rest = new List<object>();
                if (start.Groups[3].Length > 0)
                    rest.Add(start.Groups[3].Value);
                rest.AddRange(mixed.Parts.Skip(1));
                return (start.Groups[1].Value, Evaluate(new PsMixed(rest)));
            }
            return null;
        }

        private List<Bound> Bind(List<Word> words)
        {
            var bound = new List<Bound>();
            int position = 0;
            for (int i = 0; i < words.Count; i++)
            {
                Word word = words[i];
                if (word.Node is PsSplat)
                {
                    bound.Add(new Bound(null, -1, word, Loose: true));
                }
                else if (ParameterOf(word) is { } parameter)
                {
                    if (parameter.Attached != null)
                        bound.Add(new Bound(parameter.Name, -1, word with { Value = parameter.Attached }));
                    else if (Switches.Contains(parameter.Name) || i + 1 >= words.Count || ParameterOf(words[i + 1]) != null)
                        bound.Add(new Bound(parameter.Name, -1, new Word(SomeNumber, word.Src)));
                    else
                        bound.Add(new Bound(parameter.Name, -1, words[++i]));
                }
                else
                {
                    bound.Add(new Bound(null, position++, word));
                }
            }
            return bound;
        }

        /// <summary>True when a parameter was given as this name or a shortened form of it.</summary>
        private static bool Is(Bound bound, string name) =>
            bound.Parameter is { Length: > 0 } given && name.StartsWith(given, StringComparison.OrdinalIgnoreCase);

        /// <summary>The values given for a parameter by name, else by position.</summary>
        private static List<Word> Values(List<Bound> bound, int position, params string[] names)
        {
            var named = bound.Where(b => names.Any(n => Is(b, n))).Select(b => b.Word).ToList();
            return named.Count > 0 ? named : bound.Where(b => b.Position == position).Select(b => b.Word).ToList();
        }

        // ---- cmdlets

        private Val Cmdlet(string name, string typed, List<Word> words, Val? input, string shown)
        {
            Val output = Follow(name, words, input, shown);
            _all = true;
            return output;
        }

        /// <summary>Whether a command goes through everything in a folder it is given, or takes only what it is given.</summary>
        private static bool GoesThrough(string key, List<Bound> bound) => key switch
        {
            "get-childitem" or "copy-item" => bound.Any(b => b.Loose || Is(b, "Recurse") || Is(b, "Depth") || b.Parameter is "s" or "S"),
            "get-content" or "get-item" or "test-path" or "resolve-path" or "convert-path" or "new-item" or "set-content" or "add-content" or "clear-content" or "out-file" or "tee-object" or "select-string" or "select-xml"
                or "import-csv" or "export-csv" or "import-clixml" or "export-clixml" or "get-filehash" or "get-itemproperty" or "get-itempropertyvalue" or "set-itemproperty" or "new-itemproperty" or "remove-itemproperty"
                or "get-acl" or "format-hex" or "get-authenticodesignature" or "unblock-file" => false,
            _ => true
        };

        private Val Follow(string name, List<Word> words, Val? input, string shown)
        {
            if (Refused.Contains(name))
            {
                Refuse(shown, unclear: true);
                return Unknown;
            }

            string key = name.ToLowerInvariant();
            List<Bound> bound = Bind(words);
            switch (key)
            {
                case "set-location" or "push-location":
                    ChangeFolder(bound, key == "push-location", shown);
                    return Empty;
                case "pop-location":
                    // Back to a folder this command was in before.
                    _state.Folders = _state.Folders == null ? null : new(_visited, StringComparer.OrdinalIgnoreCase);
                    return Empty;
                case "get-location":
                    return Variable("pwd");
                case "foreach-object" or "where-object":
                    return EachObject(key == "foreach-object", bound, input ?? Unknown, shown);
                case "invoke-expression":
                    RunText(words.Count == 0 && input != null ? [new Word(input, shown)] : words.Where(w => ParameterOf(w) == null).ToList(), here: true);
                    return Unknown;
                case "invoke-command":
                case "measure-command":
                case "start-job" or "start-threadjob":
                    RunBlocks(key, bound, shown);
                    return Unknown;
                case "start-process":
                    StartProcess(bound, shown);
                    return SystemObject;
                case "new-object":
                    return NewObject(bound, shown);
                case "set-variable" or "new-variable":
                    foreach (Word target in Values(bound, 0, "Name"))
                    {
                        if (target.Value.Texts == null || target.Value.Texts.Any(t => t.IndexOfAny(['*', '?', '[']) >= 0))
                            Refuse(shown, unclear: true);
                        else
                            foreach (string variable in target.Value.Texts)
                            {
                                Set(variable.ToLowerInvariant(), Unknown);
                                _volatile.Add(variable.ToLowerInvariant());
                            }
                    }
                    return Empty;
                case "join-path":
                {
                    List<Word> heads = Values(bound, 0, "Path"), tails = Values(bound, 1, "ChildPath");
                    if (bound.Any(b => b.Loose) || heads.Count != 1 || tails.Count != 1 || bound.Any(b => b.Position > 1 || Is(b, "AdditionalChildPath")))
                        return Unknown;
                    Val head = heads[0].Value, tail = tails[0].Value;
                    return head.Texts == null || tail.Texts == null ? Unknown
                        : Of(from a in head.Texts from b in tail.Texts select a.TrimEnd('\\', '/') + "\\" + b.TrimStart('\\', '/'), new Val(null, head.Many));
                }
                case "split-path":
                {
                    List<Word> whole = Values(bound, 0, "Path", "LiteralPath");
                    if (whole.Count == 0 && input != null)
                        whole = [new Word(input, shown)];
                    if (whole.Count != 1 || bound.Any(b => b.Loose))
                        return Unknown;
                    if (bound.Any(b => Is(b, "Leaf") && b.Parameter!.Length > 1))
                        return Map(whole[0].Value, Leaf);
                    return bound.All(b => b.Parameter == null || Is(b, "Path") || Is(b, "Parent") || Is(b, "LiteralPath")) ? Map(whole[0].Value, ParentOf) : Unknown;
                }
                case "add-type":
                    foreach (Bound item in bound)
                    {
                        if (item.Position == 0 || Is(item, "TypeDefinition") || Is(item, "MemberDefinition"))
                            InlineCode(item.Word.Value, shown);
                        else if (item.Loose || Is(item, "Path") || Is(item, "LiteralPath") || Is(item, "OutputAssembly") || item.Parameter == null)
                            Sink(item.Word.Value, item.Word.Src, write: true);
                    }
                    return Unknown;
            }

            foreach (Word block in words.Where(w => w.Block != null))
                RunBlock(block.Block!, Unknown);

            if (Quiet.Contains(name))
            {
                if (key is "write-host" or "write-warning" or "write-verbose" or "write-debug" or "write-information")
                    words.ForEach(Text);
                return QuietOutput(key, bound, input);
            }

            bool file = Files.Contains(name), web = key is "invoke-webrequest" or "invoke-restmethod";
            bool write = Writers.Contains(name);
            // mkdir is a function around New-Item; its first argument is a path either way.
            string itemType = key == "new-item" ? string.Join(' ', Values(bound, -2, "ItemType", "Type").SelectMany(w => w.Value.Texts ?? ["link"])).ToLowerInvariant() : "";
            bool pathNamed = bound.Any(b => Is(b, "Path") || Is(b, "LiteralPath"));
            bool makesLink = itemType.Contains("link", StringComparison.Ordinal) || itemType.Contains("junction", StringComparison.Ordinal);
            _all = makesLink || GoesThrough(key, bound);
            var paths = new List<Val>();
            foreach (Bound item in bound)
            {
                if (item.Word.Block != null)
                    continue;
                bool isText = !item.Loose && (item.Parameter != null
                    ? TextParameters.Contains(item.Parameter) && !(web && item.Parameter.Equals("Uri", StringComparison.OrdinalIgnoreCase))
                    : key switch
                    {
                        "set-content" or "add-content" => item.Position == (pathNamed ? 0 : 1),
                        "select-string" => item.Position == 0 && !bound.Any(b => Is(b, "Pattern") && b.Parameter!.Length > 1),
                        "get-itemproperty" or "get-itempropertyvalue" or "set-itemproperty" => item.Position >= (pathNamed ? 0 : 1),
                        _ => false
                    });
                // A link's -Value is where it leads.
                if (isText && !(key == "new-item" && makesLink))
                {
                    if (item.Word.Value.Texts != null && item.Parameter is null or "Value" or "Pattern")
                        Text(item.Word);
                    continue;
                }
                if (!file)
                {
                    SinkArgument(item.Word.Value, item.Word.Src);
                    continue;
                }
                if (item.Word.Value.Texts is { } texts && texts.Any(t => EnvironmentDrive.IsMatch(t)))
                {
                    EnvironmentItem(key, texts, item.Word.Src);
                    return Unknown;
                }
                Sink(item.Word.Value, item.Word.Src, write);
                if (item.Position == 0 || Is(item, "Path") || Is(item, "LiteralPath"))
                    paths.Add(item.Word.Value);
            }
            if (input != null && !ContentFromPipe.Contains(name))
            {
                if (file)
                {
                    Sink(input, shown, write);
                    paths.Add(input);
                }
                else
                {
                    SinkArgument(input, shown);
                }
            }
            if (key is "new-item")
            {
                // The name goes below the path, wherever the session stands.
                foreach (Bound item in bound.Where(b => b.Parameter?.Equals("Name", StringComparison.OrdinalIgnoreCase) == true))
                {
                    int at = words.FindIndex(w => ReferenceEquals(w.Node, item.Word.Node) || w.Src == item.Word.Src);
                    Val child = item.Word.Value.Number && at >= 0 && at + 1 < words.Count ? words[at + 1].Value : item.Word.Value;
                    foreach (Word parent in Values(bound, -2, "Path").DefaultIfEmpty(new Word(Known("."), ".")))
                        Sink(parent.Value.Texts == null || child.Texts == null ? Unknown : Of(from a in parent.Value.Texts from b in child.Texts select a + "\\" + b, new Val(null)), shown, write: true);
                }
            }
            if (key is "get-childitem" && paths.Count == 0)
            {
                foreach (string folder in _state.Folders ?? [])
                    CheckPath(folder, false, shown);
            }
            if (key == "start-transcript" && paths.Count == 0)
                Refuse(shown);

            switch (key)
            {
                case "get-childitem":
                    if (bound.Any(b => b.Parameter?.Equals("Name", StringComparison.OrdinalIgnoreCase) == true))
                        return SomeName with { Many = true };
                    return Children(paths.Count == 0 ? Variable("pwd") : paths.Aggregate(Either));
                case "get-item" or "convert-path" or "new-item" or "copy-item" or "move-item":
                    if (paths.Count == 0)
                        return Unknown;
                    if (key == "new-item" && bound.Any(b => b.Parameter?.Equals("Name", StringComparison.OrdinalIgnoreCase) == true))
                        return Children(paths.Aggregate(Either)) with { Many = false };
                    return FullPaths(paths.Aggregate(Either));
                case "resolve-path" when !bound.Any(b => Is(b, "Relative")):
                    return paths.Count == 0 ? Unknown : FullPaths(paths.Aggregate(Either));
                case "test-path":
                    return SomeNumber;
            }
            return Unknown;
        }

        private static readonly Regex EnvironmentDrive = new(@"\A(?:(?:Microsoft\.PowerShell\.Core\\)?Environment::|env:|variable:)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private void EnvironmentItem(string cmdlet, IReadOnlyList<string> texts, string shown)
        {
            if ((cmdlet is "get-item" or "get-childitem" or "get-content" or "test-path") && texts.All(t => EnvironmentDrive.IsMatch(t)))
                return;
            foreach (string text in texts)
            {
                string name = EnvironmentDrive.Replace(text, "").TrimStart('\\', '/').ToLowerInvariant();
                bool variable = text.StartsWith("variable:", StringComparison.OrdinalIgnoreCase);
                if (cmdlet is not ("set-item" or "new-item" or "remove-item" or "set-content" or "clear-item") || !Regex.IsMatch(name, @"\A\w+\z") || !EnvironmentDrive.IsMatch(text))
                {
                    Refuse(shown, unclear: true);
                    return;
                }
                _state.Variables[variable ? name : "env:" + name] = Unknown;
                _volatile.Add(variable ? name : "env:" + name);
            }
        }

        private Val QuietOutput(string key, List<Bound> bound, Val? input)
        {
            Val passed = input ?? Unknown;
            switch (key)
            {
                case "get-command":
                    return bound.Where(b => b.Position == 0 || Is(b, "Name")).Select(b => b.Word.Value).ToList() is [{ Texts: [var program], Many: false }] && Regex.IsMatch(program, @"\A[A-Za-z][\w.\-]*\z") && !_functions.Contains(program)
                        ? new Val(null, Program: program) : Unknown;
                case "new-temporaryfile" when _context.Temp != null:
                    return new Val([_context.Temp + "\\" + AnyName], Item: true);
                case "write-output":
                {
                    var values = bound.Select(b => b.Word.Value).ToList();
                    if (input != null)
                        values.Add(input);
                    return values.Count == 0 ? Empty : values.Aggregate(Either) with { Many = values.Count > 1 || values[0].Many };
                }
                case "sort-object" or "get-unique":
                    return passed;
                case "select-object":
                {
                    Word? expand = Values(bound, -2, "ExpandProperty").FirstOrDefault();
                    if (expand != null)
                        return expand.Value.Texts is [var property] ? Property(passed, property.ToLowerInvariant()) : Unknown;
                    // Picking elements keeps them; picking properties makes new objects.
                    return bound.All(b => b.Parameter != null && !Is(b, "Property") && !b.Loose) ? passed : Unknown;
                }
                case "get-date":
                    return bound.Count == 0 ? SystemObject
                        : bound.All(b => b.Word.Value.Texts is { } texts && texts.All(HarmlessFormat.IsMatch)) && bound.Any(b => Is(b, "Format") || Is(b, "UFormat")) ? SomeName : Unknown;
                case "get-random":
                    return bound.All(b => b.Parameter != null && (Is(b, "Minimum") || Is(b, "Maximum")) || b.Position == 0 && b.Word.Value.Number) && input == null ? SomeNumber : Unknown;
                case "new-guid":
                    return SomeNumber;
                case "measure-object" or "get-process" or "new-timespan" or "get-nettcpconnection":
                    return SystemObject with { Many = true };
                case "out-null" or "write-host" or "start-sleep":
                    return Empty;
            }
            return Unknown;
        }

        private void ChangeFolder(List<Bound> bound, bool push, string shown)
        {
            var targets = bound.Where(b => b.Parameter == null || !Switches.Contains(b.Parameter)).ToList();
            if (targets.Count == 0)
            {
                if (!push)
                    Refuse(shown, path: _context.Home);
                return;
            }
            foreach (Bound target in targets)
            {
                _all = false;
                Sink(target.Word.Value, target.Word.Src);
                if (target.Word.Value.Texts?.Any(t => t is "-" or "+") == true)
                    Refuse(shown, unclear: true);
                MoveTo(target.Word.Value);
            }
        }

        /// <summary>Stands in a folder that was already checked. One that may not exist leaves the old ones possible too.</summary>
        private void MoveTo(Val target)
        {
            if (FullPaths(target).Texts is not { } full)
            {
                _state.Folders = null;
                return;
            }
            var next = new HashSet<string>(full, StringComparer.OrdinalIgnoreCase);
            if (!full.All(_context.FolderExists) && _state.Folders != null)
                next.UnionWith(_state.Folders);
            if (_moments.TryPeek(out Moments? moments))
                Remember(moments, next);
            _state.Folders = next;
            _visited.UnionWith(next);
        }

        private void RunBlock(PsBlock body, Val input) => RunBlock(body, input, out _);

        private void RunBlock(PsBlock body, Val input, out Val? output)
        {
            bool had = _state.Variables.TryGetValue("_", out Val? old);
            Val? all = null;
            Repeat(() =>
            {
                _state.Variables["_"] = input;
                all = Add(all, Walk(body));
            });
            if (had)
                _state.Variables["_"] = old!;
            else
                _state.Variables.Remove("_");
            output = all;
        }

        private Val EachObject(bool each, List<Bound> bound, Val input, string shown)
        {
            Val one = input with { Many = false };
            Val? output = null;
            foreach (Bound item in bound)
            {
                if (item.Word.Block != null)
                {
                    RunBlock(item.Word.Block, one, out Val? made);
                    output = Add(output, made);
                }
                else if (each && item.Parameter == null || Is(item, "MemberName") || Is(item, "Process") || Is(item, "Begin") || Is(item, "End") || Is(item, "RemainingScripts") || Is(item, "FilterScript"))
                {
                    if (item.Position > 0 && each)
                    {
                        SinkArgument(item.Word.Value, item.Word.Src);
                        continue;
                    }
                    if (item.Word.Value.Texts is not [var member])
                    {
                        Refuse(shown, unclear: true);
                        continue;
                    }
                    string name = member.ToLowerInvariant();
                    if (RefusedMethods.Contains(name))
                        Refuse(shown, unclear: true);
                    else if (ActingMethods.Contains(name))
                        Sink(one, shown, write: true);
                    output = Add(output, Property(one, name));
                }
            }
            return each ? (output ?? Empty) with { Many = true } : input;
        }

        private void RunBlocks(string key, List<Bound> bound, string shown)
        {
            foreach (Bound item in bound)
            {
                if (item.Word.Block is { } body)
                {
                    HashSet<string>? folders = _state.Folders;
                    // Windows PowerShell starts a job in the person's Documents folder.
                    if (key == "start-job")
                        _state.Folders = null;
                    RunBlock(body, Unknown);
                    if (key == "start-job")
                        _state.Folders = folders;
                }
                else if (Is(item, "FilePath") || Is(item, "LiteralPath"))
                {
                    Sink(item.Word.Value, item.Word.Src);
                }
                else if (item.Parameter == null || Is(item, "ScriptBlock") || Is(item, "Expression") || Is(item, "InitializationScript"))
                {
                    Refuse(shown, unclear: true);
                }
            }
        }

        private void StartProcess(List<Bound> bound, string shown)
        {
            List<Word> files = Values(bound, 0, "FilePath"), arguments = Values(bound, 1, "ArgumentList", "Args");
            HashSet<string>? folders = _state.Folders;
            foreach (Bound item in bound)
            {
                if (files.Contains(item.Word) || arguments.Contains(item.Word) || item.Parameter is { } p && (Switches.Contains(p) || Is(item, "WindowStyle") || Is(item, "Verb") || TextParameters.Contains(p)))
                    continue;
                Sink(item.Word.Value, item.Word.Src, write: true);
                if (Is(item, "WorkingDirectory") && item.Parameter!.Length > 1)
                    MoveTo(item.Word.Value);
            }
            if (files.Count != 1 || files[0].Value.Texts is not [var file])
            {
                Refuse(shown, unclear: true);
                return;
            }
            var words = new List<Word>();
            foreach (Word argument in arguments)
            {
                if (argument.Value.Texts == null)
                {
                    words.Add(new Word(Unknown, argument.Src));
                    continue;
                }
                // The parts are joined by spaces into one line, which the program splits again.
                words.AddRange(argument.Value.Texts.SelectMany(SplitLine).Select(part => new Word(Known(part), argument.Src)));
            }
            if (!Url.IsMatch(file))
                Program(file, words, null, shown);
            _state.Folders = folders;
        }

        private static IEnumerable<string> SplitLine(string line) =>
            Regex.Matches(line, @"(?:[^\s""]|""[^""]*(?:""|\z))+").Select(m => m.Value.Replace("\"", ""));

        private Val NewObject(List<Bound> bound, string shown)
        {
            foreach (Word com in Values(bound, -2, "ComObject"))
            {
                if (com.Value.Texts is not [var id] || !Regex.IsMatch(id, @"\A(?:Excel|Word|PowerPoint)\.Application\z|\ASAPI\.SpVoice\z", RegexOptions.IgnoreCase))
                    Refuse(shown, unclear: true);
                return Unknown;
            }
            if (Values(bound, 0, "TypeName").FirstOrDefault()?.Value.Texts is not [var typeName])
            {
                Refuse(shown, unclear: true);
                return Unknown;
            }
            string type = TypeKey(typeName);
            if (RefusedType.IsMatch(type) && type != "management.automation.psobject" && type != "management.automation.pscredential")
            {
                Refuse(shown, unclear: true);
                return Unknown;
            }
            List<Word> arguments = bound.Where(b => b.Position >= 1 || Is(b, "ArgumentList")).Select(b => b.Word).ToList();
            bool plain = ObjectTypes.Contains(type) || type is "psobject" or "object" or "random";
            foreach (Word argument in plain ? [] : arguments)
                SinkArgument(argument.Value, argument.Src);
            if ((type is "io.fileinfo" or "io.directoryinfo") && arguments.Count == 1)
                return FullPaths(arguments[0].Value);
            return ObjectTypes.Contains(type) ? SystemObject : Unknown;
        }

        /// <summary>Text that runs as PowerShell: in this session (here) or in a new one.</summary>
        private void RunText(List<Word> words, bool here)
        {
            var texts = new List<string>();
            foreach (Word word in words)
            {
                if (word.Value.Texts is not [var text] || word.Value.Many || text.IndexOfAny(Placeholders) >= 0)
                {
                    Refuse(word.Src, unclear: true);
                    return;
                }
                texts.Add(text);
            }
            string script = string.Join(' ', texts);
            if (here)
            {
                Walk(PowerShellReader.Read(script));
                return;
            }
            // A new program drops the double quotes around its arguments, so the text is read both ways.
            string bare = Regex.Replace(script, @"\\""|""", m => m.Length == 2 ? "\"" : "");
            foreach (string version in new[] { script, bare }.Distinct())
            {
                State outer = _state;
                _state = new State { Folders = outer.Folders == null ? null : new(outer.Folders, StringComparer.OrdinalIgnoreCase) };
                foreach (var (name, value) in outer.Variables.Where(v => v.Key.StartsWith("env:", StringComparison.Ordinal)))
                    _state.Variables[name] = value;
                Walk(PowerShellReader.Read(version));
                _state = outer;
            }
        }

        // ---- programs

        private static readonly Regex Url = new(@"\A(?!file:)[A-Za-z][A-Za-z0-9+.\-]+://", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SlashOption = new(@"\A/[A-Za-z?][\w\-]*(?=\z|[:=])", RegexOptions.Compiled);
        private static readonly Regex NamedVariable = new(@"%(?<name>[A-Za-z_][\w()]*)(?<part>:[^%]*)?%|\$\{?env:(?<name>\w+)\}?|(?<home>\$\{?home\b\}?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HomeInText = new(@"(?:^|[\s""'=;,(])(?:~[\\/]|\$(?:\{?env:|\{?home\b))", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HashSet<string> SlashPrograms = new(StringComparer.OrdinalIgnoreCase)
        {
            "msbuild", "dotnet", "findstr", "robocopy", "xcopy", "taskkill", "tasklist", "where", "attrib", "icacls", "reg", "sc", "net", "netstat", "vstest.console", "csc", "vbc", "link", "lib", "cl", "rc", "fc", "comp", "sort", "timeout", "choice", "tree",
            "schtasks", "ipconfig", "systeminfo", "whoami", "query", "msiexec", "devenv", "signtool", "makeappx", "cscript", "wscript", "more", "clip", "nmake", "iscc", "dism", "sfc", "shutdown"
        };

        private static readonly HashSet<string> SearchPrograms = new(StringComparer.OrdinalIgnoreCase) { "rg", "grep", "egrep", "fgrep", "findstr", "ag", "ack", "sed", "awk", "gawk", "jq", "yq" };
        /// <summary>A "/path" given to these is usually on the other machine or in the container.</summary>
        private static readonly HashSet<string> RemotePrograms = new(StringComparer.OrdinalIgnoreCase) { "docker", "docker-compose", "podman", "kubectl", "helm", "gh", "adb" };
        private static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase) { "python", "python3", "pythonw", "py", "node", "deno", "bun", "ruby", "perl", "php", "tsx", "ts-node", "lua", "rscript", "osascript" };

        private void Program(string program, List<Word> words, Val? input, string shown)
        {
            _all = true;
            program = program.Trim().Trim('"');
            // A program may do anything in the folder it stands in.
            foreach (string folder in (_state.Folders ?? []).Where(f => !_roots.Any(own => Under(f, own)) && !_context.AllowedOutside(f)))
                Leave(folder, program + " in " + folder);
            if (program.IndexOfAny(['\\', '/', ':']) >= 0 || program is "." or ".." or "~")
                Sink(Known(program), program);
            string name = Regex.Replace(Leaf(program), @"\.(?:exe|cmd|bat|com)\z", "", RegexOptions.IgnoreCase).ToLowerInvariant();
            if (Regex.IsMatch(name, @"\Apython\d[\d.]*\z"))
                name = "python";

            if (RefusedPrograms.Contains(name))
            {
                Refuse(shown, unclear: true);
                return;
            }
            switch (name)
            {
                case "powershell" or "pwsh":
                    PowerShellProgram(name == "pwsh", words, input, shown);
                    return;
                case "cmd":
                    CmdProgram(words, input, shown);
                    return;
                case "bash" or "sh" or "zsh" or "dash" or "ksh" or "fish" or "busybox" or "wsl":
                    PosixProgram(name == "wsl", words, input, shown);
                    return;
                case "git":
                    GitProgram(words, shown);
                    return;
                case "ssh":
                    SshProgram(words);
                    return;
                case "reg":
                    RegProgram(words, shown);
                    return;
                case "cmdkey" or "vaultcmd":
                case "gh" when words.Select(w => w.Value.Texts is [var word] ? word : "?").Where(w => w[0..Math.Min(1, w.Length)] != "-" || w is "-t" or "--show-token").ToList() is ["auth", "token" or "?", ..] or ["auth", "status", "-t" or "--show-token", ..]:
                    Refuse(shown + " (reads saved sign-ins)", closed: true);
                    return;
            }

            bool slash = SlashPrograms.Contains(name), search = SearchPrograms.Contains(name), remote = RemotePrograms.Contains(name), copies = name is "scp" or "sftp" or "rsync";
            bool interprets = Interpreters.Contains(name), hasScript = false, hasPattern = false;
            for (int i = 0; i < words.Count; i++)
            {
                Word word = words[i];
                if (word.Value.Texts == null)
                {
                    Refuse(word.Src, unclear: true);
                    continue;
                }
                foreach (string text in word.Value.Texts)
                {
                    if (interprets && !hasScript)
                    {
                        if (Regex.IsMatch(text, name.StartsWith("py", StringComparison.Ordinal) ? @"\A-[A-Za-z]*c\z" : @"\A(?:-[A-Za-z]*[eEpr]|--eval|--print|eval)\z"))
                        {
                            hasScript = true;
                            if (i + 1 < words.Count)
                                InlineCode(words[++i].Value, words[i].Src, name);
                            break;
                        }
                        if (Regex.IsMatch(text, @"\A(?:-[A-Za-z]{0,2}[ceEpr](?=.{3})|--eval=|--print=)", RegexOptions.Singleline))
                            InlineCode(Known(text), word.Src, name);
                        hasScript |= !text.StartsWith('-') || text == "-m";
                    }
                    if (search && slash && text.StartsWith("/c:", StringComparison.OrdinalIgnoreCase))
                    {
                        hasPattern = true;
                        Text(word);
                        continue;
                    }
                    if (search && (!hasPattern && !text.StartsWith('-') && !(slash && SlashOption.IsMatch(text)) || i > 0 && words[i - 1].Value.Texts is ["-e" or "--regexp"]))
                    {
                        hasPattern = true;
                        Text(word);
                        continue;
                    }
                    if (copies && Regex.IsMatch(text, @"\A(?:[\w.\-]+@)?[\w.\-]{2,}:"))
                        continue;
                    if (remote && (text.StartsWith('/') || i > 0 && words[i - 1].Value.Texts is ["-v" or "--volume" or "--mount"] || text.StartsWith("--volume=", StringComparison.Ordinal) || text.StartsWith("--mount=", StringComparison.Ordinal)))
                    {
                        RemotePath(text, word.Src);
                        continue;
                    }
                    CheckArgument(text, word.Src, slash);
                }
            }
            if (interprets && !hasScript && input != null)
                InlineCode(input, shown, name);
        }

        /// <summary>reg.exe: every key it is given, as the same key through PowerShell.</summary>
        private void RegProgram(List<Word> words, string shown)
        {
            string operation = words.FirstOrDefault()?.Value.Texts is [var first] ? first.ToLowerInvariant() : "?";
            if (operation is "/?" or "?" && words.Count < 2)
                return;
            bool some = false;
            foreach (Word word in words.Skip(1))
            {
                if (word.Value.Texts == null)
                    Refuse(word.Src, unclear: true);
                foreach (string text in word.Value.Texts ?? [])
                {
                    _all = operation != "add" && !(operation == "query" && !words.Any(w => w.Value.Texts?.Any(t => t.Equals("/s", StringComparison.OrdinalIgnoreCase)) == true));
                    string? key = RegistryKey(text, certain: true);
                    some |= key != null;
                    if (key != null)
                        CheckKey(key, operation != "query", shown);
                    else
                        CheckArgument(text, word.Src, slashOptions: true);
                }
            }
            // "reg import" writes whatever the file says.
            if (!some)
                Refuse(shown, unclear: true);
        }

        private bool ExistsAtDriveRoot(string text)
        {
            string first = text.TrimStart('/', '\\').Split('/', '\\', ' ')[0];
            string drive = _root.Length >= 2 && _root[1] == ':' ? _root[..2] : "C:";
            return first.Length == 0 || first is "." or ".." || _context.FolderExists(drive + "\\" + first);
        }

        private void RemotePath(string text, string shown)
        {
            if (text.StartsWith('/'))
            {
                // "/app" is inside the container, but "/:/host" would hand over the whole drive.
                if (text.Contains(':') || ExistsAtDriveRoot(text))
                {
                    if (Resolve(text.Split(':')[0], _root) is { } full)
                        Leave(full, shown);
                    else
                        Refuse(shown, unclear: true);
                }
                return;
            }
            // "F:\project:/app": only the part before the container's path is on this computer.
            foreach (string part in text.Split(','))
            {
                string source = Regex.Replace(part, @"\A(?:--volume=|--mount=)?(?:type|source|src)=|\A--volume=", "");
                if (Regex.IsMatch(source, @"\A(?:target|destination|dst)="))
                    continue;
                source = Regex.Replace(source, @":/[^:]*(?::\w+)?\z", "");
                if (source.IndexOfAny(['/', '\\', '.', '~', ':']) >= 0)
                    Sink(Known(source), shown);
            }
        }

        private static readonly Regex DotDot = new(@"\A\.\.(?:[ .]*[ ][ .]*)?\z", RegexOptions.Compiled);

        /// <summary>True for a text that would leave the folder if a program took it for a path.</summary>
        private static bool Leaves(string text) =>
            text.Length > 0 && (text[0] is '\\' or '/' || text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith(@"~\", StringComparison.Ordinal)
                || Regex.IsMatch(text, @"\A[A-Za-z]:") || text.Split('/', '\\').Any(DotDot.IsMatch));

        /// <summary>An argument of a program whose options are not known: a path as a whole, or one after an option, "=", "@", ":" or ",".</summary>
        private void CheckArgument(string text, string shown, bool slashOptions = false, bool expanded = false)
        {
            Step();
            if (text.Length == 0)
                return;
            if (!expanded && NamedVariable.IsMatch(text))
            {
                // cmd, a .cmd file such as npm, or another PowerShell would put its value there.
                int before = _findings.Count;
                bool unclear = false, places = false;
                string filled = NamedVariable.Replace(text, m =>
                {
                    if (m.Groups["home"].Success)
                        return _context.Home;
                    Val value = m.Groups["part"].Success ? Unknown : Variable("env:" + m.Groups["name"].Value.ToLowerInvariant());
                    unclear |= value.Texts is not [_];
                    string filling = value.Texts is [var one] ? one : "";
                    places |= filling.IndexOfAny(['\\', '/']) >= 0 && !_roots.Any(own => Under(filling.TrimEnd('\\'), own));
                    return filling;
                });
                if (unclear)
                    Refuse(shown, unclear: true);
                CheckArgument(filled, shown, slashOptions, expanded: true);
                if (places && _findings.Count == before)
                    Refuse(shown);
                return;
            }
            int file = text.IndexOf("file:", StringComparison.OrdinalIgnoreCase);
            if (file >= 0 && (file == 0 || !char.IsLetterOrDigit(text[file - 1])))
            {
                string rest = text[(file + 5)..].TrimStart('/', '\\');
                if (rest.IndexOfAny(['%', '?', '#']) >= 0)
                    Refuse(shown, unclear: true);
                else if (rest.Length > 0)
                    CheckPath(rest, false, shown);
                return;
            }
            if (Url.IsMatch(text))
                return;

            string bare = text.Trim('"', '\'');
            if (slashOptions && SlashOption.IsMatch(bare))
            {
                // "/p:Name=value": what follows is looked at below.
            }
            else if (bare.StartsWith('-'))
            {
                // "-I..\x", "-C\x": an option letter with its path glued on.
                Match glued = Regex.Match(bare, @"\A--?[\w\-]*?(?<path>\.\.(?=[\\/]|\z).*|~[\\/].*|(?<=\A-\w{1,3})(?:[\\/]|[A-Za-z]:[\\/]).*)\z", RegexOptions.Singleline);
                if (glued.Success)
                    CheckPath(glued.Groups["path"].Value, false, shown);
            }
            else if (Leaves(bare))
            {
                CheckPath(bare, false, shown);
            }
            else if (bare.IndexOfAny([' ', ':', '\n']) < 0)
            {
                foreach (string folder in _state.Folders ?? [])
                {
                    // Inside by its text; a link on the way may still lead out.
                    if (Resolve(bare, folder) is { } full && !Inside(full))
                        Leave(full, shown);
                }
            }

            for (int i = 0; i < text.Length - 1; i++)
            {
                if (text[i] is not ('=' or '@' or ':' or ',' or ';' or '<' or '"' or '\'' or ' ' or '\n' or '\t' or '('))
                    continue;
                // "C:\x" and "http://x" were handled as a whole, or are below.
                if (text[i] == ':' && (text[i + 1] == '/' && i + 2 < text.Length && text[i + 2] == '/' || i > 0 && char.IsAsciiLetter(text[i - 1]) && (i == 1 || !char.IsLetterOrDigit(text[i - 2]))))
                    continue;
                // The project's own path may have spaces in it.
                int skip = Under(text[(i + 1)..].Replace('/', '\\').Split('"', '\'')[0], _root) ? _root.Length : 0;
                string rest = text.Substring(i + 1, skip) + Regex.Match(text[(i + 1 + skip)..], @"\A[^\s""',;<>|]*").Value;
                // The backslash before a quote belongs to the quote.
                if (!Leaves(rest) || Url.IsMatch(rest) || rest.All(c => c == '\\') && text.ElementAtOrDefault(i + 1 + rest.Length) is '"' or '\'')
                    continue;
                // In running text a "/word" is rarely a path: only when there is such a folder.
                if ((text[i] is ' ' or '\n' or '\t' or '(' || text[i] is '"' or '\'' && text.Contains(' ')) && (rest[0] is '/' or '\\') && !rest.Contains("..", StringComparison.Ordinal) && !rest.StartsWith(@"\\", StringComparison.Ordinal) && !ExistsAtDriveRoot(rest))
                    continue;
                CheckPath(rest, false, shown);
            }
        }

        /// <summary>%NAME% that cmd, or a .cmd file such as npm, would replace.</summary>
        private bool PercentVariable(string text) =>
            Regex.Matches(text, @"%([A-Za-z_][\w()]*)(?::[^%]*)?%").Any(m => Variable("env:" + m.Groups[1].Value.ToLowerInvariant()).Texts is not [""]);

        private void PowerShellProgram(bool core, List<Word> words, Val? input, string shown)
        {
            for (int i = 0; i < words.Count; i++)
            {
                Word word = words[i];
                if (word.Block != null)
                {
                    Later(word.Block);
                    return;
                }
                if (word.Value.Texts is not [var text])
                {
                    Refuse(word.Src, unclear: true);
                    return;
                }
                string option = text.Length > 1 && (text[0] is '-' or '/') ? text[1..].ToLowerInvariant() : "";
                bool Short(string full, int least = 1) => option.Length >= least && full.StartsWith(option, StringComparison.Ordinal);
                if (text == "-")
                    break;
                if (option.Length == 0)
                {
                    if (core)
                        Sink(word.Value, word.Src);
                    else
                        RunText(words.Skip(i).ToList(), here: false);
                    return;
                }
                if (Short("command"))
                {
                    List<Word> rest = words.Skip(i + 1).ToList();
                    if (rest is [{ Value.Texts: ["-"] }])
                        break;
                    if (rest is [{ Block: { } body }, ..])
                        Later(body);
                    else
                        RunText(rest, here: false);
                    return;
                }
                if (Short("file"))
                {
                    if (i + 1 < words.Count)
                        Sink(words[i + 1].Value, words[i + 1].Src);
                    foreach (Word argument in words.Skip(i + 2))
                        SinkArgument(argument.Value, argument.Src);
                    return;
                }
                if (Short("workingdirectory", 2) || option == "wd")
                {
                    if (i + 1 < words.Count)
                        Sink(words[++i].Value, words[i].Src);
                }
                else if (Short("executionpolicy", 2) || option == "ep" || Short("windowstyle") || Short("version") || Short("inputformat") || Short("outputformat") || option is "if" or "of")
                {
                    i++;
                }
                else if (Short("encodedcommand") || option is "ec")
                {
                    Refuse(shown + " (a command in a form nobody can read)", closed: true);
                    return;
                }
                else if (!(Short("noprofile", 3) || Short("noninteractive", 3) || Short("nologo", 3) || Short("noexit", 3) || option is "sta" or "mta" or "help" or "?"))
                {
                    Refuse(shown, unclear: true);
                    return;
                }
            }
            if (input != null)
                RunText([new Word(input, shown)], here: false);
        }

        // ---- cmd

        private void CmdProgram(List<Word> words, Val? input, string shown)
        {
            bool delayed = false;
            for (int i = 0; i < words.Count; i++)
            {
                if (words[i].Value.Texts is not [var text])
                {
                    Refuse(words[i].Src, unclear: true);
                    return;
                }
                Match start = Regex.Match(text, @"\A/[ckr](.*)\z", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (!start.Success)
                {
                    delayed |= text.StartsWith("/v", StringComparison.OrdinalIgnoreCase);
                    if (!text.StartsWith('/'))
                        Refuse(shown, unclear: true);
                    continue;
                }
                var parts = new List<string>();
                if (start.Groups[1].Length > 0)
                    parts.Add(start.Groups[1].Value);
                foreach (Word word in words.Skip(i + 1))
                {
                    if (word.Value.Texts is not [var part] || part.IndexOfAny(Placeholders) >= 0)
                    {
                        Refuse(word.Src, unclear: true);
                        return;
                    }
                    parts.Add(part);
                }
                string line = parts.Count == 1 ? parts[0] : string.Join(' ', parts.Select(p => p.Contains(' ') && !p.Contains('"') ? $"\"{p}\"" : p));
                State outer = _state;
                _state = outer.Copy();
                CmdLine(line, delayed, shown);
                _state = outer;
                return;
            }
            if (input != null)
                Refuse(shown, unclear: true);
        }

        private static readonly HashSet<string> CmdTalk = new(StringComparer.OrdinalIgnoreCase)
        {
            "echo", "rem", "title", "color", "cls", "ver", "exit", "pause", "set", "setlocal", "endlocal", "path", "prompt", "verify", "break", "date", "time", "goto", "popd", "vol"
        };

        private static readonly HashSet<string> CmdWriters = new(StringComparer.OrdinalIgnoreCase) { "del", "erase", "rd", "rmdir", "md", "mkdir", "copy", "move", "ren", "rename", "mklink" };

        private void CmdLine(string line, bool delayed, string shown)
        {
            bool unclear = false;
            line = Regex.Replace(line, @"%([^%\r\n]+)%", m =>
            {
                if (m.Groups[1].Value.Equals("cd", StringComparison.OrdinalIgnoreCase) && _state.Folders is { Count: 1 } standing)
                    return standing.First();
                Val value = Regex.IsMatch(m.Groups[1].Value, @"\A[\w()]+\z") ? Variable("env:" + m.Groups[1].Value.ToLowerInvariant()) : Unknown;
                if (value.Texts is [{ Length: > 0 } text] && text.IndexOfAny(Placeholders) < 0)
                    return text;
                // One that is not set stays as it is written, a name.
                if (value.Texts is [""])
                    return AnyName.ToString();
                unclear = true;
                return "";
            });
            if (unclear || Regex.IsMatch(line, @"%[\w~*%]") || delayed && Regex.IsMatch(line, @"![^!\s]+!"))
            {
                Refuse(shown, unclear: true);
            }

            var words = new List<string>();
            var word = new StringBuilder();
            bool quoted = false, any = false, redirect = false;
            void EndWord()
            {
                if (any && redirect)
                    Sink(Known(word.ToString()), shown, write: true);
                else if (any)
                    words.Add(word.ToString());
                redirect = redirect && !any;
                any = false;
                word.Clear();
            }
            void EndCommand()
            {
                EndWord();
                if (redirect)
                    Refuse(shown, unclear: true);
                redirect = false;
                if (words.Count > 0)
                    CmdCommand([.. words], shown);
                words.Clear();
            }
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    quoted = !quoted;
                    any = true;
                }
                else if (quoted)
                {
                    word.Append(c);
                }
                else if (c == '^')
                {
                    if (++i < line.Length)
                        word.Append(line[i]);
                    any = true;
                }
                else if (c is '&' or '|' or '(' or ')' or '\n' or '\r')
                {
                    EndCommand();
                }
                else if (c is '<' or '>')
                {
                    EndWord();
                    while (i + 1 < line.Length && line[i + 1] == '>')
                        i++;
                    if (i + 1 < line.Length && line[i + 1] == '&')
                        i += 2;
                    else
                        redirect = true;
                }
                else if (c is ' ' or '\t' or ',' or ';' or '=')
                {
                    EndWord();
                }
                else
                {
                    word.Append(c);
                    any = true;
                }
            }
            EndCommand();
        }

        private void CmdCommand(List<string> words, string shown)
        {
            string name = words[0].TrimStart('@');
            // "cd..", "cd\x" and "type\x" need no space.
            if (Regex.Match(name, @"\A(cd|chdir|md|mkdir|rd|rmdir|dir|type|del|erase|copy|move|ren|rename|pushd|start|call|echo)([.\\/].*)\z", RegexOptions.IgnoreCase) is { Success: true } glued)
            {
                name = glued.Groups[1].Value;
                words.Insert(1, glued.Groups[2].Value);
            }
            List<string> rest = words.Skip(1).ToList();
            name = Regex.Replace(name, @"\.exe\z", "", RegexOptions.IgnoreCase).ToLowerInvariant();
            if (name.Length == 0 || CmdTalk.Contains(name))
                return;
            if (name.IndexOfAny(Placeholders) >= 0)
            {
                Refuse(shown, unclear: true);
                return;
            }
            _all = name is not ("cd" or "chdir" or "pushd" or "type" or "copy" or "md" or "mkdir" or "dir" or "if") || rest.Any(r => r.Contains("/s", StringComparison.OrdinalIgnoreCase));
            switch (name)
            {
                case "for" or "assoc" or "ftype":
                    Refuse(shown, unclear: true);
                    return;
                case "call":
                    if (rest.Count > 0)
                        CmdCommand(rest, shown);
                    return;
                case "else":
                    if (rest.Count > 0)
                        CmdCommand(rest, shown);
                    return;
                case "if":
                {
                    string At(int i) => i < rest.Count ? rest[i].ToLowerInvariant() : "";
                    int at = 0;
                    while (At(at) is "/i" or "not")
                        at++;
                    if (At(at) == "exist" && at + 1 < rest.Count)
                        Sink(Known(rest[at + 1]), shown);
                    // "exist x", "a==b" (two words here) or "a equ b".
                    at += At(at) is "exist" or "defined" or "errorlevel" or "cmdextversion" ? 2 : At(at + 1) is "equ" or "neq" or "lss" or "leq" or "gtr" or "geq" ? 3 : 2;
                    if (at < rest.Count)
                        CmdCommand(rest.Skip(at).ToList(), shown);
                    return;
                }
                case "start":
                    while (rest.Count > 0 && (rest[0].StartsWith('/') || rest[0].Contains(' ') || rest[0].Length == 0))
                    {
                        if (rest[0].StartsWith("/d", StringComparison.OrdinalIgnoreCase))
                        {
                            CheckArgument(rest[0].Length > 2 ? rest[0][2..] : rest.ElementAtOrDefault(1) ?? "", shown);
                            if (rest[0].Length == 2 && rest.Count > 1)
                                rest.RemoveAt(1);
                        }
                        rest.RemoveAt(0);
                    }
                    if (rest.Count > 0 && !Url.IsMatch(rest[0]))
                        CmdCommand(rest, shown);
                    return;
                case "cd" or "chdir" or "pushd":
                    string target = string.Join(' ', rest.Where(r => !r.Equals("/d", StringComparison.OrdinalIgnoreCase)));
                    if (target.Length > 0)
                    {
                        Sink(Known(target), shown);
                        MoveTo(Known(target));
                    }
                    return;
                case "dir" or "type":
                case not null when CmdWriters.Contains(name):
                    foreach (string argument in rest)
                    {
                        // A builtin cuts options off a word: "dir/s\x" is not one it can be sure about.
                        if (SlashOption.IsMatch(argument) && !argument.Contains('\\') && argument.LastIndexOf('/') == 0)
                            continue;
                        if (argument.Contains('/') && Regex.Match(argument, @"\A((?:/[A-Za-z\-:]+)+)(.*)\z") is { Success: true } options)
                        {
                            if (options.Groups[2].Length > 0)
                                Sink(Known(options.Groups[2].Value), shown, CmdWriters.Contains(name));
                            continue;
                        }
                        // "copy a+b c" joins files.
                        foreach (string part in name == "copy" ? argument.Split('+') : [argument])
                            Sink(Known(part), shown, CmdWriters.Contains(name));
                    }
                    return;
            }
            Program(name, rest.Select(r => new Word(Known(r), shown)).ToList(), null, shown);
        }

        // ---- other shells and languages

        private void PosixProgram(bool wsl, List<Word> words, Val? input, string shown)
        {
            if (words.Count == 0 && input != null)
            {
                Refuse(shown, unclear: true);
                return;
            }
            bool script = wsl;
            foreach (Word word in words)
            {
                if (word.Value.Texts == null)
                {
                    Refuse(word.Src, unclear: true);
                    continue;
                }
                foreach (string text in word.Value.Texts)
                {
                    if (script)
                        PosixText(text, word.Src);
                    else
                        CheckArgument(text, word.Src);
                    if (Regex.IsMatch(text, @"\A-[A-Za-z]*[cs]\z"))
                        script = true;
                }
            }
        }

        /// <summary>
        /// Text for bash or sh. Only plain commands pass: a variable, an escape, a rooted path or a step up is refused,
        /// because this side does not follow that language.
        /// </summary>
        private void PosixText(string text, string shown)
        {
            // "for f in a b; do ... $f ...; done": once with each name.
            if (Regex.Match(text, @"\bfor\s+(\w+)\s+in\s+([^;$`\\\n'""]+)[;\n]\s*do\b") is { Success: true } loop && !Regex.IsMatch(text, $@"(?<![\w$]){loop.Groups[1].Value}=|\bread\b"))
            {
                string without = text.Remove(loop.Index, loop.Length).Insert(loop.Index, "true; ");
                string[] items = loop.Groups[2].Value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                foreach (string item in items.Take(MaxTexts))
                    PosixText(item + " ; " + Regex.Replace(without, $@"\$(?:{loop.Groups[1].Value}\b|\{{{loop.Groups[1].Value}\}})", item.Replace("$", "$$")), shown);
                if (items.Length <= MaxTexts)
                    return;
            }
            string plain = Regex.Replace(text, @"https?://[^\s'""]*", "");
            if (text.IndexOfAny(Placeholders) >= 0 || plain.IndexOfAny(['$', '`', '\\']) >= 0
                || plain.Contains('{') && Regex.IsMatch(plain, @"[,.]") || Regex.IsMatch(plain, @"(?:\A|[\s;&|(])(?:cd|pushd|popd)\s*(?:\z|[;&|)\n]|-)|\b(?:eval|exec|source|alias|powershell|pwsh|cmd|wsl)\b")
                || CodeInCommand.LeadsAnywhere(plain, python: true))
            {
                Refuse(shown, unclear: true);
                return;
            }
            // Quotes can stand anywhere inside a word there.
            foreach (string word in Regex.Split(plain.Replace("'", "").Replace("\"", ""), @"[\s;&|()<>=,:{}]+"))
            {
                if (word == "/dev/null")
                    continue;
                if (word.StartsWith('/') || word.StartsWith('~') || word.Split('/').Contains("..") || Regex.IsMatch(word, @"(?:\A|/)\.?[?*\[]\.?(?:/|\z)|(?:\A|/)\.[?*\[]"))
                {
                    // "/mnt/c/x" and "/c/x" are C:\x.
                    string there = Regex.Replace(word, @"\A(?:/mnt)?/([A-Za-z])(?=/|\z)", "$1:");
                    if (there.Length > 1 && there[1] == ':' && Normalize(there) is { } full)
                    {
                        if (!_roots.Any(own => Under(full, own)))
                            Leave(full, shown);
                        else
                            Refuse(shown);
                    }
                    else if (word.TrimEnd('/') is "~" or "")
                        Leave(word[0] == '~' ? _context.Home : Normalize(_root[..2]) ?? _context.Home, shown);
                    else
                        Refuse(shown);
                }
            }
        }

        /// <summary>
        /// Code given on the command line. Like a script in the project it can do anything, so this only stops what
        /// plainly names a place outside: the home folder, a rooted path, a step up, or text that hides one.
        /// </summary>
        private void InlineCode(Val code, string shown, string language = "")
        {
            if (code.Texts == null)
            {
                Refuse(shown, unclear: true);
                return;
            }
            bool python = language.StartsWith("py", StringComparison.Ordinal);
            foreach (string given in code.Texts)
            {
                string text = CodeInCommand.Plain(given, _context.Temp != null);
                if (CodeInCommand.Packed.IsMatch(text))
                    Refuse(shown + " (text in a form nobody can read)", closed: true);
                if (text.IndexOfAny(Placeholders) >= 0 || CodeInCommand.LeadsAnywhere(text, python) || HomeInText.IsMatch(text) || PercentVariable(text))
                    Refuse(shown, unclear: true);
                if (Regex.IsMatch(text, @"['""]~['""]|(?<![.\w])\.\.(?=[\\/'""])"))
                    Refuse(shown);
                if (Regex.IsMatch(text, @"['""]~['""]") && !Regex.IsMatch(text, @"['""]~['""]\s*,"))
                    Leave(_context.Home, shown);
                foreach (Match path in Regex.Matches(text, @"(?<=['""`\s])(?:[A-Za-z]:[\\/]|[\\/])[^'""`\r\n]*"))
                {
                    string value = path.Value.Replace(@"\\", @"\");
                    // Outside a text a slash divides.
                    if (python && value[0] == '/' && !CodeInCommand.InText(text, path.Index))
                        continue;
                    // "/api" or "\d+" in code is seldom a path: only when there is such a folder, or it names a server.
                    bool drive = value.Length > 1 && value[1] == ':';
                    if (!drive && value.Length < 2 || !drive && !path.Value.StartsWith(@"\\\\", StringComparison.Ordinal) && !ExistsAtDriveRoot(value))
                        continue;
                    CheckPath(value, false, shown);
                }
            }
        }

        private void SshProgram(List<Word> words)
        {
            bool host = false;
            for (int i = 0; i < words.Count; i++)
            {
                if (words[i].Value.Texts is not [var text])
                {
                    Refuse(words[i].Src, unclear: true);
                    return;
                }
                if (!text.StartsWith('-'))
                {
                    // The host, and after it a command that runs there, not here.
                    if (host)
                        return;
                    host = true;
                    continue;
                }
                string value = text.Length > 2 ? text[2..] : "";
                if (text.Length == 2 && "bcDEeFIiJLlmOopQRSWw".Contains(text[1]) && i + 1 < words.Count)
                {
                    if (words[++i].Value.Texts is not [var next])
                    {
                        Refuse(words[i].Src, unclear: true);
                        return;
                    }
                    value = next;
                }
                if (text.Length > 1 && text[1] == 'o' && value.Contains("command", StringComparison.OrdinalIgnoreCase))
                    Refuse(words[i].Src, unclear: true);
                else if (text.Length > 1 && (text[1] is 'i' or 'F' or 'E' or 'S' or 'I' or 'o'))
                    CheckArgument(value, words[i].Src);
            }
        }

        private static readonly Regex GitRunsText = new(
            @"\A(?:alias\.|core\.(?:pager|editor|sshcommand|hookspath|fsmonitor|worktree|gitproxy|askpass)|sequence\.editor|include|[\w.\-]+\.(?:command|cmd|program|helper|path|textconv|clean|smudge|process|driver)(?:=|\z))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Settings that never hold a password, token or program.
        private static readonly Regex OpenGitSettings = new(
            @"\A(?:user\.(?:name|email)|init\.defaultbranch|core\.(?:autocrlf|eol|longpaths|filemode|ignorecase|symlinks|quotepath|safecrlf|fscache)|pull\.(?:rebase|ff)|push\.(?:default|autosetupremote)|fetch\.prune|merge\.(?:ff|conflictstyle)|color\.\w+|rebase\.autostash|(?:commit|tag)\.gpgsign|gpg\.format)\z",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>True for reading one such setting: "git config --global user.name", with or without --get.</summary>
        internal static bool ReadsOpenGitSetting(IReadOnlyList<string?> words)
        {
            int at = words.ToList().IndexOf("config");
            List<string?> rest = words.Skip(at + 1).ToList();
            List<string?> named = rest.Where(w => w == null || !w.StartsWith('-')).ToList();
            if (named is ["get", ..])
                named.RemoveAt(0);
            return at == 0 && named is [{ } key] && OpenGitSettings.IsMatch(key) && rest.All(w => w == null || !w.StartsWith('-') || w is "--global" or "--system" or "--get" or "--get-all" or "--show-origin" or "--null" or "-z");
        }

        private void GitProgram(List<Word> words, string shown)
        {
            var known = words.Select(w => w.Value.Texts is [var text] ? text : null).ToList();
            bool config = known.Contains("config");
            if (known.Where((word, i) => word is not ['-', ..] && (i == 0 || known[i - 1] is not ("-c" or "-C"))).FirstOrDefault()?.StartsWith("credential", StringComparison.OrdinalIgnoreCase) == true)
            {
                Refuse(shown + " (reads saved sign-ins)", closed: true);
                return;
            }
            if (config && ReadsOpenGitSetting(known))
                return;
            if (config && (known.Contains("--global") || known.Contains("--system")))
                Refuse(shown, path: known.Contains("--global") ? _context.Home + @"\.gitconfig" : "the git settings of this computer");
            for (int i = 0; i < words.Count; i++)
            {
                string before = i > 0 ? known[i - 1] ?? "" : "";
                // A message or a search text is never a path.
                if (Regex.IsMatch(before, @"\A(?:-[a-z]*m|--message|--grep|--author|--date|-S|-G|--format|--pretty)\z"))
                {
                    if (words[i].Value.Texts != null)
                        Text(words[i]);
                    continue;
                }
                if (words[i].Value.Texts == null)
                {
                    Refuse(words[i].Src, unclear: true);
                    continue;
                }
                foreach (string text in words[i].Value.Texts!)
                {
                    if (Regex.IsMatch(text, @"\A(?:--message=|--grep=|--author=|--date=|--format=|--pretty=|-m.)", RegexOptions.Singleline))
                        continue;
                    if (config && (text is "--edit" or "-e"))
                        Refuse(shown, unclear: true);
                    bool runs = ((before is "-c" or "--config-env" or "--config") || config) && GitRunsText.IsMatch(text)
                        || (before is "foreach" or "-x" or "--exec" or "--upload-pack" or "--receive-pack")
                        || before == "-u" && known.Contains("clone")
                        || Regex.IsMatch(text, @"\A--(?:upload-pack|receive-pack|exec|config|template)=");
                    if (runs)
                        Refuse(shown, unclear: true);
                    if (text.StartsWith('!'))
                        PosixText(text[1..], words[i].Src);
                    CheckArgument(text, words[i].Src);
                }
            }
        }
    }
}
