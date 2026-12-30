using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI.Mcp
{
    /// <summary>
    /// Browser sign-in for the user's own web servers. A server that answers 401 and publishes its sign-in information
    /// gets a button that names the host of the sign-in page; nothing is registered or opened before it is pressed. The
    /// tokens are in the key store next to the server's keys and go only to the server's own address.
    /// </summary>
    internal sealed partial class OwnMcpServers
    {
        // Under _gate: what the settings page shows. The tokens themselves are only in the key store.
        private readonly Dictionary<string, McpSignInPlan> _plans = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _signedIn = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CancellationTokenSource> _signingIn = new(StringComparer.Ordinal);
        // One refresh of a server's tokens at a time: a refresh token works once.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _refreshing = new(StringComparer.Ordinal);
        // Under _keyGate: every token seen, so that none is shown when a server repeats it.
        private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);

        public TimeSpan SignInTimeout { get; set; } = TimeSpan.FromMinutes(5);
        /// <summary>Opens the sign-in page. Each app or test may replace it.</summary>
        public Action<string> OpenBrowser { get; set; } = url => McpHttp.OpenBrowser(url);
        /// <summary>Only for tests, which have no public addresses.</summary>
        internal bool? ServerIsPublic { get; set; }
        internal Func<string, CancellationToken, Task<IPAddress[]>>? ResolveName { get; set; }

        private Task<McpOAuth> OAuthAsync(OwnServer server, CancellationToken token) =>
            McpOAuth.ForAsync(new Uri(server.Url), token, ServerIsPublic, ResolveName);

        private static bool HasOwnAuthorization(OwnServer server) => server.KeyNames.Contains("Authorization", StringComparer.OrdinalIgnoreCase);

        private OwnServer? Server(string id)
        {
            lock (_gate)
                return _servers.FirstOrDefault(server => server.Id == id)?.Copy();
        }

        /// <summary>The saved sign-in of the server as it is now, or null. Takes _keyGate.</summary>
        private OwnSignIn? SignInOf(OwnServer server)
        {
            OwnSignIn signIn;
            lock (_keyGate)
            {
                if (!Keys().OwnServers.TryGetValue(server.Id, out OwnServerSecrets? saved) || saved.Target != Target(server)
                    || saved.SignIn is not { AccessToken.Length: > 0 } found)
                    return null;
                Seen(signIn = found);
            }
            lock (_gate)
                _signedIn[server.Id] = signIn.Host;
            return signIn;
        }

        private void Seen(OwnSignIn signIn)
        {
            foreach (string value in new[] { signIn.AccessToken, signIn.RefreshToken, signIn.ClientSecret })
                if (value.Length >= 8)
                    _tokens.Add(value);
        }

        /// <summary>Saves or removes a sign-in, unless the server was changed or removed meanwhile.</summary>
        private bool Keep(OwnServer server, OwnSignIn? signIn, string? clientIdIssuer = null)
        {
            lock (_keyGate)
            {
                McpConnectorStateFile state = Keys();
                if (!state.OwnServers.TryGetValue(server.Id, out OwnServerSecrets? saved) || saved.Target != Target(server))
                    return false;
                saved.SignIn = signIn;
                if (clientIdIssuer != null)
                    saved.ClientIdIssuer = clientIdIssuer;
                if (signIn != null)
                    Seen(signIn);
                Store(state);
            }
            lock (_gate)
            {
                if (signIn != null)
                    _signedIn[server.Id] = signIn.Host;
                else
                    _signedIn.Remove(server.Id);
            }
            return true;
        }

        /// <summary>Reads which servers are signed in, for the settings page. Call it off the UI thread.</summary>
        public void ReadSignIns()
        {
            foreach (OwnServer server in Servers.Where(server => server.Web))
                SignInOf(server);
            Changed?.Invoke();
        }

        private OwnServerStatus WithSignIn(string id, OwnServerStatus status)
        {
            if (_signingIn.ContainsKey(id))
                return status with { SigningIn = true, Message = "Waiting for you to sign in in your browser…" };
            if (_signedIn.ContainsKey(id))
                return status with { SignedIn = true };
            return _plans.TryGetValue(id, out McpSignInPlan? plan) ? status with { SignInHost = plan.Host } : status;
        }

        /// <summary>After a 401: finds out whether a browser sign-in is offered. Returns what to show.</summary>
        private async Task<string> RefusedAsync(OwnServer server, McpException refused, CancellationToken token)
        {
            if (!server.Web || HasOwnAuthorization(server))
                return refused.Message;
            McpSignInPlan? plan;
            try
            {
                using McpOAuth oauth = await OAuthAsync(server, token).ConfigureAwait(false);
                plan = await oauth.DiscoverAsync(refused.Challenge, token).ConfigureAwait(false);
            }
            catch (McpException ex)
            {
                return ex.Message;
            }
            catch (OperationCanceledException)
            {
                return "The server did not answer in time.";
            }
            if (plan == null)
                return refused.Message;

            OwnSignIn? held = SignInOf(server);
            // A token the server no longer takes and that cannot be refreshed is of no use.
            if (held != null)
                Keep(server, null);
            lock (_gate)
            {
                _signedIn.Remove(server.Id);
                if (plan.RegistrationEndpoint.Length == 0 && server.ClientId.Length == 0)
                {
                    _plans.Remove(server.Id);
                    return $"Sign-in needed. {plan.Host} does not register apps by itself. Open Edit and enter a client ID.";
                }
                _plans[server.Id] = plan;
            }
            return $"Sign-in needed. This server asks you to sign in at {plan.Host} in your browser.";
        }

        /// <summary>
        /// Signs in at the host the button named. Null when it worked, else what went wrong. Call it off the UI thread.
        /// </summary>
        public async Task<string?> SignInAsync(string id, string host, CancellationToken token)
        {
            OwnServer? server = Server(id);
            McpSignInPlan? plan;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            lock (_gate)
            {
                if (server == null || !_plans.TryGetValue(id, out plan) || plan.Host != host)
                    return "The sign-in information changed. Test the server again.";
                if (_disposed || !_signingIn.TryAdd(id, cancel))
                    return "A sign-in for this server is already open.";
            }
            Changed?.Invoke();
            try
            {
                if (!_persistentKeys)
                    return "Yardcat keeps sign-ins only in the system's key store. It is not available.";
                lock (_keyGate)
                {
                    if (!Keys().OwnServers.TryGetValue(id, out OwnServerSecrets? saved) || saved.Target != Target(server))
                        return "The key store is locked, or the server was changed outside this page. Open Edit and save it again.";
                    if (server.ClientId.Length > 0 && saved.ClientIdIssuer.Length > 0 && saved.ClientIdIssuer != plan.Issuer)
                        return "The sign-in moved to another service than the one your client ID was used with. Open Edit, check the client ID and save.";
                }
                using McpOAuth oauth = await OAuthAsync(server, cancel.Token).ConfigureAwait(false);
                OwnSignIn signIn = await oauth.SignInAsync(plan, server.ClientId, OpenBrowser, SignInTimeout, cancel.Token).ConfigureAwait(false);
                cancel.Token.ThrowIfCancellationRequested();
                if (!Keep(server, signIn, server.ClientId.Length > 0 ? plan.Issuer : null))
                    return "The server was changed while you were signing in. Sign in again.";
                lock (_gate)
                {
                    _plans.Remove(id);
                    Stop(id);
                }
                return null;
            }
            catch (OperationCanceledException)
            {
                return "The sign-in was cancelled.";
            }
            catch (McpException ex)
            {
                return Short(ex.Message, 500);
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or System.IO.IOException or InvalidOperationException)
            {
                return "The sign-in did not work on this computer.";
            }
            finally
            {
                lock (_gate)
                    _signingIn.Remove(id);
                Changed?.Invoke();
            }
        }

        public void CancelSignIn(string id)
        {
            lock (_gate)
                if (_signingIn.TryGetValue(id, out CancellationTokenSource? cancel))
                    cancel.Cancel();
        }

        /// <summary>Removes the tokens from this computer. Call it off the UI thread.</summary>
        public void SignOut(string id)
        {
            CancelSignIn(id);
            if (Server(id) is not { } server)
                return;
            Keep(server, null);
            lock (_gate)
            {
                _signedIn.Remove(id);
                Stop(id);
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// The token for a request. <paramref name="refused"/> is one the server has just turned down. Null when there is
        /// no sign-in that works.
        /// </summary>
        private async Task<string?> BearerAsync(OwnServer server, string? refused, CancellationToken token)
        {
            SemaphoreSlim one = _refreshing.GetOrAdd(server.Id, _ => new SemaphoreSlim(1, 1));
            await one.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (SignInOf(server) is not { } signIn)
                    return null;
                bool stale = refused == signIn.AccessToken || refused == null && DateTime.UtcNow >= signIn.ExpiresAtUtc;
                if (!stale)
                    return signIn.AccessToken;
                if (signIn.RefreshToken.Length == 0)
                {
                    Keep(server, null);
                    return null;
                }
                OwnSignIn next = signIn.Copy();
                try
                {
                    using McpOAuth oauth = await OAuthAsync(server, token).ConfigureAwait(false);
                    await oauth.RefreshAsync(next, token).ConfigureAwait(false);
                }
                catch (McpSignInEndedException)
                {
                    Keep(server, null);
                    Changed?.Invoke();
                    return null;
                }
                return Keep(server, next) ? next.AccessToken : null;
            }
            finally
            {
                one.Release();
            }
        }

        /// <summary>For a server with a saved sign-in: how the connection gets its token.</summary>
        private Func<string?, CancellationToken, Task<string?>>? Bearer(OwnServer server) =>
            server.Web && !HasOwnAuthorization(server) && SignInOf(server) != null
                ? (refused, token) => BearerAsync(server, refused, token) : null;

        /// <summary>Under _gate, when a server is changed, removed or the app closes.</summary>
        private void ForgetSignIn(string id)
        {
            _plans.Remove(id);
            _signedIn.Remove(id);
            if (_signingIn.TryGetValue(id, out CancellationTokenSource? cancel))
                cancel.Cancel();
        }
    }
}
