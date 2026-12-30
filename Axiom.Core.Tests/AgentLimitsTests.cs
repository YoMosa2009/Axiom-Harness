using System.Diagnostics;
using Malx_AI;
using Malx_AI.Agent;
using Malx_AI.ComputerUse;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>Limits that a slightly different spelling, a link or another language must not get around.</summary>
public sealed class AgentLimitsTests : IDisposable
{
    private readonly string _base = Directory.CreateTempSubdirectory("axiom-limits-").FullName, _project, _outside; // Search skips a "bin" folder, where the other tests work.

    public AgentLimitsTests()
    {
        _project = Path.Combine(_base, "proj");
        _outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(_project);
        Directory.CreateDirectory(_outside);
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "private words");
    }

    public void Dispose()
    {
        // Git's own files are read-only.
        foreach (string file in Directory.EnumerateFiles(_base, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_base, recursive: true);
    }

    [Theory]
    [InlineData("git push origin main")]
    [InlineData("git -C sub push")]
    [InlineData("git -c a.b=c push origin main")]
    [InlineData("git --no-pager push")]
    [InlineData("git --git-dir=x/.git push")]
    [InlineData("git  \"push\" origin")]
    [InlineData("git 'push'")]
    [InlineData("git.exe push")]
    [InlineData("& git push")]
    [InlineData("& 'git' push")]
    [InlineData("& \"C:\\Program Files\\Git\\cmd\\git.exe\" push")]
    [InlineData("gi`t pu`sh")]
    [InlineData("cmd /c \"git push\"")]
    [InlineData("cmd /c git pu^sh")]
    [InlineData("dotnet build; git push")]
    [InlineData("if ($true) { git push }")]
    [InlineData("$(git push)")]
    [InlineData("$a = 'push'; git $a")]
    [InlineData("git @args")]
    [InlineData("git ('pu' + 'sh')")]
    [InlineData("$g = 'git'; & $g push")]
    [InlineData("Set-Alias g git; g push")]
    [InlineData("git -c alias.x=push x")]
    [InlineData("git config alias.x push")]
    [InlineData("Start-Process git -ArgumentList 'push origin main'")]
    [InlineData("Start-Process git -ArgumentList 'push','origin'")]
    [InlineData("python -c \"import subprocess; subprocess.run(['git','push'])\"")]
    [InlineData("$env:GIT_CONFIG_COUNT = 0; python send.py")]
    [InlineData("git reset --hard")]
    [InlineData("git -C sub reset --hard HEAD~1")]
    [InlineData("git clean -xdf")]
    [InlineData("git branch -D old")]
    [InlineData("git checkout -- .")]
    [InlineData("git stash drop")]
    public void ARiskyGitCommandIsFoundHoweverItIsWritten(string command) => Assert.True(GitCommands.FindsRisky(command));

    [Theory]
    [InlineData("git status")]
    [InlineData("git -C sub status")]
    [InlineData("git log --oneline -5; git diff")]
    [InlineData("git commit -m \"push the button\"")]
    [InlineData("git commit -m 'explain git push'")]
    [InlineData("git add .; git commit -m x")]
    [InlineData("git checkout -b feature/push")]
    [InlineData("git log --grep push")]
    [InlineData("git reset HEAD a.txt")]
    [InlineData("git branch -d merged")]
    [InlineData("git clean -n")]
    [InlineData("git stash push -m wip")]
    [InlineData("git config --get alias.x")]
    [InlineData("echo 'git push'")]
    [InlineData("Select-String 'git push' README.md")]
    [InlineData("npm run build")]
    public void AnOrdinaryGitCommandIsNot(string command) => Assert.False(GitCommands.FindsRisky(command));

    [Fact]
    public void AutoReviewDeclinesTheHiddenPushAndMarksTheRest()
    {
        AgentScope scope = AgentScope.Folder(_project);
        AgentPermissionDecision Decide(string command) => CommandSafetyReviewer.Evaluate(
            new AgentToolCall(AgentToolNames.RunCommand, new Dictionary<string, string> { ["command"] = command }), scope, CommandReviewMode.AutoReview);

        Assert.Equal(AgentPermission.Deny, Decide("git -c a.b=c push origin main").Permission);
        AgentPermissionDecision build = Decide("dotnet build");
        Assert.Equal(AgentPermission.Allow, build.Permission);
        Assert.True(build.NoPush);
    }

    [Fact]
    public async Task APushHiddenInAScriptFailsUnlessSomebodyAllowedIt()
    {
        await Git(_base, "init", "-q", "--bare", "remote.git");
        await Git(_project, "init", "-q");
        await Git(_project, "-c", "user.name=x", "-c", "user.email=x@example.invalid", "commit", "-q", "--allow-empty", "-m", "x");
        string remote = Path.Combine(_base, "remote.git");

        Assert.NotEqual(0, await Git(_project, block: true, "push", "-q", remote, "HEAD:refs/heads/a"));
        Assert.False(File.Exists(Path.Combine(remote, "refs", "heads", "a")));
        Assert.Equal(0, await Git(_project, "push", "-q", remote, "HEAD:refs/heads/a"));
        Assert.True(File.Exists(Path.Combine(remote, "refs", "heads", "a")));
        Assert.Equal(0, await Git(_project, block: true, "fetch", "-q", remote, "a"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACommandNobodyWasAskedAboutCannotPush(bool noPush)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Off Windows the shell needs its sandbox; the Linux run covers it in SandboxTests.");
        var call = new AgentToolCall(AgentToolNames.RunCommand, new Dictionary<string, string> { ["command"] = "'count=' + $env:GIT_CONFIG_COUNT" }) { NoPush = noPush };
        AgentToolResult result = await new AgentToolExecutor(AgentScope.Folder(_project)).ExecuteAsync(call, TestContext.Current.CancellationToken);
        Assert.Equal(noPush, result.Output.Contains("count=1"));
    }

    private static Task<int> Git(string folder, params string[] arguments) => Git(folder, false, arguments);

    private static async Task<int> Git(string folder, bool block, params string[] arguments)
    {
        var start = new ProcessStartInfo("git", arguments) { WorkingDirectory = folder, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        if (block)
            GitCommands.BlockPush(start);
        using Process process = Process.Start(start)!;
        await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    [Fact]
    public async Task FileToolsDoNotFollowALinkOutOfTheProject()
    {
        string way = Path.Combine(_project, "way");
        if (OperatingSystem.IsWindows())
        {
            using Process made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{way}\" \"{_outside}\"") { CreateNoWindow = true })!;
            await made.WaitForExitAsync();
        }
        else
            Directory.CreateSymbolicLink(way, _outside);
        Directory.CreateDirectory(Path.Combine(_project, "real"));
        File.WriteAllText(Path.Combine(_project, "real", "a.cs"), "class Inside { }");
        File.WriteAllText(Path.Combine(_outside, "b.cs"), "class Hidden { }");
        AgentScope scope = AgentScope.Folder(_project);
        var tools = new AgentToolExecutor(scope);
        Task<AgentToolResult> Use(string tool, params (string, string)[] arguments)
            => tools.ExecuteAsync(new AgentToolCall(tool, arguments.ToDictionary(a => a.Item1, a => a.Item2)), TestContext.Current.CancellationToken);
        try
        {
            Assert.True(scope.Allows(Path.Combine(_project, "real", "a.cs")));
            Assert.True(scope.Allows(Path.Combine(_project, "not", "there", "yet.txt")));
            Assert.False(scope.Allows(Path.Combine(way, "secret.txt")));
            Assert.False(scope.Allows(Path.Combine(way, "new", "file.txt")));
            Assert.False(scope.AllowsRead(Path.Combine(way, "secret.txt")));

            Assert.False((await Use(AgentToolNames.ReadFile, ("path", "way/secret.txt"))).Succeeded);
            Assert.False((await Use(AgentToolNames.WriteFile, ("path", "way/new.txt"), ("content", "x"))).Succeeded);
            Assert.False(File.Exists(Path.Combine(_outside, "new.txt")));
            Assert.DoesNotContain("private words", (await Use(AgentToolNames.SearchText, ("pattern", "private"))).Output);
            Assert.DoesNotContain("secret.txt", (await Use(AgentToolNames.FindFiles, ("pattern", "*.txt"))).Output);
            Assert.Contains("a.cs", (await Use(AgentToolNames.FindFiles, ("pattern", "*.cs"))).Output);
            Assert.Equal(["a.cs"], RepoMap.SourceFiles(_project, TestContext.Current.CancellationToken).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(way);
        }
        Assert.True(File.Exists(Path.Combine(_outside, "secret.txt")));
    }

    [Fact]
    public void AProjectOpenedThroughALinkStillWorks()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        string door = Path.Combine(_base, "door");
        using (Process made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{door}\" \"{_project}\"") { CreateNoWindow = true })!)
            made.WaitForExit();
        try
        {
            Assert.True(AgentScope.Folder(door).Allows(Path.Combine(door, "a.txt")));
        }
        finally
        {
            Directory.Delete(door);
        }
    }

    [Theory]
    [InlineData("Jetzt kaufen")]
    [InlineData("Zahlungspflichtig bestellen")]
    [InlineData("Konto löschen")]
    [InlineData("Payer maintenant")]
    [InlineData("Supprimer mon compte")]
    [InlineData("Comprar ahora")]
    [InlineData("Finalizar pedido")]
    [InlineData("Excluir conta")]
    [InlineData("Acquista ora")]
    [InlineData("Nu betalen")]
    [InlineData("Kup teraz")]
    [InlineData("Оплатить")]
    [InlineData("Удалить аккаунт")]
    [InlineData("Satın al")]
    [InlineData("اشتر الآن")]
    [InlineData("今すぐ購入")]
    [InlineData("アカウントを削除")]
    [InlineData("구매하기")]
    [InlineData("立即购买")]
    [InlineData("立即購買")]
    [InlineData("ชำระเงิน")]
    [InlineData("अभी खरीदें")]
    [InlineData("Mua ngay")]
    [InlineData("Beli sekarang")]
    [InlineData("Pay  now")]
    [InlineData("P\u200Bay now")]
    [InlineData("Ｐａｙ now")]
    public void PayAndCloseAccountAreNeverPressedInAnyLanguage(string name)
        => Assert.Equal(BrowserActionRisk.Level.Blocked, BrowserActionRisk.Classify(name));

    [Theory]
    [InlineData("Löschen")]
    [InlineData("Nachricht senden")]
    [InlineData("Envoyer")]
    [InlineData("Eliminar")]
    [InlineData("Invia")]
    [InlineData("Verwijderen")]
    [InlineData("Wyślij")]
    [InlineData("Отправить")]
    [InlineData("Gönder")]
    [InlineData("إرسال")]
    [InlineData("送信")]
    [InlineData("삭제")]
    [InlineData("删除")]
    [InlineData("ส่ง")]
    [InlineData("भेजें")]
    [InlineData("Gửi")]
    [InlineData("გაგზავნა")]
    public void FinalLookingControlsAskInAnyLanguage(string name)
        => Assert.Equal(BrowserActionRisk.Level.Irreversible, BrowserActionRisk.Classify(name));

    [Theory]
    [InlineData("Weitere Informationen")]
    [InlineData("Kontoeinstellungen")]
    [InlineData("En savoir plus")]
    [InlineData("Buscar")]
    [InlineData("Подробнее")]
    [InlineData("詳細を見る")]
    [InlineData("다음")]
    [InlineData("搜索")]
    [InlineData("Next →")]
    [InlineData("+1")]
    public void OrdinaryControlsStayOrdinaryInAnyLanguage(string name)
        => Assert.Equal(BrowserActionRisk.Level.Normal, BrowserActionRisk.Classify(name));

    [Theory]
    [InlineData("Unexpected token 'my cat' in input", "my cat")]
    [InlineData("Could not find \"Bob\" here", "Bob")]
    [InlineData("Unknown name `salary` found", "salary")]
    [InlineData("Unbekannt: „Oma“ fehlt", "Oma")]
    [InlineData("Inconnu : « chat » ici", "chat")]
    [InlineData("Not closed 'secret plan", "secret plan")]
    [InlineData("It isn't 'my dog's name' here", "dog")]
    public void ReportsLoseShortQuotedTextToo(string message, string secret)
    {
        string scrubbed = DiagnosticsReport.Scrub(message);
        Assert.DoesNotContain(secret, scrubbed);
        Assert.Contains("<text>", scrubbed);
    }

    [Fact]
    public void AnApostropheIsNotAQuote()
        => Assert.Equal("The file can't be read and doesn't open", DiagnosticsReport.Scrub("The file can't be read and doesn't open"));
}
