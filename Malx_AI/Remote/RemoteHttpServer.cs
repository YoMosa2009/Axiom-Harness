using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI.Remote;

internal sealed record RemoteRequest(string Method, string Path, byte[] Body, IPAddress From, CancellationToken Closed);

internal sealed record RemoteAnswer(int Status, string Type = "text/plain; charset=utf-8", byte[]? Body = null);

/// <summary>
/// The small web server for the phone page. It listens on one private address of this computer and only while the remote
/// control is on. Every request must name exactly this address (Host), and every message must come from its own page
/// (Origin), so that no other website open on the phone or this computer can use it.
/// </summary>
internal sealed class RemoteHttpServer : IDisposable
{
    internal const int LongestHead = 16 * 1024, LongestBody = 64 * 1024, MostConnections = 48, MostPerPhone = 16;
    private readonly TcpListener _listener;
    private readonly Func<RemoteRequest, Task<RemoteAnswer>> _answer;
    private readonly CancellationTokenSource _closed = new();
    private readonly ConcurrentDictionary<TcpClient, IPAddress> _open = new();
    private readonly string _host;

    public RemoteHttpServer(IPAddress address, Func<RemoteRequest, Task<RemoteAnswer>> answer)
    {
        if (!RemoteNetworks.IsPrivate(address))
            throw new ArgumentException("The remote control only listens on a private address.", nameof(address));
        _answer = answer;
        _listener = new TcpListener(address, 0);
        if (OperatingSystem.IsWindows())
            _listener.ExclusiveAddressUse = true; // Otherwise another program could listen at the same place.
        _listener.Start(32);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _host = $"{address}:{Port}";
        _ = Task.Run(AcceptAsync);
    }

    public int Port { get; }
    public string Address => $"http://{_host}/";

    /// <summary>How long a connection may take to say what it wants. Short in tests.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(10);

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_closed.Token).ConfigureAwait(false);
                IPAddress from = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                int same = 0;
                foreach (IPAddress other in _open.Values)
                    if (other.Equals(from))
                        same++;
                if (!RemoteNetworks.IsPrivate(from) || _open.Count >= MostConnections || same >= MostPerPhone)
                {
                    client.Dispose();
                    continue;
                }
                _open[client] = from;
                _ = Task.Run(() => ServeAsync(client, from));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client, IPAddress from)
    {
        try
        {
            client.NoDelay = true;
            NetworkStream stream = client.GetStream();
            RemoteAnswer? answer;
            using (var patience = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token))
            {
                patience.CancelAfter(Patience);
                (RemoteRequest? request, answer) = await ReadAsync(stream, from, patience.Token).ConfigureAwait(false);
                if (request == null && answer == null)
                    return;
                patience.CancelAfter(Timeout.InfiniteTimeSpan);
                answer ??= await _answer(request!).ConfigureAwait(false);
            }
            using var sending = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
            sending.CancelAfter(TimeSpan.FromSeconds(30));
            byte[] body = answer.Body ?? [];
            string head = $"HTTP/1.1 {answer.Status} {Reason(answer.Status)}\r\nContent-Type: {answer.Type}\r\nContent-Length: {body.Length}\r\n" + SafetyHeaders + "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), sending.Token).ConfigureAwait(false);
            await stream.WriteAsync(body, sending.Token).ConfigureAwait(false);
            client.Client.Shutdown(SocketShutdown.Send);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            // The phone went away, or the remote control was turned off.
        }
        finally
        {
            _open.TryRemove(client, out _);
            client.Dispose();
        }
    }

    // Nothing from the internet, no other site around it, no guessing of types, nothing kept.
    private const string SafetyHeaders = "Content-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n"
        + "X-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\nCross-Origin-Resource-Policy: same-origin\r\nCross-Origin-Opener-Policy: same-origin\r\nCache-Control: no-store\r\n";

    private static string Reason(int status) => status switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", 409 => "Conflict", 413 => "Content Too Large", 429 => "Too Many Requests", _ => "Error" };

    /// <summary>The request, or the refusal, or neither for something that is no request at all.</summary>
    private async Task<(RemoteRequest?, RemoteAnswer?)> ReadAsync(NetworkStream stream, IPAddress from, CancellationToken token)
    {
        var head = new byte[LongestHead];
        int length = 0, end = -1;
        while (end < 0)
        {
            if (length == head.Length)
                return default;
            int read = await stream.ReadAsync(head.AsMemory(length), token).ConfigureAwait(false);
            if (read == 0)
                return default;
            length += read;
            end = head.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
        }
        string[] lines = Encoding.Latin1.GetString(head, 0, end).Split("\r\n");
        string[] first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || !first[1].StartsWith('/'))
            return default;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines[1..])
        {
            int colon = line.IndexOf(':');
            // The same header twice is how one server is made to read a request in another way than the next.
            if (colon <= 0 || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim()))
                return default;
        }

        if (!headers.TryGetValue("Host", out string? host) || !string.Equals(host, _host, StringComparison.OrdinalIgnoreCase))
            return (null, new RemoteAnswer(403));
        string path = first[1].Split('?', 2)[0];
        if (first[0] == "GET")
            return (new RemoteRequest("GET", path, [], from, _closed.Token), null);
        if (first[0] != "POST")
            return (null, new RemoteAnswer(405));
        if (headers.GetValueOrDefault("Origin") != "http://" + _host || headers.ContainsKey("Transfer-Encoding"))
            return (null, new RemoteAnswer(403));
        if (!int.TryParse(headers.GetValueOrDefault("Content-Length"), System.Globalization.NumberStyles.None, null, out int size))
            return (null, new RemoteAnswer(400));
        if (size > LongestBody)
            return (null, new RemoteAnswer(413));
        var body = new byte[size];
        int have = Math.Min(length - end - 4, size);
        head.AsSpan(end + 4, have).CopyTo(body);
        await stream.ReadExactlyAsync(body.AsMemory(have), token).ConfigureAwait(false);
        return (new RemoteRequest("POST", path, body, from, _closed.Token), null);
    }

    /// <summary>Stops listening and ends every connection at once.</summary>
    public void Dispose()
    {
        if (_closed.IsCancellationRequested)
            return;
        _closed.Cancel();
        _listener.Stop();
        foreach (TcpClient client in _open.Keys)
            client.Dispose();
    }
}
