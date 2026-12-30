using AxiomSubscriptionGateway;
using Xunit;

namespace Malx_AI.Tests;

/// <summary>What the gateway itself shows people carries the app's name: the sign-in mail and the pages Stripe returns to.</summary>
public sealed class GatewayNameTests : IDisposable
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"gateway-name-{Guid.NewGuid():N}.sqlite");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_database); }
        catch (IOException) { }
    }

    [Fact]
    public void TheSignInMailNamesTheApp()
    {
        using var mail = SmtpAxiomSignInEmail.Message("sender@example.invalid", "reader@example.invalid", "123456");

        Assert.Equal("Your Yardcat sign-in code", mail.Subject);
        Assert.Contains("123456", mail.Body);
        Assert.Contains("Enter this code in Yardcat", mail.Body);
        Assert.DoesNotContain("Axiom", mail.Body);
    }

    [Theory]
    [InlineData("stripe/checkout/complete")]
    [InlineData("stripe/checkout/cancel")]
    [InlineData("stripe/portal/return")]
    public async Task ThePagesAfterStripeNameTheApp(string page)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var unused = new HttpClient();
        await using var gateway = AccountGateway.Create(
            new AccountGatewayOptions(_database, "price_fixture", "whsec_name_fixture", null),
            new NoMail(), new StripeTestCheckout("sk_test_fixture", unused),
            new OpenRouterInference("openrouter-fixture", unused), port: 0);
        await gateway.StartAsync(timeout.Token);
        using var http = new HttpClient();

        string text = await http.GetStringAsync(new Uri(new Uri(gateway.Urls.Single()), page), timeout.Token);

        Assert.Contains("Yardcat", text);
        Assert.DoesNotContain("Axiom", text);
    }

    private sealed class NoMail : IAxiomSignInEmail
    {
        public Task SendCodeAsync(string email, string code, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SendSpotCodeAsync(string email, string code, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
