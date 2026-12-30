using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AxiomSubscriptionGateway;
using Xunit;

namespace Malx_AI.Tests;

/// <summary>Free trial spots: the trial is only for the first few emails that claim a spot.</summary>
public sealed partial class AxiomAccountGatewayTests
{
    private static readonly DateTimeOffset SpotNow = new(2026, 12, 30, 6, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SpotClose = new(2027, 1, 8, 8, 0, 0, TimeSpan.Zero);

    private static FreeTrialOptions SpotOptions(int spots = 2)
        => new(1_000_000, MaxGrantsPerDay: 1, TotalBudgetMicros: 1_000_000, Spots: spots, SpotsCloseAt: SpotClose);

    private static int Reserve(FreeTrialStore trials, string email)
    {
        var sent = trials.IssueSpotCode(email);
        Assert.Equal(SpotStatus.Ok, sent.Status);
        var taken = trials.ReserveSpot(email, sent.Code);
        Assert.Equal(SpotStatus.Ok, taken.Status);
        return taken.Number;
    }

    [Fact]
    public void OnlyAnEmailWithASpotCanStartTheTrialAndSpotsSkipTheDailyAndBudgetCaps()
    {
        var clock = new FixedClock { Now = SpotNow };
        var store = new AxiomAccountStore(_database, clock);
        var trials = new FreeTrialStore(_database, SpotOptions(), clock);
        Assert.Equal(1, Reserve(trials, "jane.doe@gmail.com"));
        Assert.Equal(2, Reserve(trials, "second@example.com"));

        var jane = NewAccount(store, "janedoe+yard@gmail.com"); // same Gmail mailbox
        var second = NewAccount(store, "second@example.com");
        var stranger = NewAccount(store, "stranger@example.com");

        Assert.False(trials.GetState(stranger, LedgerFor(clock, stranger.Id)).Eligible);
        Assert.Equal(TrialClaimStatus.NoSpot, trials.Claim(stranger, DeviceC, LedgerFor(clock, stranger.Id)).Status);
        Assert.True(trials.GetState(jane, LedgerFor(clock, jane.Id)).Eligible);
        Assert.Equal(TrialClaimStatus.Granted, trials.Claim(jane, DeviceA, LedgerFor(clock, jane.Id)).Status);
        // MaxGrantsPerDay is 1 and the total budget covers one grant: the spot limit is the bound instead.
        Assert.Equal(TrialClaimStatus.Granted, trials.Claim(second, DeviceB, LedgerFor(clock, second.Id)).Status);
    }

    [Fact]
    public void AReservedSpotCanStillBeActivatedAfterSpotsCloseAndKeepsItsThirtyDays()
    {
        var clock = new FixedClock { Now = SpotNow };
        var store = new AxiomAccountStore(_database, clock);
        var trials = new FreeTrialStore(_database, SpotOptions(), clock);
        Reserve(trials, "late@example.com");

        clock.Now = SpotClose.AddDays(2);
        var late = NewAccount(store, "late@example.com");
        var result = trials.Claim(late, DeviceA, LedgerFor(clock, late.Id));
        Assert.Equal(TrialClaimStatus.Granted, result.Status);
        Assert.Equal(clock.Now.AddDays(30), result.EndsAt);
    }

    [Fact]
    public void SpotsRunOutAndCloseOnTime()
    {
        var clock = new FixedClock { Now = SpotNow };
        var trials = new FreeTrialStore(_database, SpotOptions(spots: 1), clock);
        Assert.Equal(new SpotBoard(1, 0, true, SpotClose), trials.Spots());

        // Both get a code while a spot is free; only the first to enter it gets the spot.
        var first = trials.IssueSpotCode("first@example.com");
        var second = trials.IssueSpotCode("second@example.com");
        Assert.Equal(SpotStatus.Ok, trials.ReserveSpot("first@example.com", first.Code).Status);
        Assert.Equal(SpotStatus.Full, trials.ReserveSpot("second@example.com", second.Code).Status);
        Assert.Equal(SpotStatus.Full, trials.IssueSpotCode("third@example.com").Status);
        Assert.Equal(new SpotBoard(1, 1, false, SpotClose), trials.Spots());

        // Asking again with the same mailbox finds the same spot instead of taking another.
        clock.Now = clock.Now.AddMinutes(2);
        var again = trials.IssueSpotCode("first@example.com");
        Assert.Equal(SpotStatus.Ok, again.Status);
        var same = trials.ReserveSpot("first@example.com", again.Code);
        Assert.Equal((SpotStatus.Ok, 1), (same.Status, same.Number));

        var open = new FreeTrialStore(_database, SpotOptions(spots: 5), clock);
        var pending = open.IssueSpotCode("pending@example.com");
        clock.Now = SpotClose;
        Assert.False(open.Spots().Open);
        Assert.Equal(SpotStatus.Closed, open.IssueSpotCode("new@example.com").Status);
        Assert.Equal(SpotStatus.Closed, open.ReserveSpot("pending@example.com", pending.Code).Status);
    }

    [Fact]
    public void SpotCodesAreSixDigitsExpireAndAllowFiveTries()
    {
        var clock = new FixedClock { Now = SpotNow };
        var trials = new FreeTrialStore(_database, SpotOptions(), clock);
        string code = trials.IssueSpotCode("guess@example.com").Code!;
        Assert.Matches("^[0-9]{6}$", code);
        string wrong = code == "000000" ? "000001" : "000000";

        // A second request inside the cooldown sends nothing and leaves the first code working.
        var soon = trials.IssueSpotCode("guess@example.com");
        Assert.Equal((SpotStatus.Ok, (string?)null), (soon.Status, soon.Code));

        for (int i = 0; i < 5; i++)
            Assert.Equal(SpotStatus.InvalidCode, trials.ReserveSpot("guess@example.com", wrong).Status);
        Assert.Equal(SpotStatus.InvalidCode, trials.ReserveSpot("guess@example.com", code).Status);

        clock.Now = clock.Now.AddMinutes(2);
        string fresh = trials.IssueSpotCode("guess@example.com").Code!;
        clock.Now = clock.Now.AddMinutes(16);
        Assert.Equal(SpotStatus.InvalidCode, trials.ReserveSpot("guess@example.com", fresh).Status);
        Assert.Equal(0, trials.Spots().Taken);
    }

    [Fact]
    public void AMailboxThatAlreadyHadTheTrialCannotTakeASpot()
    {
        var clock = new FixedClock { Now = SpotNow };
        var store = new AxiomAccountStore(_database, clock);
        var openTrial = new FreeTrialStore(_database, new FreeTrialOptions(1_000_000), clock);
        var earlier = NewAccount(store, "earlier@example.com");
        Assert.Equal(TrialClaimStatus.Granted, openTrial.Claim(earlier, DeviceA, LedgerFor(clock, earlier.Id)).Status);

        var trials = new FreeTrialStore(_database, SpotOptions(), clock);
        var sent = trials.IssueSpotCode("earlier@example.com");
        Assert.Equal(SpotStatus.AlreadyHadTrial, trials.ReserveSpot("earlier@example.com", sent.Code).Status);
        Assert.Equal(0, trials.Spots().Taken);
        // The credit granted before the switch is still theirs.
        Assert.True(trials.GetState(earlier, LedgerFor(clock, earlier.Id)).Active);
    }

    [Fact]
    public void SpotEmailsHaveADailyCeiling()
    {
        var clock = new FixedClock { Now = SpotNow };
        var trials = new FreeTrialStore(_database, SpotOptions(), clock);
        for (int i = 0; i < FreeTrialStore.MaxSpotEmailsPerDay; i++)
            Assert.NotNull(trials.IssueSpotCode($"many{i}@example.com").Code);
        Assert.Equal(SpotStatus.Busy, trials.IssueSpotCode("one-more@example.com").Status);
        clock.Now = clock.Now.AddDays(1).AddMinutes(1);
        Assert.NotNull(trials.IssueSpotCode("one-more@example.com").Code);
    }

    [Fact]
    public void BackupsKeepTheSpotsButNotTheCodesOrTheMailLog()
    {
        var clock = new FixedClock { Now = SpotNow };
        _ = new AxiomAccountStore(_database, clock);
        _ = LedgerFor(clock, "schema");
        var trials = new FreeTrialStore(_database, SpotOptions(), clock);
        Reserve(trials, "winner@example.com");
        Assert.NotNull(trials.IssueSpotCode("pending@example.com").Code);

        string backup = _database + ".backup";
        try
        {
            AccountDatabaseBackup.Create(_database, backup);
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = backup, Pooling = false }.ToString());
            connection.Open();
            long Count(string table)
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT COUNT(*) FROM {table}";
                return (long)command.ExecuteScalar()!;
            }
            Assert.Equal((1L, 0L, 0L), (Count("trial_spot"), Count("trial_spot_code"), Count("trial_spot_mail")));
        }
        finally
        {
            File.Delete(backup);
        }
    }

    [Fact]
    public void SpotSettingsComeFromTheEnvironmentValues()
    {
        var options = FreeTrialOptions.Parse("1000000", null, null, null, "5", "2027-01-08T08:00:00Z");
        Assert.Equal(5, options.Spots);
        Assert.Equal(SpotClose, options.SpotsCloseAt);
        Assert.Equal(0, FreeTrialOptions.Parse("1000000", null, null, null).Spots);
        // A mistyped spot setting must stop the server, not reopen the trial to everyone.
        Assert.Throws<InvalidOperationException>(() => FreeTrialOptions.Parse("1000000", null, null, null, "five", "2027-01-08T08:00:00Z"));
        Assert.Throws<InvalidOperationException>(() => FreeTrialOptions.Parse("1000000", null, null, null, "5", null));
        Assert.Throws<InvalidOperationException>(() => FreeTrialOptions.Parse("1000000", null, null, null, "5", "next Friday"));
    }

    [Fact]
    public async Task TheClaimPageEndpointsHandOutASpotThatTheAppCanThenUse()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var mail = new MailFixture();
        using var stripeHttp = new HttpClient(new StripeFixture());
        using var providerHttp = new HttpClient(new ProviderFixture());
        var clock = new FixedClock { Now = SpotNow };
        await using var gateway = AccountGateway.Create(
            new AccountGatewayOptions(_database, "price_fixture", Signer, null, FreeTrial: SpotOptions(spots: 1),
                BotCheck: (token, _) => Task.FromResult(token == "human")),
            mail, new StripeTestCheckout("sk_test_fixture", stripeHttp),
            new OpenRouterInference("openrouter-fixture", providerHttp), port: 0, clock: clock);
        await gateway.StartAsync(timeout.Token);
        using var http = new HttpClient { BaseAddress = new Uri(gateway.Urls.Single()) };

        async Task<(HttpStatusCode Status, JsonElement Body)> Send(string path, object? body)
        {
            using var response = body is null
                ? await http.GetAsync(path, timeout.Token)
                : await http.PostAsJsonAsync(path, body, timeout.Token);
            string text = await response.Content.ReadAsStringAsync(timeout.Token);
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        var board = await Send("v1/spots", null);
        Assert.Equal((1, 1, true), (board.Body.GetProperty("total").GetInt32(), board.Body.GetProperty("left").GetInt32(),
            board.Body.GetProperty("open").GetBoolean()));
        Assert.DoesNotContain("micros", board.Body.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var bot = await Send("v1/spots/request-code", new { email = "winner@example.com", botToken = "robot" });
        Assert.Equal(HttpStatusCode.Forbidden, bot.Status);
        Assert.Empty(mail.SpotCodes);
        var asked = await Send("v1/spots/request-code", new { email = "winner@example.com", botToken = "human" });
        Assert.Equal(HttpStatusCode.Accepted, asked.Status);
        Assert.Empty(mail.Codes); // the page code is not a sign-in code and is mailed with its own wording

        var wrong = await Send("v1/spots/claim", new { email = "winner@example.com", code = "not-it" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.Status);
        var won = await Send("v1/spots/claim", new { email = "winner@example.com", code = mail.SpotCodes["winner@example.com"] });
        Assert.Equal(HttpStatusCode.OK, won.Status);
        Assert.Equal(1, won.Body.GetProperty("spot").GetInt32());

        var full = await Send("v1/spots/request-code", new { email = "late@example.com", botToken = "human" });
        Assert.Equal(HttpStatusCode.Conflict, full.Status);
        Assert.Equal("spots_full", full.Body.GetProperty("error").GetProperty("code").GetString());

        // The released desktop client now finds the trial button for that email only.
        string v1Url = new Uri(http.BaseAddress, "v1").AbsoluteUri;
        var accountClient = new AxiomAccountClient(AxiomAccountClient.ParseEndpoint(v1Url)!);
        async Task<OpenRouterChatService> SignInAsync(string email)
        {
            await accountClient.RequestCodeAsync(email, timeout.Token);
            var session = (await accountClient.SignInAsync(email, mail.Codes[email], timeout.Token))!;
            var desktop = new OpenRouterChatService();
            desktop.SetManagedEndpoint(v1Url, session.Token);
            return desktop;
        }

        var other = await SignInAsync("late@example.com");
        var otherStatus = await other.ReadAxiomSubscriptionAsync();
        Assert.False(otherStatus!.Trial!.Eligible);
        var refused = await other.StartAxiomTrialAsync(AxiomTrialDevice.ComputeKey("other-machine")!);
        Assert.Equal("trial_unavailable", refused.ErrorCode);

        var winner = await SignInAsync("winner@example.com");
        Assert.True((await winner.ReadAxiomSubscriptionAsync())!.Trial!.Eligible);
        Assert.True((await winner.StartAxiomTrialAsync(AxiomTrialDevice.ComputeKey("winner-machine")!)).Granted);
    }

    [Fact]
    public async Task SpotEndpointsAreAbsentWhenSpotsAreNotConfigured()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        using var stripeHttp = new HttpClient(new StripeFixture());
        using var providerHttp = new HttpClient(new ProviderFixture());
        await using var gateway = AccountGateway.Create(
            new AccountGatewayOptions(_database, "price_fixture", Signer, null, FreeTrial: new FreeTrialOptions(1_000_000)),
            new MailFixture(), new StripeTestCheckout("sk_test_fixture", stripeHttp),
            new OpenRouterInference("openrouter-fixture", providerHttp), port: 0);
        await gateway.StartAsync(timeout.Token);
        using var http = new HttpClient { BaseAddress = new Uri(gateway.Urls.Single()) };
        using var response = await http.GetAsync("v1/spots", timeout.Token);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"success":true}""", HttpStatusCode.OK, "token", true)]
    [InlineData("""{"success":false,"error-codes":["invalid-input-response"]}""", HttpStatusCode.OK, "token", false)]
    [InlineData("oops", HttpStatusCode.InternalServerError, "token", false)]
    [InlineData("""{"success":true}""", HttpStatusCode.OK, "", false)]
    public async Task TheBotCheckPassesOnlyWhatCloudflareAccepts(string reply, HttpStatusCode status, string token, bool expected)
    {
        var handler = new ReplyHandler(status, reply);
        using var http = new HttpClient(handler);
        Assert.Equal(expected, await new TurnstileCheck("secret", http).VerifyAsync(token, CancellationToken.None));
        if (token.Length > 0)
            Assert.Equal("secret=secret&response=token", handler.Sent);
    }

    [Fact]
    public void TheSpotEmailSaysWhereTheCodeGoes()
    {
        using var message = SmtpAxiomSignInEmail.SpotMessage("Yardcat <noreply@example.com>", "winner@example.com", "123456");
        Assert.Contains("Yardcat", message.Subject);
        Assert.Contains("yardcat.app", message.Body);
        Assert.Contains("123456", message.Body);
    }

    private sealed class ReplyHandler(HttpStatusCode status, string reply) : HttpMessageHandler
    {
        public string? Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(reply) };
        }
    }
}
