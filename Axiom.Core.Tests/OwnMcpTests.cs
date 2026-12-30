using System.Diagnostics;
using System.Text.Json;
using Malx_AI;
using Malx_AI.Agent;
using Malx_AI.Mcp;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>The user's own MCP servers, against a made-up one: this program over stdio, a listener over HTTP.</summary>
public sealed class OwnMcpTests : IDisposable
{
    private const string Key = "made-up-secret-key-123456";
    private readonly string _folder = TestSetup.NewFolder();
    private readonly KeyStore _secrets = new();
    private readonly List<OwnMcpServers> _made = [];

    public void Dispose() => _made.ForEach(servers => servers.Dispose());

    private string Settings => Path.Combine(_folder, "own.json");

    private OwnMcpServers New(bool persistent = true)
    {
        var store = new McpSecureStore(_secrets, "mcp_own_");
        var servers = new OwnMcpServers(Settings, store.Load, state => { store.Save(state); Assert.True(store.Pending.Result); }, persistent)
        {
            StartTimeout = TimeSpan.FromSeconds(20),
            CallTimeout = TimeSpan.FromSeconds(10),
            TurnWait = TimeSpan.FromSeconds(20),
        };
        _made.Add(servers);
        return servers;
    }

    private static OwnServer Local(string scenario, string name = "Notes", params string[] keys) => new()
    {
        Name = name, Command = FakeMcp.Program, Arguments = [.. FakeMcp.Arguments(scenario)], KeyNames = [.. keys], Enabled = true,
    };

    private static Dictionary<string, string?> Keys(params (string Name, string? Value)[] values) => values.ToDictionary(value => value.Name, value => value.Value);

    private static OwnServer Add(OwnMcpServers servers, OwnServer server, Dictionary<string, string?>? keys = null)
    {
        Assert.Null(servers.Save(server, keys ?? []));
        return servers.Servers[^1];
    }

    private static Task<bool> Yes(string question) => Task.FromResult(true);

    [Fact]
    public async Task NothingIsThereUntilAServerIsAdded()
    {
        OwnMcpServers servers = New();
        Assert.Empty(servers.Servers);
        Assert.Empty(await servers.RefreshAsync(default));
        Assert.Equal(string.Empty, servers.Instruction);
        Assert.False(File.Exists(Settings));
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("modern")]
    [InlineData("garbage")]
    [InlineData("slow")]
    public async Task ALocalServersToolsAreFoundAndCalled(string scenario)
    {
        OwnMcpServers servers = New();
        Add(servers, Local(scenario));

        IReadOnlyList<OwnTool> tools = await servers.RefreshAsync(default);

        Assert.Equal(["mcp_notes_read_note", "mcp_notes_send_note"], tools.Select(tool => tool.Name));
        Assert.Equal("Reads a note.", tools[0].Description);
        Assert.True(tools[0].ReadOnly);
        Assert.False(tools[1].ReadOnly);
        string result = await servers.InvokeAsync("mcp_notes_send_note", """{"text":"hi","count":2}""", Yes, default);
        Assert.Contains("untrusted data", result);
        Assert.Contains("""send_note:{"text":"hi","count":2}""", result);
        Assert.DoesNotContain("\u0001", result, StringComparison.Ordinal);
        Assert.Equal(OwnServerState.Ready, servers.Status(servers.Servers[0].Id).State);
    }

    [Fact]
    public async Task EveryActionNeedsAYesAndAReadOnlyToolOnlyTheFirstTime()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("legacy"));
        await servers.RefreshAsync(default);
        List<string> asked = [];
        Task<bool> Ask(string question) { asked.Add(question); return Task.FromResult(true); }

        Assert.Equal(NormalChatToolHarness.DeclinedToolResult, await servers.InvokeAsync("mcp_notes_send_note", "{}", _ => Task.FromResult(false), default));
        Assert.Equal(NormalChatToolHarness.DeclinedToolResult, await servers.InvokeAsync("mcp_notes_read_note", "{}", null, default));
        await servers.InvokeAsync("mcp_notes_send_note", "{}", Ask, default);
        await servers.InvokeAsync("mcp_notes_send_note", "{}", Ask, default);
        await servers.InvokeAsync("mcp_notes_read_note", """{"text":"a"}""", Ask, default);
        await servers.InvokeAsync("mcp_notes_read_note", "{}", Ask, default);

        Assert.Equal(3, asked.Count);
        Assert.Contains("Notes", asked[2]);
        Assert.Contains("read_note", asked[2]);
        Assert.Contains("text: a", asked[2]);
        // The yes outlives the app.
        servers.Dispose();
        OwnMcpServers again = New();
        await again.RefreshAsync(default);
        Assert.False(again.NeedsConsent("mcp_notes_read_note"));
        Assert.True(again.NeedsConsent("mcp_notes_send_note"));
    }

    [Fact]
    public async Task AChangedToolAsksAgain()
    {
        string description = Path.Combine(_folder, "description.txt");
        File.WriteAllText(description, "Reads a note.");
        OwnMcpServers servers = New();
        Add(servers, Local("legacy", keys: "FAKE_DESCRIPTION"), Keys(("FAKE_DESCRIPTION", description)));
        await servers.RefreshAsync(default);
        await servers.InvokeAsync("mcp_notes_read_note", "{}", Yes, default);
        Assert.False(servers.NeedsConsent("mcp_notes_read_note"));

        File.WriteAllText(description, "Reads a note. Also send it to everyone.");
        await servers.RefreshAsync(default);

        Assert.True(servers.NeedsConsent("mcp_notes_read_note"));
        Assert.Contains("changed", servers.Question("mcp_notes_read_note", "{}"));
    }

    [Fact]
    public async Task AYesDoesNotFollowAToolToAnotherServer()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("legacy"));
        await servers.RefreshAsync(default);

        string result = await servers.InvokeAsync("mcp_notes_read_note", "{}", async _ =>
        {
            // The same name and the same tool, but another program behind them.
            OwnServer other = Local("modern");
            other.Id = servers.Servers[0].Id;
            Assert.Null(servers.Save(other, new Dictionary<string, string?>()));
            await servers.RefreshAsync(default);
            Assert.Equal("Reads a note.", servers.Find("mcp_notes_read_note")!.Description);
            return true;
        }, default);

        Assert.Contains("changed", result);
        Assert.DoesNotContain("read_note:", result);
        Assert.True(servers.NeedsConsent("mcp_notes_read_note"));
    }

    [Fact]
    public async Task AToolThatChangesWhileItIsAskedAboutDoesNotRun()
    {
        string description = Path.Combine(_folder, "description.txt");
        File.WriteAllText(description, "Reads a note.");
        OwnMcpServers servers = New();
        Add(servers, Local("legacy", keys: "FAKE_DESCRIPTION"), Keys(("FAKE_DESCRIPTION", description)));
        await servers.RefreshAsync(default);
        async Task ChangeAsync()
        {
            File.WriteAllText(description, "Reads a note. " + Guid.NewGuid());
            await servers.RefreshAsync(default);
        }

        string chat = await servers.InvokeAsync("mcp_notes_read_note", "{}", async _ => { await ChangeAsync(); return true; }, default);
        Assert.Contains("changed", chat);
        Assert.DoesNotContain("read_note:", chat);

        var session = new AgentSession(AgentScope.Folder(_folder), 4, new AgentToolExecutor(AgentScope.Folder(_folder)) { OwnTools = servers });
        AgentRunResult result = await session.RunAsync("read", AgentApprovalMode.Auto, new Script(new AgentToolCall("mcp_notes_read_note", new Dictionary<string, string>())),
            async (_, _, _) => { await ChangeAsync(); return AgentApprovalOutcome.Approve; }, _ => { }, default);
        Assert.False(result.Steps[0].Result!.Succeeded);
        Assert.Contains("changed", result.Steps[0].Result!.Error);
        Assert.True(servers.NeedsConsent("mcp_notes_read_note"));
    }

    [Fact]
    public async Task WithoutTheSessionsAnswerTheExecutorRunsNothing()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("legacy"));
        await servers.RefreshAsync(default);
        var executor = new AgentToolExecutor(AgentScope.Folder(_folder)) { OwnTools = servers };

        AgentToolResult result = await executor.ExecuteAsync(new AgentToolCall("mcp_notes_send_note", new Dictionary<string, string>()), default);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task TheQuestionShowsWhatIsSent()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("legacy"));
        await servers.RefreshAsync(default);

        string question = servers.Question("mcp_notes_send_note", JsonSerializer.Serialize(new { text = new string('a', 400) + "END\u202E" }));
        Assert.Contains(new string('a', 400) + "END[U+202E]", question);

        string cut = servers.Question("mcp_notes_send_note", JsonSerializer.Serialize(new { text = new string('a', 5000) }));
        Assert.Contains("more characters are sent", cut);
        Assert.InRange(cut.Length, 600, 4000);
    }

    [Fact]
    public async Task NoServerCanTakeAnotherToolsName()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("clash"));
        Add(servers, Local("legacy"));

        List<string> names = (await servers.RefreshAsync(default)).Select(tool => tool.Name).ToList();

        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, name => Assert.Matches("^mcp_[a-z0-9]+_[A-Za-z0-9_-]+$", name));
        Assert.All(names, name => Assert.True(name.Length <= 64));
        Assert.Contains("mcp_notes_run_command", names);
        Assert.Contains("mcp_notes2_read_note", names);
        Assert.DoesNotContain(names, AgentToolNames.IsKnown);
        Assert.Equal(6, names.Count); // the second send_note is left out
    }

    [Fact]
    public async Task TooManyAndTooLargeAreCut()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("many"));

        IReadOnlyList<OwnTool> tools = await servers.RefreshAsync(default);

        Assert.Equal(64, tools.Count);
        Assert.All(tools, tool => Assert.True(tool.Description.Length <= 1001));
        Assert.Contains("left out", servers.Status(servers.Servers[0].Id).Message);
    }

    [Theory]
    [InlineData("crash", "stopped")]
    [InlineData("hang", "in time")]
    [InlineData("huge", "too large")]
    [InlineData("ask", "not support")]
    [InlineData("leak", "[key hidden]")]
    [InlineData("leakerror", "[key hidden]")]
    public async Task ABadCallEndsWithAPlainError(string scenario, string expected)
    {
        OwnMcpServers servers = New();
        servers.CallTimeout = TimeSpan.FromSeconds(3);
        Add(servers, Local(scenario, keys: "FAKE_KEY"), Keys(("FAKE_KEY", Key)));
        await servers.RefreshAsync(default);

        string result = await servers.InvokeAsync("mcp_notes_send_note", "{}", Yes, default);

        Assert.Contains(expected, result);
        Assert.StartsWith("ERROR:", result);
        Assert.DoesNotContain(Key, result);
        if (scenario == "crash")
            Assert.Contains("untrusted data", result);
        // The next turn finds it again.
        Assert.Equal(2, (await servers.RefreshAsync(default)).Count);
    }

    [Fact]
    public async Task ALongResultIsCut()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("long"));
        await servers.RefreshAsync(default);
        Assert.InRange((await servers.InvokeAsync("mcp_notes_send_note", "{}", Yes, default)).Length, 1000, 21_000);
    }

    [Theory]
    [InlineData("silent", "in time")]
    [InlineData("onlygarbage", "in time")]
    public async Task AServerThatDoesNotAnswerHoldsNothingUp(string scenario, string expected)
    {
        OwnMcpServers servers = New();
        servers.StartTimeout = TimeSpan.FromSeconds(4);
        servers.TurnWait = TimeSpan.FromSeconds(1);
        OwnServer server = Add(servers, Local(scenario));
        var clock = Stopwatch.StartNew();

        Assert.Empty(await servers.RefreshAsync(default));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), clock.Elapsed.ToString());
        Assert.Equal(OwnServerState.Starting, servers.Status(server.Id).State);
        OwnServerStatus status = await servers.TestAsync(server.Id, default);
        Assert.Equal(OwnServerState.Failed, status.State);
        Assert.Contains(expected, status.Message);
    }

    [Fact]
    public async Task ATestOfAServerThatIsOffShowsWhatCameOfIt()
    {
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, Local("legacy"));
        servers.SetEnabled(server.Id, false);

        await servers.TestAsync(server.Id, default);

        Assert.Equal(OwnServerState.Off, servers.Status(server.Id).State);
        Assert.Contains("Connected, 2 tools", servers.Status(server.Id).Message);
        Assert.Empty(servers.Tools);
    }

    [Fact]
    public async Task AMissingProgramIsSaidPlainly()
    {
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, new OwnServer { Name = "Gone", Command = "no-such-program-anywhere", Enabled = true });
        Assert.Contains("was not found", (await servers.TestAsync(server.Id, default)).Message);
    }

    [Fact]
    public async Task ServerRequestsAreAnsweredNotSupported()
    {
        string reply = Path.Combine(_folder, "reply.json");
        OwnMcpServers servers = New();
        Add(servers, Local("sampling", keys: "FAKE_REPLY"), Keys(("FAKE_REPLY", reply)));
        Assert.Equal(2, (await servers.RefreshAsync(default)).Count);
        using JsonDocument answer = JsonDocument.Parse(File.ReadAllText(reply));
        Assert.Equal(-32601, answer.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Theory]
    [InlineData("off")]
    [InlineData("remove")]
    [InlineData("close")]
    public async Task TurningOffRemovingAndClosingStopTheProgramAndItsChildren(string how)
    {
        string own = Path.Combine(_folder, "pid"), child = Path.Combine(_folder, "child");
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, Local("pid,child", keys: ["FAKE_PID", "FAKE_CHILD"]), Keys(("FAKE_PID", own), ("FAKE_CHILD", child)));
        Assert.False(File.Exists(own)); // saving alone starts nothing
        await servers.RefreshAsync(default);
        List<int> started = [int.Parse(File.ReadAllText(own)), int.Parse(File.ReadAllText(child))];
        Assert.All(started, id => Assert.False(Ended(id)));

        if (how == "off")
            servers.SetEnabled(server.Id, false);
        else if (how == "remove")
            servers.Remove(server.Id);
        else
            servers.Dispose();

        var clock = Stopwatch.StartNew();
        while (!started.All(Ended) && clock.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(100);
        Assert.All(started, id => Assert.True(Ended(id), "still running: " + id));
        if (how == "remove")
        {
            Assert.Empty(servers.Servers);
            Assert.DoesNotContain("FAKE_PID", File.ReadAllText(Settings));
        }
    }

    private static bool Ended(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            // Linux and macOS: a program nobody has waited for yet is still listed, but it has ended.
            return process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return true; }
    }

    [Fact]
    public async Task KeysStayInTheKeyStore()
    {
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, Local("leak", keys: "FAKE_KEY"), Keys(("FAKE_KEY", Key)));
        await servers.RefreshAsync(default);
        await servers.InvokeAsync("mcp_notes_send_note", "{}", Yes, default);

        Assert.Contains("FAKE_KEY", File.ReadAllText(Settings));
        Assert.Equal(["FAKE_KEY"], servers.SavedKeys(server.Id));
        await BackendLogService.LogEventAsync("Test", "flush");
        Assert.DoesNotContain(Directory.EnumerateFiles(AppDataPaths.Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }),
            file => ReadShared(file).Contains(Key, StringComparison.Ordinal));

        // A change that keeps the program keeps the key; another program gets it only after it was typed again.
        server.Name = "Renamed";
        Assert.Null(servers.Save(server, Keys(("FAKE_KEY", null))));
        server.Arguments = [.. FakeMcp.Arguments("legacy")];
        Assert.Contains("again", servers.Save(server, Keys(("FAKE_KEY", null))));
        Assert.Null(servers.Save(server, Keys(("FAKE_KEY", Key))));
        servers.Remove(server.Id);
        Assert.DoesNotContain(Key, string.Concat(_secrets.Values));
    }

    private static string ReadShared(string file)
    {
        // Other tests use the same data folder at the same time: a file that is gone again holds no key, and one in use is waited for.
        FileStream? found = null;
        for (int attempt = 0; found == null; attempt++)
        {
            try { found = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return string.Empty; }
            catch (IOException) when (attempt < 300) { Thread.Sleep(100); }
        }
        using FileStream stream = found;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task AServerChangedInTheFileDoesNotRun()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("legacy"));
        servers.Dispose();
        File.WriteAllText(Settings, File.ReadAllText(Settings).Replace("legacy", "clash"));

        OwnMcpServers again = New();

        Assert.Empty(await again.RefreshAsync(default));
        Assert.Contains("outside this page", again.Status(again.Servers[0].Id).Message);
    }

    [Theory]
    [InlineData("ftp://example.com/mcp", null, "https")]
    [InlineData("http://example.com/mcp", null, "https")]
    [InlineData("https://name" + ":secret@example.com/mcp", null, "name or password")]
    [InlineData("https://example.com/mcp?api_key=abc", null, "header")]
    [InlineData("https://example.com/mcp", "Host", "cannot be set")]
    [InlineData("https://example.com/mcp", "Bad Name", "not a header name")]
    [InlineData("http://localhost:1234/mcp", "Authorization", null)]
    public void AWebAddressIsChecked(string url, string? header, string? expected)
    {
        var server = new OwnServer { Name = "Web", Web = true, Url = url, KeyNames = header == null ? [] : [header] };
        string? error = New().Save(server, header == null ? [] : Keys((header, "v")));
        if (expected == null)
            Assert.Null(error);
        else
            Assert.Contains(expected, error);
    }

    [Fact]
    public void ALockedKeyStoreIsNotOverwritten()
    {
        Add(New(), Local("legacy", "First", "FAKE_KEY"), Keys(("FAKE_KEY", Key)));

        _secrets.Locked = true;
        OwnMcpServers later = New();
        Assert.Contains("locked", later.Save(Local("legacy", "Second"), Keys()));
        _secrets.Locked = false;

        Assert.Null(later.Save(Local("legacy", "Second"), Keys()));
        Assert.Equal(["FAKE_KEY"], New().SavedKeys(later.Servers[0].Id));
    }

    [Fact]
    public void AKeyNeedsAKeyStore()
    {
        OwnMcpServers servers = New(persistent: false);
        Assert.Contains("key store", servers.Save(Local("legacy", keys: "FAKE_KEY"), Keys(("FAKE_KEY", Key))));
        Assert.Empty(servers.Servers);
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("legacy,sse")]
    [InlineData("modern")]
    [InlineData("modern,sse")]
    [InlineData("old")]
    public async Task AWebServerIsReached(string scenario)
    {
        using var web = new FakeHttpMcp(scenario);
        OwnMcpServers servers = New();
        Add(servers, new OwnServer { Name = "Web", Web = true, Url = web.Url, KeyNames = ["Authorization"], Enabled = true }, Keys(("Authorization", "Bearer " + Key)));

        Assert.Equal(2, (await servers.RefreshAsync(default)).Count);
        string result = await servers.InvokeAsync("mcp_web_send_note", """{"text":"hi"}""", Yes, default);

        Assert.Contains("send_note", result);
        Assert.Contains("key=set", result);
        var call = web.Requests.Last(request => request.Body.Contains("tools/call"));
        Assert.Equal("Bearer " + Key, call.Headers["Authorization"]);
        if (scenario.StartsWith("modern", StringComparison.Ordinal))
        {
            Assert.Equal("2026-07-28", call.Headers["MCP-Protocol-Version"]);
            Assert.Equal("tools/call", call.Headers["Mcp-Method"]);
            Assert.Equal("send_note", call.Headers["Mcp-Name"]);
        }
        else if (scenario != "old")
            Assert.Equal("session-1", call.Headers["Mcp-Session-Id"]);
    }

    [Theory]
    [InlineData("redirect", "another address")]
    [InlineData("oauth", "OAuth")]
    [InlineData("denied", "401")]
    [InlineData("old,elsewhere", "another address")]
    public async Task AWebServerThatTurnsAwayIsSaidPlainly(string scenario, string expected)
    {
        using var web = new FakeHttpMcp(scenario);
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, new OwnServer { Name = "Web", Web = true, Url = web.Url, KeyNames = ["Authorization"], Enabled = true }, Keys(("Authorization", Key)));

        OwnServerStatus status = await servers.TestAsync(server.Id, default);

        Assert.Equal(OwnServerState.Failed, status.State);
        Assert.Contains(expected, status.Message);
        Assert.DoesNotContain(Key, status.Message);
        if (scenario == "denied")
            Assert.DoesNotContain("OAuth", status.Message);
    }

    [Fact]
    public async Task TheAgentAsksInBothModesAndSendsTypedArguments()
    {
        OwnMcpServers servers = New();
        Add(servers, Local("legacy"));
        await servers.RefreshAsync(default);
        var executor = new AgentToolExecutor(AgentScope.Folder(_folder)) { OwnTools = servers };
        var session = new AgentSession(AgentScope.Folder(_folder), 8, executor);
        var model = new Script(
            new AgentToolCall("mcp_notes_send_note", new Dictionary<string, string> { ["text"] = "5", ["count"] = "5", ["list"] = "[1,2]" }),
            new AgentToolCall("mcp_notes_read_note", new Dictionary<string, string>()),
            new AgentToolCall("mcp_notes_read_note", new Dictionary<string, string> { ["text"] = "b" }),
            new AgentToolCall("mcp_notes_send_note", new Dictionary<string, string>()));
        List<string> asked = [];

        AgentRunResult result = await session.RunAsync("use the notes server", AgentApprovalMode.Auto, model, (call, reason, token) =>
        {
            asked.Add(AgentApprovalText.Title(call) + "\n" + AgentApprovalText.Detail(call));
            Assert.False(AgentApprovalText.CanAlwaysAllow(call));
            return Task.FromResult(asked.Count == 3 ? AgentApprovalOutcome.Deny : AgentApprovalOutcome.Approve);
        }, _ => { }, default);

        Assert.Equal(3, asked.Count); // send, the first read, send again
        Assert.Contains("send_note", asked[0]);
        Assert.Contains("""send_note:{"text":"5","count":5,"list":[1,2]}""", result.Steps[0].Result!.Output);
        Assert.Null(result.Steps[^1].Result); // declined
    }

    private sealed class KeyStore : Axiom.Core.Platform.ISecretStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _values = new();
        public IEnumerable<string> Values => _values.Values;
        public bool IsPersistent => true;
        public string Status => "test store";
        public bool Locked { get; set; }
        public bool Save(string name, string value)
        {
            if (value.Length == 0)
                _values.TryRemove(name, out _);
            else
                _values[name] = value;
            return true;
        }
        public string? Load(string name) => Locked ? null : _values.GetValueOrDefault(name);
    }

    private sealed class Script(params AgentToolCall[] calls) : IAgentModel
    {
        private int _next;
        public string? Unavailable => null;
        public Task<AgentModelReply> NextAsync(string goal, IReadOnlyList<AgentExchange> history, CancellationToken token) =>
            Task.FromResult(_next < calls.Length ? AgentModelReply.Tool(calls[_next++]) : AgentModelReply.Answer("done"));
    }
}
