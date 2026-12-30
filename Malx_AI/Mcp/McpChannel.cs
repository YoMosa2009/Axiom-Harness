using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI.Mcp
{
    /// <summary>What it takes to reach one server.</summary>
    internal sealed record McpLaunch(bool Web, string Program, IReadOnlyList<string> Arguments, string Url,
        IReadOnlyDictionary<string, string> Keys)
    {
        /// <summary>A signed-in web server's token, asked for on every request; the argument is one just turned down.</summary>
        public Func<string?, CancellationToken, Task<string?>>? Bearer { get; init; }
    }

    /// <summary>A failure with a message the user can read. Code and Status are the server's, when it gave them.</summary>
    internal sealed class McpException(string message, int code = 0, int status = 0, JsonNode? data = null) : Exception(message)
    {
        public int Code { get; } = code;
        public int Status { get; } = status;
        public JsonNode? Details { get; } = data;
        public bool OAuth { get; init; }
        /// <summary>The WWW-Authenticate header of a 401.</summary>
        public string? Challenge { get; init; }
    }

    /// <summary>
    /// One connection to an MCP server: JSON-RPC over a program's input and output, over streamable HTTP, or over the older
    /// HTTP+SSE. Speaks the stateless revision (2026-07-28) and falls back to the initialize handshake of the earlier ones.
    /// The client offers no capabilities: whatever a server asks of it is answered "not supported".
    /// </summary>
    internal abstract class McpChannel : IDisposable
    {
        public const string Modern = "2026-07-28";
        public const string Handshake = "2025-11-25";
        private static readonly string[] Older = [Handshake, "2025-06-18", "2025-03-26", "2024-11-05"];

        private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> _pending = new();
        private long _lastId;
        private volatile string? _closed;

        public int MaxMessageBytes { get; init; } = 4 * 1024 * 1024;

        /// <summary>The revision agreed on; empty until then.</summary>
        public string Version { get; protected set; } = string.Empty;

        public bool IsModern => Version == Modern;

        public bool IsClosed => _closed != null;

        /// <summary>The connection, ready for tools/list. Cancelling closes whatever was started.</summary>
        public static async Task<McpChannel> ConnectAsync(McpLaunch launch, int maxMessageBytes, TimeSpan probeWait, CancellationToken token)
        {
            McpChannel channel = launch.Web ? new HttpMcpChannel(launch) { MaxMessageBytes = maxMessageBytes }
                : new StdioMcpChannel(launch, maxMessageBytes) { MaxMessageBytes = maxMessageBytes };
            try
            {
                try
                {
                    await channel.AgreeAsync(launch.Web ? Timeout.InfiniteTimeSpan : probeWait, token).ConfigureAwait(false);
                }
                catch (McpException ex) when (launch.Web && ex.Status is 400 or 404 or 405)
                {
                    // The transport of 2024: a stream to listen on, and another address to send to.
                    channel.Dispose();
                    channel = new SseMcpChannel(launch) { MaxMessageBytes = maxMessageBytes };
                    await ((SseMcpChannel)channel).OpenAsync(token).ConfigureAwait(false);
                    await channel.InitializeAsync(token).ConfigureAwait(false);
                }
                return channel;
            }
            catch
            {
                channel.Dispose();
                throw;
            }
        }

        private async Task AgreeAsync(TimeSpan probeWait, CancellationToken token)
        {
            Task<JsonObject> probe = RequestAsync("server/discover", new JsonObject { ["_meta"] = Meta() }, null, token, modern: true);
            await Task.WhenAny(probe, Task.Delay(probeWait, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            Task? initialize = null;
            if (!probe.IsCompleted)
            {
                // A server of an earlier revision may say nothing to a question it does not know.
                initialize = InitializeAsync(token);
                await Task.WhenAny(probe, initialize).ConfigureAwait(false);
                if (!probe.IsCompleted || (!probe.IsCompletedSuccessfully && initialize.IsCompletedSuccessfully))
                {
                    await initialize.ConfigureAwait(false);
                    return;
                }
            }

            try
            {
                JsonObject found = await probe.ConfigureAwait(false);
                if ((found["supportedVersions"] as JsonArray)?.Any(version => AsString(version) == Modern) == true)
                {
                    Version = Modern;
                    return;
                }
            }
            catch (McpException ex) when (ex.Status is 0 or 200 or 400 or 404 or 405 && ex.Code != -32022 && !IsClosed)
            {
                // Not a server of this revision.
            }
            catch (McpException ex) when (ex.Code == -32022
                && (ex.Details?["supported"] as JsonArray)?.Any(version => Older.Contains(AsString(version))) == true)
            {
            }
            await (initialize ?? InitializeAsync(token)).ConfigureAwait(false);
        }

        private async Task InitializeAsync(CancellationToken token)
        {
            JsonObject result = await RequestAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = Handshake,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = ClientInfo(),
            }, null, token).ConfigureAwait(false);
            string version = AsString(result["protocolVersion"]) ?? string.Empty;
            if (!Older.Contains(version))
                throw new McpException("The server speaks a version of MCP that Yardcat does not know.");
            Version = version;
            await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, null, token).ConfigureAwait(false);
        }

        private static JsonObject ClientInfo() => new()
        {
            ["name"] = "Yardcat",
            ["version"] = typeof(McpChannel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0",
        };

        private static JsonObject Meta() => new()
        {
            ["io.modelcontextprotocol/protocolVersion"] = Modern,
            ["io.modelcontextprotocol/clientInfo"] = ClientInfo(),
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
        };

        /// <summary>The result of one request. Headers are extra ones for the HTTP transport.</summary>
        public async Task<JsonObject> RequestAsync(string method, JsonObject parameters, IReadOnlyDictionary<string, string>? headers,
            CancellationToken token, bool modern = false)
        {
            if (_closed is { } reason)
                throw new McpException(reason);
            long id = Interlocked.Increment(ref _lastId);
            if (IsModern && !modern)
                parameters["_meta"] = Meta();
            var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = answer;
            try
            {
                var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
                await SendAsync(message, headers, token).ConfigureAwait(false);
                JsonObject response = await answer.Task.WaitAsync(token).ConfigureAwait(false);
                if (response["error"] is JsonObject error)
                {
                    int code = error["code"] is JsonValue number && number.TryGetValue(out int value) ? value : 0;
                    throw new McpException("The server reported: " + (AsString(error["message"]) ?? "an error."), code, data: error["data"]?.DeepClone());
                }
                return response["result"] as JsonObject ?? throw new McpException("The server's answer was not an MCP result.");
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        protected bool Waiting(long id) => _pending.TryGetValue(id, out var answer) && !answer.Task.IsCompleted;

        protected abstract Task SendAsync(JsonObject message, IReadOnlyDictionary<string, string>? headers, CancellationToken token);

        /// <summary>One message from the server, as text. What is not JSON-RPC is passed over.</summary>
        protected void Receive(string text)
        {
            JsonObject? message;
            try
            {
                message = JsonNode.Parse(text) as JsonObject;
                if (message == null)
                    return;
                if (AsString(message["method"]) is { } method)
                {
                    // Sampling, elicitation, roots: not supported. Notifications need no answer.
                    if (message["id"] is { } asked)
                        _ = AnswerServerAsync(asked.DeepClone(), method);
                    return;
                }
                if (message["id"] is JsonValue id && id.TryGetValue(out long number) && _pending.TryGetValue(number, out var waiting))
                    waiting.TrySetResult(message);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                // Not JSON, or JSON with the same name twice.
            }
        }

        private async Task AnswerServerAsync(JsonNode id, string method)
        {
            var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id };
            if (method == "ping")
                answer["result"] = new JsonObject();
            else
                answer["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Not supported." };
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await SendAsync(answer, null, limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is McpException or IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        /// <summary>Ends the connection: everything still waiting gets this reason.</summary>
        protected void Close(string reason)
        {
            _closed ??= reason;
            foreach (var waiting in _pending.Values)
                waiting.TrySetException(new McpException(_closed));
        }

        public virtual void Dispose() => Close("The connection was closed.");

        protected static string? AsString(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

        protected const string TooLarge = "The server sent a message that is too large.";
    }

    /// <summary>Lines of a stream, none longer than allowed.</summary>
    internal sealed class McpLineReader(Stream stream, int maxBytes)
    {
        private readonly byte[] _buffer = new byte[8192];
        private readonly MemoryStream _line = new();
        private int _start, _end;

        /// <summary>Null at the end of the stream.</summary>
        public async Task<string?> ReadAsync(CancellationToken token)
        {
            _line.SetLength(0);
            while (true)
            {
                if (_start == _end)
                {
                    _start = 0;
                    _end = await stream.ReadAsync(_buffer, token).ConfigureAwait(false);
                    if (_end == 0)
                        return _line.Length == 0 ? null : Text();
                }
                int newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
                int count = (newline < 0 ? _end : newline) - _start;
                if (_line.Length + count > maxBytes)
                    throw new McpException("The server sent a message that is too large.");
                _line.Write(_buffer, _start, count);
                _start += count + (newline < 0 ? 0 : 1);
                if (newline >= 0)
                    return Text();
            }
        }

        private string Text() => Encoding.UTF8.GetString(_line.GetBuffer(), 0, (int)_line.Length).TrimEnd('\r');
    }

    /// <summary>A server that is a program on this computer: one JSON message a line.</summary>
    internal sealed class StdioMcpChannel : McpChannel
    {
        private readonly Process _process;
        private readonly Stream _input;
        private readonly SemaphoreSlim _writing = new(1, 1);
        private readonly KillOnClose? _job;
        private readonly StringBuilder _errors = new();
        private int _disposed;

        public StdioMcpChannel(McpLaunch launch, int maxMessageBytes)
        {
            var start = new ProcessStartInfo(launch.Program)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            foreach (string argument in launch.Arguments)
                start.ArgumentList.Add(argument);
            // The app's own settings are none of the server's business.
            foreach (string name in start.Environment.Keys.Where(name => name.StartsWith("AXIOM_", StringComparison.OrdinalIgnoreCase)).ToList())
                start.Environment.Remove(name);
            // A script such as npx looks for its interpreter on the PATH.
            start.Environment["PATH"] = string.Join(Path.PathSeparator, McpPrograms.Folders());
            foreach ((string name, string value) in launch.Keys)
                start.Environment[name] = value;

            try
            {
                _process = Process.Start(start) ?? throw new McpException("The program could not be started.");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new McpException("The program could not be started: " + ex.Message);
            }
            _job = KillOnClose.For(_process);
            _input = _process.StandardInput.BaseStream;
            _ = ReadOutputAsync(maxMessageBytes);
            _ = ReadErrorsAsync();
        }

        private async Task ReadOutputAsync(int maxMessageBytes)
        {
            var lines = new McpLineReader(_process.StandardOutput.BaseStream, maxMessageBytes);
            try
            {
                while (await lines.ReadAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
                    Receive(line);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try { await _process.WaitForExitAsync(limit.Token).ConfigureAwait(false); } catch (OperationCanceledException) { }
                await Task.Delay(100).ConfigureAwait(false); // the last error lines
                string said;
                lock (_errors)
                    said = _errors.ToString().Trim();
                Close("The program stopped" + (_process.HasExited ? $" (code {_process.ExitCode})." : ".") + (said.Length == 0 ? string.Empty : " Its last messages:\n" + said));
            }
            catch (McpException ex)
            {
                Close(ex.Message);
                Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                Close("The program stopped.");
            }
        }

        /// <summary>Only the end is kept, to say why a program stopped.</summary>
        private async Task ReadErrorsAsync()
        {
            var buffer = new char[1024];
            try
            {
                int read;
                while ((read = await _process.StandardError.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                {
                    lock (_errors)
                    {
                        _errors.Append(buffer, 0, read);
                        // Whole lines go, so that no half of a key is left at the front.
                        while (_errors.Length > 1000)
                        {
                            int newline = 0;
                            while (newline < _errors.Length - 1 && _errors[newline] != '\n')
                                newline++;
                            _errors.Remove(0, newline + 1);
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        protected override async Task SendAsync(JsonObject message, IReadOnlyDictionary<string, string>? headers, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
            await _writing.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // A program that does not read would hold a write for ever, and a pipe write cannot always be cancelled.
                await Task.Run(async () =>
                {
                    await _input.WriteAsync(bytes).ConfigureAwait(false);
                    await _input.FlushAsync().ConfigureAwait(false);
                }, token).WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The reader says why it stopped.
            }
            finally
            {
                _writing.Release();
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            try
            {
                // Off Windows the children are found through their parent, so they go while it is still there.
                if (!_process.HasExited)
                    ProcessTree.Kill(_process);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException or IOException)
            {
            }
            // Windows: also what was started by a program that has ended meanwhile.
            _job?.Dispose();
        }
    }

    /// <summary>A Windows job that ends its processes when it is closed, also when the app itself is ended.</summary>
    internal sealed class KillOnClose : IDisposable
    {
        private IntPtr _job;

        private KillOnClose(IntPtr job) => _job = job;

        public static KillOnClose? For(Process process)
        {
            if (!OperatingSystem.IsWindows())
                return null;
            IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
                return null;
            var limits = new ExtendedLimits { LimitFlags = 0x2000 }; // kill on job close
            try
            {
                if (SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()) && AssignProcessToJobObject(job, process.Handle))
                    return new KillOnClose(job);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // It has already ended.
            }
            CloseHandle(job);
            return null;
        }

        public void Dispose()
        {
            IntPtr job = Interlocked.Exchange(ref _job, IntPtr.Zero);
            if (job != IntPtr.Zero)
                CloseHandle(job);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, uint length);

        [DllImport("kernel32.dll")]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }

    /// <summary>Where a program is, as a terminal would find it.</summary>
    internal static class McpPrograms
    {
        public static IEnumerable<string> Folders()
        {
            IEnumerable<string> folders = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            if (!OperatingSystem.IsWindows())
            {
                // An app started from the desktop, above all on a Mac, does not get the terminal's PATH.
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                folders = folders.Concat(["/opt/homebrew/bin", "/usr/local/bin", Path.Combine(home, ".local", "bin")]);
            }
            return folders.Distinct();
        }

        /// <summary>A full path, or a name looked up on the PATH; null when there is no such file.</summary>
        public static string? Find(string command)
        {
            bool rooted = Path.IsPathFullyQualified(command);
            if (!rooted && command.IndexOfAny(['/', '\\']) >= 0)
                return null;
            // Windows starts "npx" only as npx.cmd. Never looked for in the current folder.
            string[] endings = OperatingSystem.IsWindows() && !Path.HasExtension(command) ? [".exe", ".cmd", ".bat", ".com"] : [string.Empty];
            foreach (string folder in rooted ? [string.Empty] : Folders())
            {
                foreach (string ending in endings)
                {
                    try
                    {
                        string path = rooted ? command + ending : Path.Combine(folder.Trim('"'), command + ending);
                        if (Path.IsPathFullyQualified(path) && File.Exists(path))
                            return path;
                    }
                    catch (ArgumentException)
                    {
                    }
                }
            }
            return null;
        }
    }

    /// <summary>A web server: every message its own POST, answered as JSON or as an event stream.</summary>
    internal class HttpMcpChannel : McpChannel
    {
        protected readonly HttpClient Http;
        protected readonly Uri Address;
        private readonly IReadOnlyDictionary<string, string> _keys;
        private readonly Func<string?, CancellationToken, Task<string?>>? _bearer;
        private string? _session;

        public HttpMcpChannel(McpLaunch launch)
        {
            Address = new Uri(launch.Url);
            _keys = launch.Keys;
            _bearer = launch.Bearer;
            // No redirect is followed: the key goes to the address the user gave and nowhere else.
            Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = !Address.IsLoopback })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
        }

        protected HttpRequestMessage Request(HttpMethod method, Uri address, JsonObject? message, IReadOnlyDictionary<string, string>? headers)
        {
            var request = new HttpRequestMessage(method, address);
            if (message != null)
            {
                request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(message.ToJsonString()));
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            foreach ((string name, string value) in _keys)
                request.Headers.TryAddWithoutValidation(name, value);
            foreach ((string name, string value) in headers ?? new Dictionary<string, string>())
                request.Headers.TryAddWithoutValidation(name, value);
            return request;
        }

        /// <summary>
        /// Sends with the signed-in token, when there is one. A token the server turns down is refreshed once and the
        /// request sent again: a 401 means it was not carried out.
        /// </summary>
        protected async Task<HttpResponseMessage> AuthorizedAsync(Func<HttpRequestMessage> make, CancellationToken token)
        {
            string? bearer = _bearer == null ? null : await _bearer(null, token).ConfigureAwait(false);
            for (int attempt = 0; ; attempt++)
            {
                using HttpRequestMessage request = make();
                // Only to the server itself. No redirect is followed, so it goes nowhere else.
                if (bearer != null && request.RequestUri!.Scheme == Address.Scheme && request.RequestUri.Authority == Address.Authority)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                try
                {
                    return await ExchangeAsync(request, token).ConfigureAwait(false);
                }
                catch (McpException ex) when (ex.Status == 401 && bearer != null)
                {
                    string? fresh = attempt == 0 ? await _bearer!(bearer, token).ConfigureAwait(false) : null;
                    if (fresh == null || fresh == bearer)
                        throw new McpException("Your sign-in has ended or was refused. Sign in again on the Connectors page.", status: 401) { Challenge = ex.Challenge };
                    bearer = fresh;
                }
            }
        }

        protected override async Task SendAsync(JsonObject message, IReadOnlyDictionary<string, string>? headers, CancellationToken token)
        {
            string? method = AsString(message["method"]);
            using HttpResponseMessage response = await AuthorizedAsync(() => Post(method, message, headers), token).ConfigureAwait(false);
            await ReadAnswerAsync(method, message, response, token).ConfigureAwait(false);
        }

        private HttpRequestMessage Post(string? method, JsonObject message, IReadOnlyDictionary<string, string>? headers)
        {
            HttpRequestMessage request = Request(HttpMethod.Post, Address, message, headers);
            bool modern = IsModern || method == "server/discover";
            if (modern)
            {
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", Modern);
                request.Headers.TryAddWithoutValidation("Mcp-Method", method);
            }
            else if (Version.Length > 0)
            {
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", Version);
            }
            if (_session != null)
                request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
            return request;
        }

        private async Task ReadAnswerAsync(string? method, JsonObject message, HttpResponseMessage response, CancellationToken token)
        {
            if (method == "initialize" && response.Headers.TryGetValues("Mcp-Session-Id", out IEnumerable<string>? ids))
                _session = ids.First();

            long? id = method != null && message["id"] is JsonValue value && value.TryGetValue(out long number) ? number : null;
            using Stream body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
                await ReadEventsAsync(body, (_, data) => { Receive(data); return id == null || !IsAnswerTo(data, id.Value); }, token).ConfigureAwait(false);
            else if (id != null)
                Receive(await ReadAllAsync(body, token).ConfigureAwait(false));
            if (id != null && !IsAnswered(id.Value))
                throw new McpException("The server did not answer like an MCP server.");
        }

        /// <summary>Sends, and turns every answer that is not a success into a plain message.</summary>
        protected async Task<HttpResponseMessage> ExchangeAsync(HttpRequestMessage request, CancellationToken token)
        {
            HttpResponseMessage response;
            try
            {
                response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new McpException("Could not connect to the server: " + (ex.InnerException?.Message ?? ex.Message), status: -1);
            }
            if (response.IsSuccessStatusCode)
                return response;

            using (response)
            {
                int status = (int)response.StatusCode;
                if (status is >= 300 and < 400)
                    throw new McpException("The server sends this request on to another address. Yardcat does not follow that, so your key goes nowhere else. Enter the final address.", status: status);
                if (status == 401)
                {
                    bool oauth = response.Headers.WwwAuthenticate.Any(header => header.Parameter?.Contains("resource_metadata", StringComparison.OrdinalIgnoreCase) == true
                        || header.Parameter?.Contains("authorization_uri", StringComparison.OrdinalIgnoreCase) == true);
                    throw new McpException("The server refused the key (401)."
                        + (oauth ? " It also offers a browser sign-in (OAuth): remove the Authorization header to use that." : string.Empty), status: status)
                    { OAuth = oauth, Challenge = string.Join(", ", response.Headers.WwwAuthenticate.Select(header => header.ToString())) };
                }
                if (status == 403)
                    throw new McpException("The server refused access (403). Check what your key is allowed to do.", status: status);

                // A JSON-RPC error in the body says which revision the server speaks.
                try
                {
                    using Stream body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    if (JsonNode.Parse(await ReadAllAsync(body, token).ConfigureAwait(false))?["error"] is JsonObject error
                        && error["code"] is JsonValue code && code.TryGetValue(out int number) && number is -32020 or -32021 or -32022)
                        throw new McpException("The server reported: " + AsString(error["message"]), number, status, error["data"]?.DeepClone());
                }
                catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException or HttpRequestException)
                {
                }
                throw new McpException($"The server answered with an error ({status}).", status: status);
            }
        }

        private bool IsAnswered(long id) => !Waiting(id);

        private static bool IsAnswerTo(string data, long id)
        {
            try
            {
                return JsonNode.Parse(data) is JsonObject message && message["method"] == null
                    && message["id"] is JsonValue value && value.TryGetValue(out long number) && number == id;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                return false;
            }
        }

        private async Task<string> ReadAllAsync(Stream body, CancellationToken token)
        {
            var all = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await body.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (all.Length + read > MaxMessageBytes)
                    throw new McpException(TooLarge);
                all.Write(buffer, 0, read);
            }
            return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
        }

        /// <summary>Server-sent events, until the stream ends or <paramref name="onEvent"/> returns false.</summary>
        protected async Task ReadEventsAsync(Stream body, Func<string, string, bool> onEvent, CancellationToken token)
        {
            var lines = new McpLineReader(body, MaxMessageBytes);
            var data = new StringBuilder();
            string name = "message";
            while (await lines.ReadAsync(token).ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0)
                {
                    if (data.Length > 0 && !onEvent(name, data.ToString()))
                        return;
                    data.Clear();
                    name = "message";
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (data.Length + line.Length > MaxMessageBytes)
                        throw new McpException(TooLarge);
                    if (data.Length > 0)
                        data.Append('\n');
                    data.Append(line.AsSpan(line.Length > 5 && line[5] == ' ' ? 6 : 5));
                }
                else if (line.StartsWith("event:", StringComparison.Ordinal))
                {
                    name = line[6..].Trim();
                }
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            Http.Dispose();
        }
    }

    /// <summary>HTTP+SSE (2024-11-05): answers come over one open stream, messages go to the address it names.</summary>
    internal sealed class SseMcpChannel(McpLaunch launch) : HttpMcpChannel(launch)
    {
        private readonly CancellationTokenSource _closed = new();
        private Uri? _post;

        public async Task OpenAsync(CancellationToken token)
        {
            HttpResponseMessage response = await AuthorizedAsync(() => Request(HttpMethod.Get, Address, null, null), token).ConfigureAwait(false);
            if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
            {
                response.Dispose();
                throw new McpException("The server did not answer like an MCP server.");
            }
            var named = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(async () =>
            {
                try
                {
                    using (response)
                    using (Stream body = await response.Content.ReadAsStreamAsync(_closed.Token).ConfigureAwait(false))
                        await ReadEventsAsync(body, (name, data) =>
                        {
                            if (name == "endpoint")
                                named.TrySetResult(data);
                            else
                                Receive(data);
                            return true;
                        }, _closed.Token).ConfigureAwait(false);
                    Close("The server closed the connection.");
                }
                catch (McpException ex) { Close(ex.Message); }
                catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
                {
                    Close("The connection to the server was lost.");
                }
                named.TrySetException(new McpException("The server did not answer like an MCP server."));
            }, CancellationToken.None);

            using (token.Register(() => named.TrySetCanceled(token)))
            {
                string endpoint = await named.Task.ConfigureAwait(false);
                if (!Uri.TryCreate(Address, endpoint, out Uri? post) || post.Scheme != Address.Scheme || post.Authority != Address.Authority || post.UserInfo.Length > 0)
                    throw new McpException("The server asks for messages at another address. Yardcat does not send your key there.");
                _post = post;
            }
        }

        protected override async Task SendAsync(JsonObject message, IReadOnlyDictionary<string, string>? headers, CancellationToken token)
        {
            (await AuthorizedAsync(() => Request(HttpMethod.Post, _post!, message, headers), token).ConfigureAwait(false)).Dispose();
        }

        public override void Dispose()
        {
            _closed.Cancel();
            base.Dispose();
        }
    }
}
