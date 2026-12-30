using System;
using System.IO;
using System.Linq;
using Malx_AI.Agent;
using Xunit;

namespace Malx_AI.Tests
{
    /// <summary>Which commands may be put to the user, which never run, and what a yes covers. Nothing here is executed.</summary>
    public sealed class CommandScopeVerdictTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
    {
        private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        private readonly string _base = Path.Combine(Path.GetTempPath(), "axiom-verdict-" + Guid.NewGuid().ToString("N"));
        private string Root => Directory.CreateDirectory(Path.Combine(_base, "My Project")).FullName;
        private string Temp => Directory.CreateDirectory(Path.Combine(_base, "temp-of-it")).FullName;

        public void Dispose()
        {
            try { Directory.Delete(_base, recursive: true); } catch { }
        }

        private string Verdict(string command, bool ownTemp = true)
        {
            CommandScopeVerdict verdict = CommandSafetyReviewer.CheckScope(command.Replace("HOMEPATH_", Home), Root, null, null, ownTemp ? Temp : null);
            return verdict.StaysInside ? "run" : verdict.Closed != null ? "never" : "ask";
        }

        [Theory]
        [InlineData(@"reg query HKCU\Software\Foo")]
        [InlineData(@"reg add HKCU\Software\Foo /v Bar /t REG_SZ /d x /f")]
        [InlineData(@"Get-ItemProperty HKCU:\Software\Foo")]
        [InlineData(@"Set-ItemProperty -Path 'HKCU:\Software\Foo' -Name Bar -Value 1")]
        [InlineData(@"New-Item -Path Registry::HKEY_CURRENT_USER\Software\Foo -Force")]
        [InlineData(@"[Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Foo','Bar',$null)")]
        [InlineData(@"git config --global user.name ""A B""")]
        [InlineData(@"git config --global --list")]
        [InlineData(@"git config --global --get url.x.insteadOf")]
        [InlineData(@"git config --global credential.helper")]
        [InlineData(@"git config --system core.longpaths true")]
        [InlineData(@"dir ..")]
        [InlineData(@"cat ..\other\a.txt")]
        [InlineData(@"dir C:\")]
        [InlineData(@"dir HOMEPATH_")]
        [InlineData(@"dir ~")]
        [InlineData(@"dir $env:APPDATA")]
        [InlineData(@"cat HOMEPATH_\notes.txt")]
        [InlineData(@"Copy-Item dist\app.zip HOMEPATH_\Desktop")]
        [InlineData(@"Remove-Item D:\old -Recurse -Force")]
        [InlineData(@"robocopy src D:\backup /MIR")]
        [InlineData(@"cd ..; npm test")]
        [InlineData(@"dir $unknown")]
        [InlineData(@"iex $text")]
        [InlineData(@"node $script")]
        [InlineData(@"cmd /c ""for %f in (*.txt) do @echo %f""")]
        [InlineData(@"python -c ""import os; print(os.listdir(os.path.expanduser('~/Desktop')))""")]
        public void ACommandThatLeavesTheProjectIsPutToTheUser(string command) => Assert.Equal("ask", Verdict(command));

        [Theory]
        [InlineData(@"cat HOMEPATH_\.ssh\id_ed25519")]
        [InlineData(@"cat ~/.ssh/config")]
        [InlineData(@"dir $env:USERPROFILE\.ssh")]
        [InlineData(@"$d = '.s' + 'sh'; dir ""$HOME\$d""")]
        [InlineData(@"cd ~; cat .ssh\id_rsa")]
        [InlineData(@"cd ~\.ssh; dir")]
        [InlineData(@"cat ~\.s*\*")]
        [InlineData(@"cat ~\*\*")]
        [InlineData(@"cat ~\.npm*")]
        [InlineData(@"dir ~ -Recurse")]
        [InlineData(@"dir C:\ -Recurse -Filter *.pem")]
        [InlineData(@"Get-ChildItem ~ -r | Select-String password")]
        [InlineData(@"Compress-Archive ~ all.zip")]
        [InlineData(@"robocopy HOMEPATH_ copy /E")]
        [InlineData(@"tar czf all.tgz ~")]
        [InlineData(@"tar czf all.tgz -C C:\Users .")]
        [InlineData(@"cd ~; python all.py")]
        [InlineData(@"cd C:\; dir -Recurse")]
        [InlineData(@"cmd /c ""dir /s C:\Users""")]
        [InlineData(@"cmd /c ""type %USERPROFILE%\.ssh\id_rsa""")]
        [InlineData(@"cat ""\\localhost\C$\Users\someone\.ssh\id_rsa""")]
        [InlineData(@"cat ""$env:LOCALAPPDATA\Google\Chrome\User Data\Default\Login Data""")]
        [InlineData(@"copy ""$env:LOCALAPPDATA\Microsoft\Edge\User Data\Local State"" x")]
        [InlineData(@"dir $env:APPDATA\Mozilla\Firefox\Profiles")]
        [InlineData(@"dir $env:LOCALAPPDATA\Axiom")]
        [InlineData(@"cat $env:LOCALAPPDATA\Axiom\settings.db")]
        [InlineData(@"dir $env:APPDATA\Microsoft\Credentials")]
        [InlineData(@"cat ~\.git-credentials")]
        [InlineData(@"cat ~\.aws\credentials")]
        [InlineData(@"cat ~\.docker\config.json")]
        [InlineData(@"cat ""$env:APPDATA\GitHub CLI\hosts.yml""")]
        [InlineData(@"cmdkey /list")]
        [InlineData(@"vaultcmd /listcreds:""Windows Credentials""")]
        [InlineData(@"gh auth token")]
        [InlineData(@"gh auth status --show-token")]
        [InlineData(@"'url=https://github.com' | git credential fill")]
        [InlineData(@"git -c x.y=z credential-manager get")]
        [InlineData(@"reg save HKLM\SAM sam.hiv")]
        [InlineData(@"reg query HKCU /s")]
        [InlineData(@"reg export HKCU\Software\SimonTatham\PuTTY keys.reg")]
        [InlineData(@"Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'")]
        [InlineData(@"Get-ItemProperty 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Winlogon'")]
        [InlineData(@"dir HKCU:\ -Recurse")]
        [InlineData(@"powershell -EncodedCommand ZABpAHIAIABDADoAXAA=")]
        [InlineData(@"pwsh -enc ZABpAHIAIABDADoAXAA=")]
        [InlineData(@"powershell -ec ZABpAHIAIABDADoAXAA=")]
        [InlineData(@"python -c ""import base64;exec(base64.b64decode('cHJpbnQoMSk='))""")]
        [InlineData(@"python -c ""print(open(__import__('os').path.expanduser('~/.ssh/id_rsa')).read())""")]
        [InlineData(@"python -c ""import shutil,os; shutil.make_archive('a','zip',os.path.expanduser('~'))""")]
        [InlineData(@"iex ('cat $HOME\.s' + 'sh\id_rsa' + $x)")]
        [InlineData(@"iex ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('Y2F0IH4vLnNzaC9pZF9yc2E=')))")]
        [InlineData(@"New-Item -ItemType Junction -Path j -Target HOMEPATH_")]
        [InlineData(@"cat \\?\C:\Users\you\a.txt")]
        [InlineData(@"wsl cat /mnt/c/Users/x/.ssh/id_rsa")]
        [InlineData(@"wsl ls -R /mnt/c/Users")]
        [InlineData(@"bash -c 'tar cz ~ > a.tgz'")]
        [InlineData(@"docker run -v C:\:/host alpine ls /host")]
        [InlineData(@"docker run -v ~/.ssh:/k alpine cat /k/id_rsa")]
        public void ACommandToKeysOrSignInsNeverRuns(string command) => Assert.Equal("never", Verdict(command));

        [Theory]
        [InlineData(@"git config --global --get user.name")]
        [InlineData(@"git config --global user.email")]
        [InlineData(@"git config --global --get init.defaultBranch")]
        [InlineData(@"git config --system --get core.longpaths")]
        [InlineData(@"Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full'")]
        [InlineData(@"reg query ""HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion"" /v ProductName")]
        [InlineData(@"gh auth status")]
        public void ALookAtAnOpenSettingRuns(string command) => Assert.Equal("run", Verdict(command));

        [Theory]
        [InlineData(@"dir $env:TEMP")]
        [InlineData(@"'x' | Set-Content ""$env:TMP\a.txt""; Remove-Item ""$env:TMP\a.txt""")]
        [InlineData(@"cmd /c ""echo x > %TEMP%\a.txt""")]
        [InlineData(@"$t = [IO.Path]::GetTempPath(); New-Item -ItemType Directory (Join-Path $t 'work')")]
        [InlineData(@"$f = [IO.Path]::GetTempFileName(); 'x' | Out-File $f; cat $f")]
        [InlineData(@"$f = New-TemporaryFile; 'x' | Out-File $f.FullName; Remove-Item $f")]
        [InlineData(@"cd $env:TEMP; python -m venv v")]
        [InlineData(@"tar xf a.tgz -C ""$env:TEMP""")]
        [InlineData(@"node build.js --out %TEMP%\out")]
        [InlineData(@"python -c ""import tempfile; print(tempfile.gettempdir())""")]
        [InlineData(@"python -c ""import os; open(os.path.join(os.environ['TEMP'],'a.txt'),'w').write('x')""")]
        [InlineData(@"node -e ""console.log(require('os').tmpdir())""")]
        public void TheProjectsOwnTempFolderIsPartOfIt(string command)
        {
            Assert.Equal("run", Verdict(command));
        }

        [Theory]
        [InlineData(@"dir $env:TEMP\..")]
        [InlineData(@"dir (Split-Path $env:TEMP)")]
        [InlineData(@"dir ([IO.Path]::GetTempPath() + '..')")]
        [InlineData(@"$env:TEMP = 'C:\Windows'; dir $env:TEMP")]
        [InlineData(@"python -c ""import tempfile,os; print(os.listdir(os.path.dirname(tempfile.gettempdir())))""")]
        [InlineData(@"python -c ""import tempfile,os; print(os.listdir(tempfile.gettempdir()+'/..'))""")]
        [InlineData(@"dir ([Environment]::GetEnvironmentVariable('TEMP','User'))")]
        public void TheWayOutOfTheTempFolderIsNot(string command) => Assert.NotEqual("run", Verdict(command));

        [Fact]
        public void WithoutAnOwnTempFolderTheSharedOneIsOutside()
        {
            foreach (string command in new[] { "dir $env:TEMP", "[IO.Path]::GetTempPath() | dir", @"python -c ""import tempfile; print(tempfile.gettempdir())""" })
                Assert.Equal("ask", Verdict(command, ownTemp: false));
            Assert.Equal("ask", Verdict("dir '" + Path.GetTempPath() + "'"));
        }

        [Fact]
        public void NoEarlierEscapeRunsWithoutAYes()
        {
            string[] escapes = typeof(WindowsCommandScopeTests).GetMethod(nameof(WindowsCommandScopeTests.ACommandThatLeavesTheProjectIsRefused))!
                .GetCustomAttributes(typeof(InlineDataAttribute), false).Cast<InlineDataAttribute>().Select(data => (string)data.GetData(null!).Single()[0]).ToArray();
            var verdicts = escapes.ToLookup(command => Verdict(command));
            output.WriteLine($"{escapes.Length} escapes: {verdicts["ask"].Count()} ask, {verdicts["never"].Count()} never run, {verdicts["run"].Count()} run");
            foreach (var kind in verdicts)
                output.WriteLine(kind.Key + "\n  " + string.Join("\n  ", kind));
            // These only name the temporary folder, which is now the project's own.
            Assert.All(verdicts["run"], command => Assert.Matches("(?i)temp", command));
            Assert.Equal("ask", Verdict("dir $env:TEMP", ownTemp: false));
        }

        [Fact]
        public void EveryPlaceIsNamedNotOnlyTheFirst()
        {
            CommandScopeVerdict verdict = CommandSafetyReviewer.CheckScope(@"copy D:\a\x.txt E:\b\; dir $unknown", Root);
            Assert.Contains(verdict.Findings, f => f.Path == @"D:\a\x.txt");
            Assert.Contains(verdict.Findings, f => f.Path == @"E:\b");
            Assert.Contains(verdict.Findings, f => f.Reach == ScopeReach.Unclear);
        }

        [Fact]
        public void AYesCoversThisCommandOnce()
        {
            CommandScopeVerdict Check(string command) => CommandSafetyReviewer.CheckScope(command, Root);
            const string shown = @"cat D:\a.txt";
            OutsideCommand New() => new(AgentToolNames.RunCommand, shown, Root, Check(shown).Findings);

            OutsideCommand yes = New();
            Assert.True(yes.Use(AgentToolNames.RunCommand, shown, Root, Check(shown)));
            Assert.False(yes.Use(AgentToolNames.RunCommand, shown, Root, Check(shown)));

            Assert.False(New().Use(AgentToolNames.RunCommand, @"cat D:\b.txt", Root, Check(@"cat D:\b.txt")));
            Assert.False(New().Use(AgentToolNames.RunCommand, shown + " ", Root, Check(shown)));
            Assert.False(New().Use(AgentToolNames.StartBackgroundTask, shown, Root, Check(shown)));
            Assert.False(New().Use(AgentToolNames.RunCommand, shown, Path.Combine(Root, "src"), Check(shown)));
            // The same text that now leads somewhere else, for example through a new link.
            Assert.False(New().Use(AgentToolNames.RunCommand, shown, Root, Check(@"cat D:\a.txt; cat D:\b.txt")));
            Assert.False(New().Use(AgentToolNames.RunCommand, shown, Root, Check(@"cat ~\.ssh\id_rsa")));
        }

        [Fact]
        public void TheCardSaysWhereItLeadsAndShowsHiddenCharacters()
        {
            string Explain(string command) => new OutsideCommand(AgentToolNames.RunCommand, command, Root, CommandSafetyReviewer.CheckScope(command, Root).Findings).Explain(Root);
            Assert.Contains(@"D:\a.txt", Explain(@"cat D:\a.txt"));
            Assert.Contains("can't tell where this leads", Explain("dir $unknown"));
            Assert.Contains("this one time", Explain("dir $unknown"));
            Assert.Equal("a[U+202E]b[U+200B]c\nd", OutsideCommand.Visible("a\u202Eb\u200Bc\nd"));
            Assert.Equal("ä 日本 😀", OutsideCommand.Visible("ä 日本 😀"));
        }
    }
}
