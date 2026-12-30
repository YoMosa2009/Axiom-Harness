using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Malx_AI;
using Malx_AI.Mcp;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>The browser sign-in of the user's own web servers, against a made-up OAuth and MCP server on this computer.</summary>
public sealed class OwnMcpSignInTests : IDisposable
{
    private readonly string _folder = TestSetup.NewFolder();
    private readonly Store _secrets = new();
    private readonly List<IDisposable> _made = [];
    private readonly List<string> _opened = [];
    private static readonly HttpClient Browser = new(new HttpClientHandler { UseProxy = false });

    public void Dispose() => _made.ForEach(made => made.Dispose());

    private FakeOAuthMcp Fake(string scenario = "")
    {
        var fake = new FakeOAuthMcp(scenario);
        _made.Add(fake);
        return fake;
    }

    private OwnMcpServers New()
    {
        var store = new McpSecureStore(_secrets, "mcp_own_");
        var servers = new OwnMcpServers(Path.Combine(_folder, "own.json"), store.Load, state => { store.Save(state); Assert.True(store.Pending.Result); }, true)
        {
            StartTimeout = TimeSpan.FromSeconds(20),
            CallTimeout = TimeSpan.FromSeconds(10),
            TurnWait = TimeSpan.FromSeconds(20),
            SignInTimeout = TimeSpan.FromSeconds(10),
            // The browser: it follows the sign-in page's redirect back to the app.
            OpenBrowser = url => { lock (_opened) _opened.Add(url); _ = Task.Run(() => Browser.GetAsync(url)); },
        };
        _made.Insert(0, servers);
        return servers;
    }

    private static OwnServer Add(OwnMcpServers servers, FakeOAuthMcp fake, string clientId = "")
    {
        Assert.Null(servers.Save(new OwnServer { Name = "Web", Web = true, Url = fake.Url, ClientId = clientId, Enabled = true }, new Dictionary<string, string?>()));
        return servers.Servers[^1];
    }

    private static Task<bool> Yes(string question) => Task.FromResult(true);

    private async Task<(OwnMcpServers, OwnServer)> SignedInAsync(FakeOAuthMcp fake)
    {
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, fake);
        OwnServerStatus status = await servers.TestAsync(server.Id, default);
        Assert.Null(await servers.SignInAsync(server.Id, status.SignInHost, default));
        Assert.Equal(2, (await servers.RefreshAsync(default)).Count);
        return (servers, server);
    }

    private static Task<string> CallAsync(OwnMcpServers servers) => servers.InvokeAsync("mcp_web_send_note", """{"text":"hi"}""", Yes, default);

    private static async Task UntilAsync(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(50);
        Assert.True(done());
    }

    [Fact]
    public async Task SignInFindsTheToolsAndSignOutRemovesTheTokens()
    {
        FakeOAuthMcp fake = Fake();
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, fake);

        OwnServerStatus status = await servers.TestAsync(server.Id, default);

        Assert.Equal(OwnServerState.Failed, status.State);
        Assert.Equal(fake.Host, status.SignInHost);
        Assert.Contains(fake.Host, status.Message);
        // Looking is all that happened: nothing was registered or opened.
        Assert.Empty(_opened);
        Assert.DoesNotContain(fake.Requests, request => request.Path is "/register" or "/authorize" or "/token");
        Assert.NotNull(await servers.SignInAsync(server.Id, "evil.example.com", default));
        Assert.Empty(_opened);

        Assert.Null(await servers.SignInAsync(server.Id, status.SignInHost, default));

        Assert.Single(_opened);
        var opened = new Uri(_opened[0]);
        Assert.Contains("code_challenge_method=S256", opened.Query);
        Assert.Contains("resource=" + Uri.EscapeDataString(fake.Url), opened.Query);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:"), opened.Query);
        Assert.Contains("scope=notes", opened.Query);
        var exchange = fake.Requests.Single(request => request.Path == "/token");
        Assert.Contains("resource=", exchange.Body);
        Assert.Contains("code_verifier=", exchange.Body);
        Assert.Contains("\"application_type\":\"native\"", fake.Requests.Single(request => request.Path == "/register").Body);

        Assert.Equal(2, (await servers.RefreshAsync(default)).Count);
        Assert.True(servers.Status(server.Id).SignedIn);
        Assert.Contains("send_note", await CallAsync(servers));
        Assert.Equal("Bearer " + fake.Access, fake.Requests.Last(request => request.Path == "/mcp").Authorization);

        // The tokens are in the key store and nowhere else.
        Assert.Contains(fake.Access, string.Concat(_secrets.Values));
        await BackendLogService.LogEventAsync("Test", "flush");
        foreach (string file in Directory.EnumerateFiles(_folder))
            Assert.DoesNotContain("made-up-", File.ReadAllText(file));

        // And outlive the app.
        servers.Dispose();
        OwnMcpServers again = New();
        Assert.Equal(2, (await again.RefreshAsync(default)).Count);
        Assert.True(again.Status(server.Id).SignedIn);
        Assert.Single(_opened);

        again.SignOut(server.Id);
        Assert.False(again.Status(server.Id).SignedIn);
        Assert.DoesNotContain("made-up-", string.Concat(_secrets.Values));
        Assert.Equal(fake.Host, (await again.TestAsync(server.Id, default)).SignInHost);
    }

    [Theory]
    [InlineData("wrongstate", "did not belong")]
    [InlineData("wrongiss", "another issuer")]
    [InlineData("noiss", "another issuer")]
    [InlineData("denied", "access_denied")]
    public async Task ABadAnswerFromTheSignInPageIsNotUsed(string scenario, string expected)
    {
        FakeOAuthMcp fake = Fake(scenario);
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, fake);
        await servers.TestAsync(server.Id, default);

        string? wrong = await servers.SignInAsync(server.Id, fake.Host, default);

        Assert.Contains(expected, wrong);
        Assert.DoesNotContain(fake.Requests, request => request.Path == "/token");
        Assert.DoesNotContain("made-up-", string.Concat(_secrets.Values));
    }

    [Theory]
    [InlineData("badissuer", "another issuer")]
    [InlineData("nopkce", "S256")]
    [InlineData("plainpkce", "S256")]
    [InlineData("otherresource", "another address")]
    [InlineData("metaredirect", "another address")]
    [InlineData("httpissuer", "https")]
    [InlineData("bigmetadata", "too large")]
    public async Task SignInInformationThatCannotBeTrustedOffersNoSignIn(string scenario, string expected)
    {
        FakeOAuthMcp fake = Fake(scenario);
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, fake);

        OwnServerStatus status = await servers.TestAsync(server.Id, default);

        Assert.Empty(status.SignInHost);
        Assert.Contains(expected, status.Message);
    }

    [Theory]
    [InlineData("privateissuer")]
    [InlineData("privatemetadata")]
    [InlineData("loopbackissuer")]
    [InlineData("namedissuer")]
    [InlineData("privateendpoint")]
    public async Task APublicServerCannotPointToAPrivateAddress(string scenario)
    {
        FakeOAuthMcp fake = Fake(scenario);
        OwnMcpServers servers = New();
        servers.ServerIsPublic = true;
        servers.ResolveName = (_, _) => Task.FromResult(new[] { IPAddress.Parse("172.16.0.5") });
        OwnServer server = Add(servers, fake);

        OwnServerStatus status = await servers.TestAsync(server.Id, default);

        Assert.Empty(status.SignInHost);
        Assert.Contains("private address", status.Message);
        Assert.Empty(fake.Other.Requests);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("169.254.169.254", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("::ffff:172.16.0.1", true)]
    [InlineData("64:ff9b::a00:1", true)]
    [InlineData("2002:a00:1::1", true)]
    [InlineData("93.184.216.34", false)]
    [InlineData("2606:4700::1111", false)]
    public void PrivateAddressesAreKnown(string address, bool expected) => Assert.Equal(expected, McpOAuth.IsPrivate(IPAddress.Parse(address)));

    [Theory]
    [InlineData(10, 0, true)]
    [InlineData(10, 255, true)]
    [InlineData(11, 0, false)]
    [InlineData(192, 168, true)]
    [InlineData(192, 169, false)]
    [InlineData(100, 63, false)]
    [InlineData(100, 64, true)]
    [InlineData(100, 127, true)]
    [InlineData(100, 128, false)]
    public void WholePrivateRangesAreKnown(byte first, byte second, bool expected)
    {
        Assert.Equal(expected, McpOAuth.IsPrivate(new IPAddress([first, second, 0, 1])));
        Assert.Equal(expected, McpOAuth.IsPrivate(new IPAddress([first, second, 0, 1]).MapToIPv6()));
    }

    [Fact]
    public async Task AnExpiredTokenIsRefreshedAndTheRefreshTokenReplaced()
    {
        FakeOAuthMcp fake = Fake();
        (OwnMcpServers servers, OwnServer server) = await SignedInAsync(fake);
        for (int round = 0; round < 2; round++)
        {
            string before = fake.Refresh;
            fake.ExpireAccess();

            Assert.Contains("send_note", await CallAsync(servers));

            Assert.NotEqual(before, fake.Refresh);
            Assert.Contains(fake.Refresh, string.Concat(_secrets.Values));
            Assert.DoesNotContain(before, string.Concat(_secrets.Values));
        }
        var last = fake.Requests.Last(request => request.Path == "/token");
        Assert.Contains("grant_type=refresh_token", last.Body);
        Assert.Contains("resource=", last.Body);
        Assert.Single(_opened);
        Assert.True(servers.Status(server.Id).SignedIn);
    }

    [Fact]
    public async Task ATokenPastItsTimeIsRefreshedBeforeItIsSent()
    {
        FakeOAuthMcp fake = Fake("short");
        (OwnMcpServers servers, _) = await SignedInAsync(fake);
        string old = fake.Access;
        await Task.Delay(TimeSpan.FromSeconds(6));
        int before = fake.Requests.Count;

        Assert.Contains("send_note", await CallAsync(servers));

        Assert.DoesNotContain(fake.Requests.Skip(before), request => request.Authorization == "Bearer " + old);
    }

    [Fact]
    public async Task ARefusedRefreshSignsOutAndOffersTheSignInAgain()
    {
        FakeOAuthMcp fake = Fake();
        (OwnMcpServers servers, OwnServer server) = await SignedInAsync(fake);
        string access = fake.Access, refresh = fake.Refresh;
        fake.RefuseRefresh = true;
        fake.ExpireAccess();

        string result = await CallAsync(servers);

        Assert.StartsWith("ERROR:", result);
        Assert.Contains("Sign in again", result);
        Assert.DoesNotContain(access, result);
        Assert.DoesNotContain(refresh, result);
        await UntilAsync(() => servers.Status(server.Id).SignInHost == fake.Host);
        Assert.False(servers.Status(server.Id).SignedIn);
        Assert.DoesNotContain("made-up-access", string.Concat(_secrets.Values));
        Assert.DoesNotContain("made-up-refresh", string.Concat(_secrets.Values));
    }

    [Fact]
    public async Task NoTokenGoesWhereARedirectPoints()
    {
        FakeOAuthMcp fake = Fake();
        (OwnMcpServers servers, _) = await SignedInAsync(fake);
        fake.Redirect = true;

        string result = await CallAsync(servers);

        Assert.StartsWith("ERROR:", result);
        Assert.Contains("another address", result);
        Assert.Empty(fake.Other.Requests);
    }

    [Theory]
    [InlineData("tokenredirect", "another address")]
    [InlineData("registerredirect", "another address")]
    [InlineData("leaktoken", "did not give a token")]
    public async Task ASignInThatGoesWrongSaysSoWithoutAnyoneElsesWords(string scenario, string expected)
    {
        FakeOAuthMcp fake = Fake(scenario);
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, fake);
        await servers.TestAsync(server.Id, default);

        string? wrong = await servers.SignInAsync(server.Id, fake.Host, default);

        Assert.Contains(expected, wrong);
        Assert.DoesNotContain("secret-words", wrong);
        Assert.Empty(fake.Other.Requests);
    }

    [Fact]
    public async Task WithoutRegistrationTheUserEntersAClientId()
    {
        FakeOAuthMcp fake = Fake("noreg");
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, fake);

        OwnServerStatus status = await servers.TestAsync(server.Id, default);

        Assert.Empty(status.SignInHost);
        Assert.Contains("client ID", status.Message);

        server.ClientId = "typed-client";
        Assert.Null(servers.Save(server, new Dictionary<string, string?>()));
        status = await servers.TestAsync(server.Id, default);
        Assert.Null(await servers.SignInAsync(server.Id, status.SignInHost, default));
        Assert.Contains("client_id=typed-client", _opened.Single());
        Assert.Equal(2, (await servers.RefreshAsync(default)).Count);
        Assert.DoesNotContain(fake.Requests, request => request.Path == "/register");
    }

    [Fact]
    public async Task ASignInCanBeCancelledAndAnEditDropsTheTokens()
    {
        FakeOAuthMcp fake = Fake();
        OwnMcpServers servers = New();
        OwnServer server = Add(servers, fake);
        await servers.TestAsync(server.Id, default);
        servers.OpenBrowser = _ => { };
        Task<string?> waiting = servers.SignInAsync(server.Id, fake.Host, default);
        await UntilAsync(() => servers.Status(server.Id).SigningIn);

        servers.CancelSignIn(server.Id);

        Assert.Contains("cancelled", await waiting);

        servers.OpenBrowser = url => _ = Task.Run(() => Browser.GetAsync(url));
        Assert.Null(await servers.SignInAsync(server.Id, fake.Host, default));
        server.Url = fake.Url + "/other";
        Assert.Null(servers.Save(server, new Dictionary<string, string?>()));
        Assert.DoesNotContain("made-up-", string.Concat(_secrets.Values));
    }

    private sealed class Store : Axiom.Core.Platform.ISecretStore
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _values = new();
        public IEnumerable<string> Values => _values.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value);
        public bool IsPersistent => true;
        public string Status => "test store";
        public bool Save(string name, string value)
        {
            if (value.Length == 0)
                _values.TryRemove(name, out _);
            else
                _values[name] = value;
            return true;
        }
        public string? Load(string name) => _values.GetValueOrDefault(name);
    }
}

/// <summary>A made-up MCP server that wants a sign-in, with its own sign-in service at the same place.</summary>
internal sealed class FakeOAuthMcp : IDisposable
{
    internal sealed record Seen(string Path, string? Authorization, string Body);

    private readonly HttpListener _listener;
    private readonly string _scenario, _base;
    private readonly FakeMcp _mcp = new("legacy");
    private readonly List<Seen> _requests = [];
    private readonly HashSet<string> _codes = [];
    private readonly FakeOAuthMcp? _other;
    private string _challenge = string.Empty;
    private int _number;

    public FakeOAuthMcp(string scenario, bool second = false)
    {
        _scenario = scenario;
        (_listener, _base) = FakeChatServer.Listen();
        _base = _base.TrimEnd('/');
        if (!second)
            _other = new FakeOAuthMcp("elsewhere", second: true);
        _ = Task.Run(ServeAsync);
    }

    public string Url => _base + "/mcp";
    public string Host => new Uri(_base).Authority;
    /// <summary>Another origin: nothing should ever arrive there.</summary>
    public FakeOAuthMcp Other => _other!;
    public IReadOnlyList<Seen> Requests { get { lock (_requests) return _requests.ToList(); } }
    public string Access { get; private set; } = string.Empty;
    public string Refresh { get; private set; } = string.Empty;
    public bool RefuseRefresh { get; set; }
    public bool Redirect { get; set; }

    public void ExpireAccess() => Access = "expired-" + Access;

    private bool Has(string word) => _scenario.Split(',').Contains(word);

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { return; }
            _ = Task.Run(() => AnswerAsync(context));
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        HttpListenerRequest request = context.Request;
        HttpListenerResponse response = context.Response;
        try
        {
            string body = await new StreamReader(request.InputStream, Encoding.UTF8).ReadToEndAsync();
            string path = request.Url!.AbsolutePath;
            lock (_requests)
                _requests.Add(new Seen(path, request.Headers["Authorization"], body));

            void Close(int status) { response.StatusCode = status; response.Close(); }
            void Json(JsonObject answer, int status = 200)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(answer.ToJsonString());
                response.StatusCode = status;
                response.ContentType = "application/json";
                response.ContentLength64 = bytes.Length;
                response.OutputStream.Write(bytes);
                response.Close();
            }
            void Elsewhere() { response.RedirectLocation = _other!.Url; Close(307); }

            if (path.StartsWith("/mcp", StringComparison.Ordinal))
            {
                if (Redirect) { Elsewhere(); return; }
                if (Access.Length == 0 || request.Headers["Authorization"] != "Bearer " + Access)
                {
                    string metadata = Has("privatemetadata") ? "https://172.16.7.7/metadata" : _base + "/.well-known/oauth-protected-resource/mcp";
                    response.AddHeader("WWW-Authenticate", $"Bearer resource_metadata=\"{metadata}\", scope=\"notes\"");
                    Close(401);
                    return;
                }
                if (request.HttpMethod != "POST") { Close(405); return; }
                JsonObject message = JsonNode.Parse(body)!.AsObject();
                if (message["id"] == null) { Close(202); return; }
                if (message["method"]!.GetValue<string>() == "server/discover") { Close(400); return; }
                Json(_mcp.Answer(message, _ => null)!);
                return;
            }
            switch (path)
            {
                case "/.well-known/oauth-protected-resource/mcp":
                    if (Has("metaredirect")) { Elsewhere(); return; }
                    string issuer = Has("privateissuer") ? "https://172.16.2.3" : Has("loopbackissuer") ? new Uri(_other!.Url).GetLeftPart(UriPartial.Authority)
                        : Has("namedissuer") ? "https://login.example.com" : Has("httpissuer") ? "http://login.example.com" : _base;
                    Json(new JsonObject
                    {
                        ["resource"] = Has("otherresource") ? "https://elsewhere.example.com/mcp" : Url,
                        ["authorization_servers"] = new JsonArray(issuer),
                        ["padding"] = Has("bigmetadata") ? new string('a', 400_000) : null,
                    });
                    return;
                case "/.well-known/oauth-authorization-server":
                    Json(new JsonObject
                    {
                        ["issuer"] = Has("badissuer") ? _base + "/" : _base,
                        ["authorization_endpoint"] = _base + "/authorize",
                        ["token_endpoint"] = Has("privateendpoint") ? "https://172.16.2.3/token" : _base + "/token",
                        ["registration_endpoint"] = Has("noreg") ? null : _base + "/register",
                        ["code_challenge_methods_supported"] = Has("nopkce") ? null : new JsonArray(Has("plainpkce") ? "plain" : "S256"),
                        ["authorization_response_iss_parameter_supported"] = true,
                    });
                    return;
                case "/register":
                    if (Has("registerredirect")) { Elsewhere(); return; }
                    Json(new JsonObject { ["client_id"] = "registered-client" }, 201);
                    return;
                case "/authorize":
                    var query = request.QueryString;
                    _challenge = query["code_challenge"]!;
                    string code = "code-" + Guid.NewGuid().ToString("N");
                    _codes.Add(code);
                    string state = Has("wrongstate") ? "not-the-state" : query["state"]!;
                    string iss = Has("noiss") ? string.Empty : "&iss=" + Uri.EscapeDataString(Has("wrongiss") ? "https://evil.example.com" : _base);
                    string answer = Has("denied") ? "error=access_denied" : "code=" + code;
                    response.RedirectLocation = $"{query["redirect_uri"]}?{answer}&state={Uri.EscapeDataString(state)}{iss}";
                    Close(302);
                    return;
                case "/token":
                    if (Has("tokenredirect")) { Elsewhere(); return; }
                    if (Has("leaktoken")) { Json(new JsonObject { ["error"] = "secret-words here", ["error_description"] = "secret-words" }, 400); return; }
                    var form = body.Split('&').Select(part => part.Split('=', 2)).ToDictionary(part => part[0], part => WebUtility.UrlDecode(part[1]));
                    bool good = form.GetValueOrDefault("resource") == Url && form.GetValueOrDefault("client_id") is "registered-client" or "typed-client"
                        && (form["grant_type"] == "authorization_code"
                            ? _codes.Remove(form["code"]) && Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_') == _challenge
                            : !RefuseRefresh && form["refresh_token"] == Refresh);
                    if (!good) { Json(new JsonObject { ["error"] = "invalid_grant" }, 400); return; }
                    _number++;
                    Access = $"made-up-access-{_number}-{Guid.NewGuid():N}";
                    Refresh = $"made-up-refresh-{_number}-{Guid.NewGuid():N}";
                    Json(new JsonObject
                    {
                        ["access_token"] = Access, ["refresh_token"] = Refresh, ["token_type"] = "Bearer", ["expires_in"] = Has("short") ? 1 : 3600,
                    });
                    return;
                default:
                    Close(404);
                    return;
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            // The client went away.
        }
    }

    public void Dispose()
    {
        _listener.Close();
        _other?.Dispose();
    }
}
