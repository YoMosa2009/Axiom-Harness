using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI.Mcp
{
    /// <summary>What was found out about a server's sign-in, before anything was opened or registered.</summary>
    internal sealed record McpSignInPlan(string Issuer, string Resource, string AuthorizationEndpoint, string TokenEndpoint,
        string RegistrationEndpoint, string Scope, bool IssRequired)
    {
        /// <summary>The host of the sign-in page, in its ASCII form so that no look-alike letters are shown.</summary>
        public string Host => McpOAuth.ShownHost(new Uri(AuthorizationEndpoint));
    }

    /// <summary>The server's authorization server no longer takes the sign-in.</summary>
    internal sealed class McpSignInEndedException(string message) : Exception(message);

    /// <summary>
    /// The MCP authorization flow for one server: protected resource metadata (RFC 9728), authorization server metadata
    /// (RFC 8414, OpenID Connect discovery), client registration (RFC 7591), authorization code with PKCE S256, the
    /// resource parameter (RFC 8707) and the issuer check (RFC 9207). Everything read from the network is untrusted:
    /// addresses must be https (http only on this computer), a public server may not name private addresses, no redirect
    /// is followed, and no error message repeats what a server sent beyond an error code.
    /// </summary>
    internal sealed class McpOAuth : IDisposable
    {
        private const int MaxBytes = 256 * 1024;
        private const int MaxToken = 8192;
        private static readonly TimeSpan RequestTime = TimeSpan.FromSeconds(20);

        private readonly Uri _server;
        private readonly bool _public;
        private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
        private readonly HttpClient _http;

        private McpOAuth(Uri server, bool isPublic, Func<string, CancellationToken, Task<IPAddress[]>> resolve)
        {
            _server = server;
            _public = isPublic;
            _resolve = resolve;
            _http = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = !server.IsLoopback,
                ConnectCallback = ConnectAsync,
            })
            { Timeout = Timeout.InfiniteTimeSpan };
        }

        public static Task<IPAddress[]> Resolve(string host, CancellationToken token) => Dns.GetHostAddressesAsync(host, token);

        /// <summary>A server counts as public when every address of its name is. <paramref name="isPublic"/> is for tests.</summary>
        public static async Task<McpOAuth> ForAsync(Uri server, CancellationToken token, bool? isPublic = null,
            Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
        {
            resolve ??= Resolve;
            bool open = isPublic ?? !server.IsLoopback && (await AddressesAsync(resolve, server, token).ConfigureAwait(false)).All(address => !IsPrivate(address));
            return new McpOAuth(server, open, resolve);
        }

        public void Dispose() => _http.Dispose();

        public static string ShownHost(Uri address) =>
            (address.HostNameType == UriHostNameType.IPv6 ? "[" + address.IdnHost + "]" : address.IdnHost) + (address.IsDefaultPort ? string.Empty : ":" + address.Port);

        // ---- Which addresses may be used ------------------------------------------------------

        /// <summary>This computer, the local network, link-local, carrier and other addresses that are not on the internet.</summary>
        public static bool IsPrivate(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6)
                address = address.MapToIPv4();
            byte[] b = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork)
                return b[0] is 0 or 10 or 127 || b[0] >= 224 || b[0] == 169 && b[1] == 254 || b[0] == 172 && b[1] is >= 16 and < 32
                    || b[0] == 192 && (b[1] == 168 || b[1] == 0 && b[2] == 0) || b[0] == 100 && b[1] is >= 64 and < 128 || b[0] == 198 && b[1] is 18 or 19;
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal
                || address.IsIPv6Multicast || (b[0] & 0xfe) == 0xfc)
                return true;
            // Addresses that carry an IPv4 address inside: 6to4, the NAT64 prefix, and the old compatible form.
            if (b[0] == 0x20 && b[1] == 0x02)
                return IsPrivate(new IPAddress(b.AsSpan(2, 4)));
            if (b[0] == 0 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b || b.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0)
                return IsPrivate(new IPAddress(b.AsSpan(12, 4)));
            return false;
        }

        private static async Task<IPAddress[]> AddressesAsync(Func<string, CancellationToken, Task<IPAddress[]>> resolve, Uri address, CancellationToken token)
        {
            string host = address.IdnHost;
            if (IPAddress.TryParse(host, out IPAddress? number))
                return [number];
            try
            {
                IPAddress[] found = await resolve(host, token).ConfigureAwait(false);
                if (found.Length > 0)
                    return found;
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException)
            {
            }
            throw new McpException($"The address of {ShownHost(address)} could not be looked up.");
        }

        private static bool SameOrigin(Uri a, Uri b) => a.Scheme == b.Scheme && a.Port == b.Port && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase);

        /// <summary>The address, when it may be asked or opened; else a message that says why not.</summary>
        internal async Task<Uri> AllowedAsync(string? text, CancellationToken token)
        {
            if (text == null || text.Length > 2000 || !Uri.TryCreate(text, UriKind.Absolute, out Uri? address) || address.UserInfo.Length > 0 || address.Fragment.Length > 0)
                throw new McpException("The server's sign-in information has an address that cannot be used.");
            if (address.Scheme != Uri.UriSchemeHttps && !(address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
                throw new McpException($"The sign-in address at {ShownHost(address)} does not use https, so it is not used.");
            // The server's own address was chosen by the user.
            if (SameOrigin(address, _server))
                return address;
            bool local = address.IsLoopback;
            if (!local && _public)
                local = (await AddressesAsync(_resolve, address, token).ConfigureAwait(false)).Any(IsPrivate);
            if (local && (_public || !_server.IsLoopback))
                throw new McpException($"The server's sign-in information points to a private address ({ShownHost(address)}), so it is not used.");
            return address;
        }

        /// <summary>Connects only to an address that was checked, so a name cannot point elsewhere between check and use.</summary>
        private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken token)
        {
            string host = context.DnsEndPoint.Host;
            IPAddress[] addresses = IPAddress.TryParse(host, out IPAddress? number) ? [number] : await _resolve(host, token).ConfigureAwait(false);
            // A host that is not the one asked for is the system's proxy.
            Uri? asked = context.InitialRequestMessage.RequestUri;
            if (_public && asked != null && !SameOrigin(asked, _server) && string.Equals(asked.IdnHost, host.Trim('[', ']'), StringComparison.OrdinalIgnoreCase)
                && addresses.Any(IsPrivate))
                throw new IOException("a private address");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        // ---- Requests -------------------------------------------------------------------------

        /// <summary>The status and, when the body is a JSON object, the object.</summary>
        private async Task<(int Status, JsonObject? Body)> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string host = ShownHost(request.RequestUri!);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(RequestTime);
            try
            {
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
                using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if (status is >= 300 and < 400)
                    throw new McpException($"{host} sends the sign-in request on to another address, which is not followed.", status: status);
                using Stream body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
                var all = new MemoryStream();
                var buffer = new byte[8192];
                int read;
                while ((read = await body.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
                {
                    if (all.Length + read > MaxBytes)
                        throw new McpException($"{host} sent an answer that is too large.");
                    all.Write(buffer, 0, read);
                }
                JsonObject? json = null;
                try
                {
                    json = JsonNode.Parse(Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length)) as JsonObject;
                    _ = json?.Count; // The same name twice is only noticed here.
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException)
                {
                    json = null;
                }
                return (status, json);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new McpException($"{host} did not answer in time.");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                throw new McpException($"Could not connect to {host} for the sign-in.");
            }
        }

        private Task<(int Status, JsonObject? Body)> GetAsync(Uri address, CancellationToken token) =>
            SendAsync(new HttpRequestMessage(HttpMethod.Get, address), token);

        private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

        private static IReadOnlyList<string> Texts(JsonNode? node) => (node as JsonArray)?.Select(Text).OfType<string>().ToList() ?? [];

        // ---- Discovery ------------------------------------------------------------------------

        /// <summary>A parameter of a WWW-Authenticate header, or null.</summary>
        internal static string? Challenge(string? header, string name)
        {
            if (header == null)
                return null;
            Match found = Regex.Match(header, "(?:^|[\\s,])" + name + "\\s*=\\s*(?:\"((?:[^\"\\\\]|\\\\.)*)\"|([^\\s,\"]+))", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            return !found.Success ? null : found.Groups[1].Success ? found.Groups[1].Value.Replace("\\\"", "\"") : found.Groups[2].Value;
        }

        private static string WellKnown(Uri address, string name, bool insert)
        {
            string origin = address.GetLeftPart(UriPartial.Authority), path = address.AbsolutePath.TrimEnd('/');
            return insert ? $"{origin}/.well-known/{name}{path}" : $"{origin}{path}/.well-known/{name}";
        }

        /// <summary>The plan for a server that answered 401; null when it offers no sign-in.</summary>
        public async Task<McpSignInPlan?> DiscoverAsync(string? header, CancellationToken token)
        {
            string? named = Challenge(header, "resource_metadata");
            string[] places = named != null ? [named]
                : [WellKnown(_server, "oauth-protected-resource", true), _server.GetLeftPart(UriPartial.Authority) + "/.well-known/oauth-protected-resource"];
            JsonObject? resource = null;
            foreach (string place in places.Distinct())
            {
                (int status, JsonObject? found) = await GetAsync(await AllowedAsync(place, token).ConfigureAwait(false), token).ConfigureAwait(false);
                if (status == 200 && found != null)
                {
                    resource = found;
                    break;
                }
            }
            if (resource == null)
                return named == null ? null : throw new McpException("The server asks for a sign-in, but its sign-in information could not be read.");

            // RFC 9728: the document must be about this server, or a part of its address.
            string audience = Text(resource["resource"]) ?? string.Empty;
            if (!Uri.TryCreate(audience, UriKind.Absolute, out Uri? about) || !SameOrigin(about, _server) || about.Fragment.Length > 0
                || about.Query.Length > 0 && about.Query != _server.Query
                || !(_server.AbsolutePath.TrimEnd('/') + "/").StartsWith(about.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal))
                throw new McpException("The server's sign-in information belongs to another address, so it is not used.");

            string issuer = Texts(resource["authorization_servers"]).FirstOrDefault()
                ?? throw new McpException("The server's sign-in information names no sign-in service.");
            Uri home = await AllowedAsync(issuer, token).ConfigureAwait(false);
            if (home.Query.Length > 0)
                throw new McpException("The server's sign-in information has an address that cannot be used.");

            string[] documents = home.AbsolutePath.TrimEnd('/').Length == 0
                ? [WellKnown(home, "oauth-authorization-server", true), WellKnown(home, "openid-configuration", true)]
                : [WellKnown(home, "oauth-authorization-server", true), WellKnown(home, "openid-configuration", true), WellKnown(home, "openid-configuration", false)];
            JsonObject? service = null;
            foreach (string document in documents)
            {
                (int status, JsonObject? found) = await GetAsync(await AllowedAsync(document, token).ConfigureAwait(false), token).ConfigureAwait(false);
                if (status == 200 && found != null)
                {
                    service = found;
                    break;
                }
            }
            string shown = ShownHost(home);
            if (service == null)
                throw new McpException($"{shown} publishes no sign-in information.");
            if (Text(service["issuer"]) != issuer)
                throw new McpException($"The sign-in information of {shown} names another issuer, so it is not used.");
            if (!Texts(service["code_challenge_methods_supported"]).Contains("S256"))
                throw new McpException($"{shown} does not offer PKCE with S256, so Yardcat does not sign in there.");

            async Task<string> Endpoint(string name, bool needed)
            {
                if (Text(service[name]) is { } value)
                    return (await AllowedAsync(value, token).ConfigureAwait(false)).AbsoluteUri;
                return needed ? throw new McpException($"The sign-in information of {shown} is incomplete.") : string.Empty;
            }

            // The server's own wish first, else what it says it supports.
            string scope = Challenge(header, "scope") ?? string.Join(' ', Texts(resource["scopes_supported"]));
            if (Texts(service["scopes_supported"]).Contains("offline_access") && !scope.Split(' ').Contains("offline_access"))
                scope = (scope + " offline_access").Trim();
            if (scope.Length > 2000 || scope.Any(c => c is < ' ' or > '~'))
                scope = string.Empty;

            return new McpSignInPlan(issuer, audience, await Endpoint("authorization_endpoint", true).ConfigureAwait(false),
                await Endpoint("token_endpoint", true).ConfigureAwait(false), await Endpoint("registration_endpoint", false).ConfigureAwait(false),
                scope, service["authorization_response_iss_parameter_supported"] is JsonValue flag && flag.TryGetValue(out bool yes) && yes);
        }

        // ---- Sign-in --------------------------------------------------------------------------

        private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));

        private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        /// <summary>An error code a server sent, or empty: its own words are never shown.</summary>
        private static string Code(string? error) => error != null && Regex.IsMatch(error, "^[A-Za-z0-9_.-]{1,60}$") ? error : string.Empty;

        private static string Said(string? error) => Code(error) is { Length: > 0 } code ? $" ({code})" : string.Empty;

        private static bool Plain(string? value, int max) => value is { Length: > 0 } && value.Length <= max && value.All(c => c is >= ' ' and <= '~');

        /// <summary>
        /// Registers where needed, opens the sign-in page in the browser, takes its answer on 127.0.0.1 and exchanges the
        /// code. <paramref name="clientId"/> is the one the user typed, or empty.
        /// </summary>
        public async Task<OwnSignIn> SignInAsync(McpSignInPlan plan, string clientId, Action<string> openBrowser, TimeSpan patience, CancellationToken token)
        {
            using var back = new LoopbackServer();
            string redirect = $"http://127.0.0.1:{back.Port}/callback";
            var signIn = new OwnSignIn
            {
                Issuer = plan.Issuer, Resource = plan.Resource, TokenEndpoint = plan.TokenEndpoint,
                ClientId = clientId, Scope = plan.Scope, Host = plan.Host,
            };
            if (signIn.ClientId.Length == 0)
                await RegisterAsync(plan, redirect, signIn, token).ConfigureAwait(false);

            string verifier = Random(), state = Random();
            var query = new List<(string, string)>
            {
                ("response_type", "code"), ("client_id", signIn.ClientId), ("redirect_uri", redirect),
                ("code_challenge", Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))), ("code_challenge_method", "S256"),
                ("state", state), ("resource", plan.Resource),
            };
            if (plan.Scope.Length > 0)
                query.Add(("scope", plan.Scope));
            Uri page = await AllowedAsync(plan.AuthorizationEndpoint, token).ConfigureAwait(false);
            string address = page.AbsoluteUri + (page.Query.Length == 0 ? "?" : "&")
                + string.Join("&", query.Select(pair => pair.Item1 + "=" + Uri.EscapeDataString(pair.Item2)));
            try
            {
                openBrowser(address);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or PlatformNotSupportedException)
            {
                throw new McpException("The browser could not be opened.");
            }

            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
            waiting.CancelAfter(patience);
            LoopbackRequest request;
            try
            {
                request = await back.NextAsync("/callback", waiting.Token).ConfigureAwait(false) ?? throw new McpException("The sign-in was not finished.");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new McpException("The sign-in was not finished in time.");
            }

            string? code = request.Query("code"), error = request.Query("error"), issuer = request.Query("iss");
            // Nothing else in the answer counts before these two are right.
            string? wrong = request.Query("state") != state ? "The answer did not belong to this sign-in, so it was not used."
                : issuer != null && issuer != plan.Issuer || issuer == null && plan.IssRequired ? "The answer came from another issuer than expected, so it was not used."
                : error != null ? "The sign-in was refused" + Said(error) + "."
                : string.IsNullOrEmpty(code) ? "The sign-in service sent no code." : null;
            byte[] html = Encoding.UTF8.GetBytes("<!DOCTYPE html><meta charset=\"utf-8\"><title>Yardcat</title><body style=\"font-family:system-ui;padding:48px\"><p>"
                + (wrong == null ? "Signed in. You can close this tab and return to Yardcat." : "The sign-in did not complete. Return to Yardcat.") + "</p>");
            await request.AnswerAsync(wrong == null ? 200 : 400, "text/html; charset=utf-8", html).ConfigureAwait(false);
            if (wrong != null)
                throw new McpException(wrong);

            await TokensAsync(signIn, new()
            {
                ["grant_type"] = "authorization_code", ["code"] = code!, ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
            }, token).ConfigureAwait(false);
            return signIn;
        }

        private async Task RegisterAsync(McpSignInPlan plan, string redirect, OwnSignIn signIn, CancellationToken token)
        {
            string host = plan.Host;
            if (plan.RegistrationEndpoint.Length == 0)
                throw new McpException($"{host} does not register apps by itself. Open Edit and enter a client ID.");
            var request = new HttpRequestMessage(HttpMethod.Post, await AllowedAsync(plan.RegistrationEndpoint, token).ConfigureAwait(false))
            {
                Content = new StringContent(new JsonObject
                {
                    ["client_name"] = "Yardcat",
                    ["application_type"] = "native",
                    ["redirect_uris"] = new JsonArray(redirect),
                    ["grant_types"] = new JsonArray("authorization_code", "refresh_token"),
                    ["response_types"] = new JsonArray("code"),
                    ["token_endpoint_auth_method"] = "none",
                }.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            (int status, JsonObject? body) = await SendAsync(request, token).ConfigureAwait(false);
            string? id = Text(body?["client_id"]);
            if (status is not (200 or 201) || !Plain(id, 1000))
                throw new McpException($"{host} did not register Yardcat{Said(Text(body?["error"]))}. Open Edit and enter a client ID.");
            signIn.ClientId = id!;
            string? secret = Text(body!["client_secret"]);
            if (Plain(secret, 2000))
            {
                signIn.ClientSecret = secret!;
                signIn.BasicAuth = Text(body["token_endpoint_auth_method"]) != "client_secret_post";
            }
        }

        /// <summary>One request to the token address; fills in the tokens.</summary>
        private async Task TokensAsync(OwnSignIn signIn, Dictionary<string, string> form, CancellationToken token)
        {
            Uri address = await AllowedAsync(signIn.TokenEndpoint, token).ConfigureAwait(false);
            form["client_id"] = signIn.ClientId;
            form["resource"] = signIn.Resource;
            var request = new HttpRequestMessage(HttpMethod.Post, address);
            if (signIn.ClientSecret.Length > 0 && signIn.BasicAuth)
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(
                    Uri.EscapeDataString(signIn.ClientId) + ":" + Uri.EscapeDataString(signIn.ClientSecret))));
            else if (signIn.ClientSecret.Length > 0)
                form["client_secret"] = signIn.ClientSecret;
            request.Content = new FormUrlEncodedContent(form);

            (int status, JsonObject? body) = await SendAsync(request, token).ConfigureAwait(false);
            string host = ShownHost(address);
            if (status != 200)
            {
                string error = Code(Text(body?["error"]));
                if (form["grant_type"] == "refresh_token" && error is "invalid_grant" or "invalid_client" or "unauthorized_client")
                    throw new McpSignInEndedException($"Your sign-in has ended{Said(error)}.");
                throw new McpException($"{host} did not give a token{Said(error)}.", status: status);
            }
            string? access = Text(body?["access_token"]), refresh = Text(body?["refresh_token"]);
            if (!Plain(access, MaxToken) || access!.Contains(' ') || refresh != null && !Plain(refresh, MaxToken)
                || Text(body!["token_type"]) is { } type && !type.Equals("bearer", StringComparison.OrdinalIgnoreCase))
                throw new McpException($"{host} sent a token that cannot be used.");
            signIn.AccessToken = access;
            // A new refresh token replaces the old one; without a new one the old one stays good.
            if (refresh != null)
                signIn.RefreshToken = refresh;
            int seconds = body["expires_in"] is JsonValue number && number.TryGetValue(out int value) && value > 0 ? value : 0;
            signIn.ExpiresAtUtc = seconds == 0 ? DateTime.MaxValue : DateTime.UtcNow.AddSeconds(Math.Max(5, seconds - 60));
        }

        public Task RefreshAsync(OwnSignIn signIn, CancellationToken token) =>
            TokensAsync(signIn, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = signIn.RefreshToken }, token);
    }
}
