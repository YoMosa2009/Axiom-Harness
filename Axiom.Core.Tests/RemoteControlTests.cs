using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Malx_AI;
using Malx_AI.Agent;
using Malx_AI.Remote;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>The remote control over a real connection, with a phone written here in C#. The page itself is tried in a browser.</summary>
public sealed class RemoteControlTests : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly Clock _clock = new();
    private readonly Workplace _work = new();
    private readonly RemoteControl _remote;

    public RemoteControlTests()
    {
        _remote = new RemoteControl(_work, _clock) { ReadEvery = TimeSpan.FromMilliseconds(20) };
        _remote.Start(IPAddress.Loopback);
    }

    public void Dispose() => _remote.Dispose();

    // ── Letting a phone in ──────────────────────────────────────────────

    [Fact]
    public async Task ThePhoneThatScannedTheCodeSeesTheChat()
    {
        _work.Source = _work.Source with { Title = "Bakery", Cards = [new WorkplaceChatMessage { Role = "user", Content = "Make a page" }] };
        Phone phone = await PairAsync();
        JsonElement seen = await phone.AskAsync(new { t = "watch", rev = 0 });
        Assert.Equal("Bakery", seen.GetProperty("head").GetProperty("title").GetString());
        Assert.Equal("Make a page", seen.GetProperty("cards")[0].GetProperty("text").GetString());
        Assert.Equal("Test phone", Assert.Single(_remote.Phones).Name);
    }

    [Fact]
    public async Task ACodeLetsInOnePhoneOnly()
    {
        string link = _remote.Link!;
        await PairAsync();
        Assert.Null(_remote.Link);
        Assert.Equal(HttpStatusCode.Forbidden, (await TryPairAsync(link)).Status);
        Assert.Single(_remote.Phones);
        _remote.NewCode();
        Assert.NotEqual(link, _remote.Link);
        await PairAsync();
        Assert.Equal(2, _remote.Phones.Count);
    }

    [Fact]
    public async Task ACodeRunsOut()
    {
        string link = _remote.Link!;
        _clock.Add(RemoteControl.CodeLasts - TimeSpan.FromSeconds(1));
        Assert.Equal(link, _remote.Link);
        _clock.Add(TimeSpan.FromSeconds(2));
        Assert.Null(_remote.Link);
        Assert.Equal(HttpStatusCode.Forbidden, (await TryPairAsync(link)).Status);
    }

    [Fact]
    public async Task AWrongCodeIsRefusedAndTooManyWrongOnesEndTheRightOne()
    {
        string link = _remote.Link!, wrong = _remote.Address + "#" + RemoteSeal.ToText(RemoteSeal.NewKey());
        for (int i = 0; i < RemoteControl.MostWrongTries; i++)
        {
            Assert.False(_remote.CodeGivenUp);
            Assert.Equal(HttpStatusCode.Forbidden, (await TryPairAsync(wrong)).Status);
        }
        Assert.True(_remote.CodeGivenUp);
        Assert.Equal(HttpStatusCode.Forbidden, (await TryPairAsync(link)).Status);
        Assert.Empty(_remote.Phones);
    }

    [Fact]
    public async Task SomebodyWhoKeepsTryingIsNotAnsweredForAMinute()
    {
        for (int i = 0; i < RemoteControl.MostRefusalsAMinute; i++)
            Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("m", new byte[80])).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await PostAsync("m", new byte[80])).Status);
        _clock.Add(TimeSpan.FromSeconds(61));
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("m", new byte[80])).Status);
    }

    [Fact]
    public void TheSecretIsLongAndOnlyInTheLink()
    {
        string[] parts = _remote.Link!.Split('#');
        Assert.Equal(_remote.Address, parts[0]);
        Assert.Equal(43, parts[1].Length); // 256 bits.
    }

    // ── Messages ────────────────────────────────────────────────────────

    [Fact]
    public async Task AMessageCountsOnce()
    {
        Phone phone = await PairAsync();
        byte[] message = phone.Make(new { t = "send", text = "Go on" });
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("m", message)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync("m", message)).Status);
        Assert.Equal(["send Go on"], _work.Done);
    }

    [Theory]
    [InlineData(3)] // The phone's number.
    [InlineData(20)] // The message's number.
    [InlineData(30)] // The nonce.
    [InlineData(40)] // The text.
    [InlineData(-1)] // The check.
    public async Task AChangedMessageDoesNothing(int place)
    {
        Phone phone = await PairAsync();
        byte[] message = phone.Make(new { t = "send", text = "Go on" });
        message[place < 0 ? message.Length + place : place] ^= 1;
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("m", message)).Status);
        Assert.Empty(_work.Done);
    }

    [Fact]
    public async Task AnAnswerFitsOnlyItsOwnQuestion()
    {
        Phone phone = await PairAsync();
        byte[] one = phone.Make(new { t = "watch", rev = 0 }), two = phone.Make(new { t = "watch", rev = 0 });
        byte[] answer = (await PostAsync("m", one)).Body;
        Assert.NotNull(phone.Open(one, answer));
        Assert.Null(phone.Open(two, answer));
    }

    [Fact]
    public void NumbersCountOnceInAnyOrderAndOldOnesNotAtAll()
    {
        var window = new RemoteReplayWindow();
        Assert.False(window.TryUse(0));
        Assert.True(window.TryUse(5));
        Assert.True(window.TryUse(3));
        Assert.False(window.TryUse(3));
        Assert.False(window.TryUse(5));
        Assert.True(window.TryUse(100));
        Assert.False(window.TryUse(36));
        Assert.True(window.TryUse(37));
        Assert.True(window.TryUse(ulong.MaxValue));
        Assert.False(window.TryUse(100));
    }

    [Fact]
    public async Task NothingReadableGoesOverTheWire()
    {
        _work.Source = _work.Source with { Title = "Very private title" };
        Phone phone = await PairAsync();
        byte[] message = phone.Make(new { t = "watch", rev = 0 });
        byte[] answer = (await PostAsync("m", message)).Body;
        Assert.DoesNotContain("private", Encoding.Latin1.GetString(answer));
        Assert.DoesNotContain("watch", Encoding.Latin1.GetString(message));
    }

    // ── Other places a request can come from ────────────────────────────

    [Theory]
    [InlineData("evil.example")]
    [InlineData("localhost:{port}")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:{port}.evil.example")]
    public async Task AnotherHostNameIsRefused(string host)
    {
        string answer = await RawAsync($"GET / HTTP/1.1\r\nHost: {host.Replace("{port}", new Uri(_remote.Address).Port.ToString())}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 403", answer);
    }

    [Theory]
    [InlineData("Origin: http://evil.example\r\n")]
    [InlineData("Origin: null\r\n")]
    [InlineData("")]
    public async Task AMessageFromAnotherSiteIsRefused(string origin)
    {
        Phone phone = await PairAsync();
        byte[] body = phone.Make(new { t = "send", text = "Go on" });
        string head = $"POST /m HTTP/1.1\r\nHost: {new Uri(_remote.Address).Authority}\r\n{origin}Content-Length: {body.Length}\r\n\r\n";
        Assert.StartsWith("HTTP/1.1 403", await RawAsync(head, body));
        Assert.Empty(_work.Done);
    }

    [Fact]
    public async Task TooMuchIsNotRead()
    {
        string host = new Uri(_remote.Address).Authority;
        Assert.StartsWith("HTTP/1.1 413", await RawAsync($"POST /m HTTP/1.1\r\nHost: {host}\r\nOrigin: http://{host}\r\nContent-Length: 999999\r\n\r\n"));
        Assert.StartsWith("HTTP/1.1 400", await RawAsync($"POST /m HTTP/1.1\r\nHost: {host}\r\nOrigin: http://{host}\r\nContent-Length: -5\r\n\r\n"));
        Assert.Equal("", await RawAsync($"GET / HTTP/1.1\r\nHost: {host}\r\nHost: {host}\r\n\r\n"));
        Assert.Equal("", await RawAsync("GET / HTTP/1.1\r\nHost: " + new string('a', 20_000)));
        Assert.StartsWith("HTTP/1.1 405", await RawAsync($"PUT / HTTP/1.1\r\nHost: {host}\r\n\r\n"));
    }

    [Fact]
    public async Task ThePageIsCompleteAndMayLoadNothingFromElsewhere()
    {
        using var web = new HttpClient();
        foreach (string path in RemotePage.Paths)
        {
            using HttpResponseMessage answer = await web.GetAsync(_remote.Address.TrimEnd('/') + path, Token);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            string rules = Assert.Single(answer.Headers.GetValues("Content-Security-Policy"));
            Assert.StartsWith("default-src 'none'", rules);
            Assert.DoesNotContain("unsafe", rules);
            Assert.Equal("no-referrer", Assert.Single(answer.Headers.GetValues("Referrer-Policy")));
            if (!path.StartsWith("/lib/"))
                Assert.DoesNotContain("https://", await answer.Content.ReadAsStringAsync(Token));
        }
        foreach (string path in new[] { "/../RemoteControl.cs", "/lib/", "/page.js/", "/%2e%2e/x", "//page.js" })
            Assert.StartsWith("HTTP/1.1 404", await RawAsync($"GET {path} HTTP/1.1\r\nHost: {new Uri(_remote.Address).Authority}\r\n\r\n"));
    }

    [Theory]
    [InlineData("8.8.8.8", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.169.1.1", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("192.168." + "1.20", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("10.0." + "0.7", true)]
    [InlineData("100.100." + "1.1", true)]
    public void OnlyPrivateAddressesAreUsed(string address, bool allowed)
    {
        Assert.Equal(allowed, RemoteNetworks.IsPrivate(IPAddress.Parse(address)));
        if (!allowed)
            Assert.Throws<ArgumentException>(() => new RemoteHttpServer(IPAddress.Parse(address), _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void TheHomeNetworkComesBeforeMadeUpOnes()
    {
        static int Rank(System.Net.NetworkInformation.NetworkInterfaceType type, string name, bool leadsOut = true) => RemoteNetworks.Rank(type, name, leadsOut);
        const System.Net.NetworkInformation.NetworkInterfaceType Cable = System.Net.NetworkInformation.NetworkInterfaceType.Ethernet, Wifi = System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211;
        Assert.True(Rank(Wifi, "Wi-Fi") < Rank(Cable, "Ethernet"));
        Assert.True(Rank(Cable, "Ethernet") < 10);
        Assert.True(Rank(Cable, "vEthernet (WSL (Hyper-V firewall))") >= 10);
        Assert.True(Rank(Cable, "docker0") >= 10);
        Assert.True(Rank(Cable, "Ethernet 2", leadsOut: false) >= 10);
    }

    // ── Off ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task OffEndsEverythingAtOnce()
    {
        Phone phone = await PairAsync();
        JsonElement first = await phone.AskAsync(new { t = "watch", rev = 0 });
        var uri = new Uri(_remote.Address);
        Task<(HttpStatusCode, byte[])> waiting = PostAsync("m", phone.Make(new { t = "watch", rev = first.GetProperty("rev").GetInt64() }));
        await Task.Delay(150, Token);
        Assert.False(waiting.IsCompleted);
        _remote.Stop();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5), Token));
        using var client = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => client.ConnectAsync(uri.Host, uri.Port, Token).AsTask());
        Assert.False(_remote.IsOn);
        Assert.Null(_remote.Link);
        Assert.Empty(_remote.Phones);

        // On again: a phone from before has to scan the new code.
        _remote.Start(IPAddress.Loopback);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("m", phone.Make(new { t = "send", text = "Go on" }))).Status);
        Assert.Empty(_work.Done);
    }

    [Fact]
    public async Task ARemovedPhoneIsOutAndTheOthersStay()
    {
        Phone one = await PairAsync();
        _remote.NewCode();
        Phone two = await PairAsync();
        _remote.Remove(_remote.Phones[0]);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("m", one.Make(new { t = "send", text = "Go on" }))).Status);
        Assert.True((await two.AskAsync(new { t = "send", text = "Go on" })).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task APhoneThatIsGoneForLongIsForgotten()
    {
        Phone phone = await PairAsync();
        _clock.Add(RemoteControl.PhoneForgottenAfter + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("m", phone.Make(new { t = "send", text = "Go on" }))).Status);
        Assert.Empty(_remote.Phones);
    }

    // ── What the phone can do ───────────────────────────────────────────

    [Fact]
    public async Task AnApprovalCountsOnceAndOnlyForTheCommandThePhoneShowed()
    {
        Phone phone = await PairAsync();
        string command = new string('x', 90_000) + " the end";
        _work.Source = _work.Source with { Situation = new CatSituation(true), Approval = new RemoteApproval(new object(), "Run a command", command, "It leaves the project.") };
        JsonElement seen = await phone.AskAsync(new { t = "watch", rev = 0 });
        JsonElement card = seen.GetProperty("head").GetProperty("approval");
        Assert.Equal(command, card.GetProperty("detail").GetString()); // To the end, always.
        long id = card.GetProperty("id").GetInt64();

        // Answered at the computer, and the next command waits already.
        _work.Source = _work.Source with { Approval = new RemoteApproval(new object(), "Run a command", "rm -rf /", "Another one.") };
        Assert.Equal("That was already answered.", (await phone.AskAsync(new { t = "approve", id, yes = true })).GetProperty("problem").GetString());
        Assert.Empty(_work.Done);

        long next = (await phone.AskAsync(new { t = "watch", rev = 0 })).GetProperty("head").GetProperty("approval").GetProperty("id").GetInt64();
        Assert.NotEqual(id, next);
        Assert.True((await phone.AskAsync(new { t = "approve", id = next, yes = false })).GetProperty("ok").GetBoolean());
        Assert.Equal(["approve False", "note Denied from the phone: Run a command"], _work.Done);
        _work.Done.Clear();
        Assert.Equal("That was already answered.", (await phone.AskAsync(new { t = "approve", id = next, yes = true })).GetProperty("problem").GetString());
        Assert.Empty(_work.Done);
    }

    [Fact]
    public async Task AQuestionTakesOnlyTheChoicesItOffers()
    {
        Phone phone = await PairAsync();
        _work.Source = _work.Source with { Situation = new CatSituation(true), Question = Question("""[{"question":"Which colour?","options":["Green","Black"]},{"question":"Anything else?"}]""") };
        long id = (await phone.AskAsync(new { t = "watch", rev = 0 })).GetProperty("head").GetProperty("question").GetProperty("id").GetInt64();
        await phone.AskAsync(new { t = "answer", id, answers = new object[] { new { picked = new[] { 7, 1, 0 }, text = "" }, new { picked = Array.Empty<int>(), text = " no " } } });
        Assert.Equal(["answer Green||False; |no|False", "note Answered from the phone."], _work.Done);
    }

    [Fact]
    public async Task ButtonsThatDoNotFitTheMomentDoNothing()
    {
        Phone phone = await PairAsync();
        foreach (object wrong in new object[] { new { t = "stop" }, new { t = "pause" }, new { t = "resume" }, new { t = "undo", card = 1 }, new { t = "send", text = "  " }, new { t = "send", text = "@ComputerUse open my mail" },
            new { t = "send", text = new string('a', RemoteControl.LongestMessage + 1) }, new { t = "settings" }, new { t = "approve", id = 1, yes = true }, new { t = "approve" }, new { x = 1 } })
            Assert.True((await phone.AskAsync(wrong)).TryGetProperty("problem", out _), wrong.ToString());
        Assert.Empty(_work.Done);

        _work.Source = _work.Source with { Situation = new CatSituation(true), Goal = new RemoteGoal("Finish it", "Working", true, false) };
        await phone.AskAsync(new { t = "pause" });
        await phone.AskAsync(new { t = "stop" });
        Assert.Equal(["pause", "stop", "note Stopped from the phone."], _work.Done);
    }

    [Fact]
    public async Task ChangedFilesAreShownAsLinesAndCanBeUndone()
    {
        var message = new WorkplaceChatMessage { Role = "agent", Content = "Done", FileChanges = [WorkplaceFileChange.FromText("a.txt", "one\ntwo\n", "one\nthree\n")!], CanUndoFileChanges = true };
        _work.Source = _work.Source with { Cards = [message] };
        Phone phone = await PairAsync();
        JsonElement card = (await phone.AskAsync(new { t = "watch", rev = 0 })).GetProperty("cards")[0];
        Assert.True(card.GetProperty("undo").GetBoolean());
        long id = card.GetProperty("id").GetInt64();
        string[] lines = (await phone.AskAsync(new { t = "diff", card = id, file = 0 })).GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("k").GetString() + " " + row.GetProperty("t").GetString()).ToArray();
        Assert.Contains("Removed two", lines);
        Assert.Contains("Added three", lines);
        await phone.AskAsync(new { t = "undo", card = id });
        Assert.Equal(["note Undo from the phone.", "undo Done"], _work.Done);
    }

    [Fact]
    public async Task OnlyWhatChangedIsSentAgain()
    {
        var first = new WorkplaceChatMessage { Role = "user", Content = "One" };
        var second = new WorkplaceChatMessage { Role = "agent", Content = "Two" };
        _work.Source = _work.Source with { Cards = [first, second] };
        Phone phone = await PairAsync();
        JsonElement all = await phone.AskAsync(new { t = "watch", rev = 0 });
        Assert.Equal(2, all.GetProperty("cards").GetArrayLength());
        Task<JsonElement> next = phone.AskAsync(new { t = "watch", rev = all.GetProperty("rev").GetInt64() });
        await Task.Delay(100, Token);
        Assert.False(next.IsCompleted);
        second.Content = "Two and a half";
        JsonElement change = await next;
        Assert.Equal("Two and a half", Assert.Single(change.GetProperty("cards").EnumerateArray()).GetProperty("text").GetString());
        Assert.Equal(2, change.GetProperty("order").GetArrayLength());
    }

    [Theory]
    [InlineData("iPhone (Safari)", "iPhone (Safari)")]
    [InlineData("<b>x</b>\n\u202e", "bxb")]
    [InlineData("\u0000", "Phone")]
    public void NamesOfPhonesAreHarmless(string said, string shown) => Assert.Equal(shown, RemoteControl.TidyName(said));

    [Fact]
    public async Task TheCatShowsWhatTheRunDoes()
    {
        Phone phone = await PairAsync();
        async Task<string> MoodAsync() => (await phone.AskAsync(new { t = "watch", rev = 0 })).GetProperty("head").GetProperty("mood").GetString()!;
        Assert.Equal("Ready", await MoodAsync());
        _work.Source = _work.Source with { Situation = new CatSituation(true), Detail = "Edited index.html" };
        await phone.AskAsync(new { t = "pause" }); // Has it read again at once.
        Assert.Equal("Working", await MoodAsync());
        _work.Source = _work.Source with { Situation = new CatSituation(false) };
        await phone.AskAsync(new { t = "pause" });
        _clock.Add(TimeSpan.FromMinutes(30));
        await phone.AskAsync(new { t = "pause" });
        Assert.Equal("Done", await MoodAsync());
    }

    [Fact]
    public async Task AMessageWaitsWhileAQuestionIsOpen()
    {
        Phone phone = await PairAsync();
        _work.Source = _work.Source with { Situation = new CatSituation(true, Waiting: true), Question = Question("""[{"question":"Which colour?"}]""") };
        Assert.Equal("Answer the question first.", (await phone.AskAsync(new { t = "send", text = "Go on" })).GetProperty("problem").GetString());
        Assert.Empty(_work.Done);
    }

    [Fact]
    public async Task TheWindowSaysWhereTheCodeStands()
    {
        Assert.Equal("For one phone. Works for 5 more minutes.", RemoteTexts.CodeLine(_remote, _clock.GetUtcNow()));
        _clock.Add(TimeSpan.FromMinutes(4.5));
        Assert.Equal("For one phone. Works for 1 more minute.", RemoteTexts.CodeLine(_remote, _clock.GetUtcNow()));
        await PairAsync();
        Assert.StartsWith("Connected.", RemoteTexts.CodeLine(_remote, _clock.GetUtcNow()));
        Assert.Equal("Test phone, connected", RemoteTexts.PhoneLine(_remote, _remote.Phones[0]));
        _clock.Add(TimeSpan.FromMinutes(2));
        Assert.Equal("Test phone, away", RemoteTexts.PhoneLine(_remote, _remote.Phones[0]));
    }

    [Fact]
    public void TheCodeIsADrawingWithAnEmptyEdge()
    {
        (string shape, int size) = RemoteTexts.Code("http://192.168." + "1.20:50000/#" + new string('a', 43));
        Assert.InRange(size, 37 + 8, 49 + 8);
        Assert.StartsWith("M4,4", shape);
    }

    // ── The other side ──────────────────────────────────────────────────

    private static AskUserRequest Question(string questions)
    {
        Assert.True(AskUserRequest.TryParse(new Dictionary<string, string> { ["questions"] = questions }, out AskUserRequest? request, out string error), error);
        return request!;
    }

    private async Task<Phone> PairAsync()
    {
        string link = _remote.Link!;
        (HttpStatusCode status, byte[] sent, byte[] body) = await TryPairAsync(link);
        Assert.Equal(HttpStatusCode.OK, status);
        byte[] text = RemoteSeal.Open(FromText(link.Split('#')[1]), [.. "yardcat remote paired 1"u8, .. sent.AsSpan(0, 12)], body)!;
        JsonElement keys = JsonDocument.Parse(text).RootElement;
        return new Phone(this, FromText(keys.GetProperty("id").GetString()!), FromText(keys.GetProperty("up").GetString()!), FromText(keys.GetProperty("down").GetString()!));
    }

    private async Task<(HttpStatusCode Status, byte[] Sent, byte[] Body)> TryPairAsync(string link)
    {
        byte[] sent = RemoteSeal.Seal(FromText(link.Split('#')[1]), "yardcat remote pair 1"u8.ToArray(), """{"name":"Test phone"}"""u8);
        (HttpStatusCode status, byte[] body) = await PostAsync("pair", sent);
        return (status, sent, body);
    }

    private async Task<(HttpStatusCode Status, byte[] Body)> PostAsync(string path, byte[] body)
    {
        using var web = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, _remote.Address + path) { Content = new ByteArrayContent(body) };
        request.Headers.Add("Origin", _remote.Address.TrimEnd('/'));
        using HttpResponseMessage answer = await web.SendAsync(request, Token);
        return (answer.StatusCode, await answer.Content.ReadAsByteArrayAsync(Token));
    }

    private async Task<string> RawAsync(string head, byte[]? body = null)
    {
        var uri = new Uri(_remote.Address);
        using var client = new TcpClient();
        await client.ConnectAsync(uri.Host, uri.Port, Token);
        NetworkStream stream = client.GetStream();
        var answer = new MemoryStream();
        try
        {
            await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(head), .. body ?? []], Token);
            await stream.CopyToAsync(answer, Token);
        }
        catch (IOException)
        {
            // Hung up on while there was more to read.
        }
        return Encoding.Latin1.GetString(answer.ToArray());
    }

    private static byte[] FromText(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));

    private sealed class Phone(RemoteControlTests test, byte[] id, byte[] up, byte[] down)
    {
        private ulong _number;

        public byte[] Make(object message)
        {
            var head = new byte[24];
            id.CopyTo(head, 0);
            BinaryPrimitives.WriteUInt64BigEndian(head.AsSpan(16), ++_number);
            return [.. head, .. RemoteSeal.Seal(up, [.. "yardcat remote up 1"u8, .. head], JsonSerializer.SerializeToUtf8Bytes(message))];
        }

        public byte[]? Open(byte[] question, byte[] answer) => RemoteSeal.Open(down, [.. "yardcat remote down 1"u8, .. question.AsSpan(0, 36)], answer);

        public async Task<JsonElement> AskAsync(object message)
        {
            byte[] sent = Make(message);
            (HttpStatusCode status, byte[] body) = await test.PostAsync("m", sent);
            Assert.Equal(HttpStatusCode.OK, status);
            return JsonDocument.Parse(Open(sent, body)!).RootElement;
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public void Add(TimeSpan time) => _now += time;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class Workplace : IRemoteWorkplace
    {
        private readonly SemaphoreSlim _ui = new(1, 1);
        public RemoteSource Source = new() { Title = "Chat" };
        public List<string> Done { get; } = [];

        public async Task<T> OnUiAsync<T>(Func<Task<T>> work)
        {
            await _ui.WaitAsync();
            try { return await work(); }
            finally { _ui.Release(); }
        }

        public RemoteSource Read() => Source;
        public Task<string?> SendAsync(string text) => Did("send " + text);
        public string? OpenChat(int id) => Did("open " + id).Result;
        public Task<string?> UndoAsync(WorkplaceChatMessage message) => Did("undo " + message.Content);
        public void Approve(bool yes) { Did("approve " + yes); Source = Source with { Approval = null }; }
        public void Answer(IReadOnlyList<AskAnswer> answers) => Did("answer " + string.Join("; ", answers.Select(answer => string.Join(",", answer.Selected) + "|" + answer.FreeText + "|" + answer.Skipped)));
        public void Stop() => Did("stop");
        public void PauseGoal() => Did("pause");
        public void ResumeGoal() => Did("resume");
        public void Note(string text) => Did("note " + text);
        private Task<string?> Did(string what) { Done.Add(what); return Task.FromResult<string?>(null); }
    }
}
