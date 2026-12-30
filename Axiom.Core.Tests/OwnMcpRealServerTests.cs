using Malx_AI;
using Malx_AI.Mcp;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>
/// The app's classes against the official reference servers. scripts/limac/mcp-real-test.sh installs and starts them
/// on a GitHub runner and names them in MCP_REAL_*; without them these tests are skipped.
/// </summary>
public sealed class OwnMcpRealServerTests : IDisposable
{
    private const string Missing = "The reference servers are not here. Run scripts/limac/mcp-real-test.sh (workflow \"MCP test\").";
    private readonly string _folder = TestSetup.NewFolder();
    private readonly List<OwnMcpServers> _made = [];

    public void Dispose() => _made.ForEach(servers => servers.Dispose());

    private static string Setting(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(value), Missing);
        return value!;
    }

    private static string Script(string package) =>
        Path.Combine(Setting("MCP_REAL_MODULES"), "@modelcontextprotocol", package, "dist", "index.js");

    private OwnMcpServers Servers()
    {
        var store = new McpSecureStore(new Platform.MemorySecretStore("test"), "mcp_own_");
        var servers = new OwnMcpServers(Path.Combine(_folder, "own.json"), store.Load, store.Save, persistentKeys: true)
        {
            TurnWait = TimeSpan.FromSeconds(60)
        };
        _made.Add(servers);
        return servers;
    }

    private async Task<OwnMcpServers> StartAsync(OwnServer server)
    {
        OwnMcpServers servers = Servers();
        server.Enabled = true;
        Assert.Null(servers.Save(server, new Dictionary<string, string?>()));
        await servers.RefreshAsync(default);
        return servers;
    }

    private static Task<string> Call(OwnMcpServers servers, string tool, string arguments)
    {
        string name = Assert.Single(servers.Tools, one => one.Original == tool).Name;
        return servers.InvokeAsync(name, arguments, _ => Task.FromResult(true), default);
    }

    private static async Task EchoAsync(OwnMcpServers servers)
    {
        Assert.Contains("Echo: hello", await Call(servers, "echo", """{"message":"hello"}"""));
        string big = await Call(servers, "echo", $$"""{"message":"{{new string('a', 200_000)}}"}""");
        Assert.Contains("[The rest was left out", big);
        Assert.InRange(big.Length, 20_000, 25_000);
    }

    [Fact]
    public async Task EverythingOverStdio()
    {
        OwnMcpServers servers = await StartAsync(new OwnServer { Name = "Everything", Command = "node", Arguments = [Script("server-everything")] });

        await EchoAsync(servers);
    }

    [Fact]
    public async Task EverythingOverStreamableHttp()
    {
        OwnMcpServers servers = await StartAsync(new OwnServer { Name = "Everything", Web = true, Url = Setting("MCP_REAL_EVERYTHING_URL") });

        await EchoAsync(servers);
    }

    [Fact]
    public async Task FilesystemReadsAndRefuses()
    {
        string script = Script("server-filesystem");
        string allowed = TestSetup.NewFolder(), outside = TestSetup.NewFolder();
        File.WriteAllText(Path.Combine(allowed, "note.txt"), "a note inside");
        File.WriteAllText(Path.Combine(outside, "other.txt"), "not for this server");
        OwnMcpServers servers = await StartAsync(new OwnServer { Name = "Files", Command = "node", Arguments = [script, allowed] });
        string Arguments(string folder, string file) => new System.Text.Json.Nodes.JsonObject { ["path"] = Path.Combine(folder, file) }.ToJsonString();

        Assert.Contains("a note inside", await Call(servers, "read_text_file", Arguments(allowed, "note.txt")));
        string refused = await Call(servers, "read_text_file", Arguments(outside, "other.txt"));

        Assert.StartsWith("ERROR:", refused);
        Assert.DoesNotContain("not for this server", refused);
    }

    [Fact]
    public async Task AServerThatEndsIsReportedAndStartsAgain()
    {
        // The server's process ends itself after a few seconds, in the middle of a long call.
        OwnMcpServers servers = await StartAsync(new OwnServer
        {
            Name = "Everything", Command = "node",
            Arguments = ["--import", "data:text/javascript,setTimeout(()=>process.exit(3),8000)", Script("server-everything")]
        });

        string cut = await Call(servers, "trigger-long-running-operation", """{"duration":30,"steps":3}""");

        Assert.StartsWith("ERROR:", cut);
        await servers.RefreshAsync(default);
        Assert.Contains("Echo: again", await Call(servers, "echo", """{"message":"again"}"""));
    }

    [Fact]
    public async Task SignInWithTheSdkExample()
    {
        string url = Setting("MCP_REAL_OAUTH_URL");
        OwnMcpServers servers = Servers();
        // The example approves at once and sends the browser back, so fetching the page is the sign-in.
        servers.OpenBrowser = page => _ = Task.Run(async () =>
        {
            using var browser = new HttpClient();
            using HttpResponseMessage answer = await browser.GetAsync(page);
        });
        var server = new OwnServer { Name = "Signed", Web = true, Url = url, Enabled = true };
        Assert.Null(servers.Save(server, new Dictionary<string, string?>()));
        await servers.RefreshAsync(default);
        OwnServer saved = Assert.Single(servers.Servers);
        string host = servers.Status(saved.Id).SignInHost;
        Assert.NotEqual(string.Empty, host);

        Assert.Null(await servers.SignInAsync(saved.Id, host, default));
        await servers.RefreshAsync(default);

        Assert.True(servers.Status(saved.Id).SignedIn);
        Assert.Contains("Ada", await Call(servers, "greet", """{"name":"Ada"}"""));
        servers.SignOut(saved.Id);
        Assert.False(servers.Status(saved.Id).SignedIn);
    }
}
