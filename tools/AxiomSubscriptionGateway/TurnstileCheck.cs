using System.Text.Json;

namespace AxiomSubscriptionGateway;

/// <summary>Cloudflare Turnstile on the claim page. Anything but a clear yes is a no.</summary>
internal sealed class TurnstileCheck(string secret, HttpClient? http = null)
{
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly HttpClient _http = http ?? Shared;

    public async Task<bool> VerifyAsync(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048)
            return false;
        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["secret"] = secret, ["response"] = token });
            using var response = await _http.PostAsync("https://challenges.cloudflare.com/turnstile/v0/siteverify", form, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return false;
            using var reply = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return reply.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return false;
        }
    }
}
