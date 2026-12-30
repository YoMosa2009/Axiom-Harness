using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Malx_AI.Agent;
using Malx_AI.ComputerUse;

namespace Malx_AI.Remote;

/// <summary>A phone that scanned the code.</summary>
internal sealed class RemotePhone
{
    internal readonly byte[] Up = RemoteSeal.NewKey(), Down = RemoteSeal.NewKey(), Id = RandomNumberGenerator.GetBytes(16);
    internal readonly RemoteReplayWindow Used = new();
    internal readonly CancellationTokenSource Removed = new();
    internal int Open;

    public string Name { get; internal init; } = "Phone";
    public DateTimeOffset Since { get; internal init; }
    public DateTimeOffset LastSeen { get; internal set; }
}

/// <summary>
/// The remote control: a page for the phone, served by this computer in the home network and only while the person has it
/// on. The QR code holds a secret that lets one phone in, once and for a few minutes; that phone then gets keys of its own.
/// Nothing here is saved, and neither the secret, the chat nor the phone's address is ever logged.
/// </summary>
internal sealed class RemoteControl : IDisposable
{
    internal static readonly TimeSpan CodeLasts = TimeSpan.FromMinutes(5), PhoneIsHere = TimeSpan.FromSeconds(40), PhoneForgottenAfter = TimeSpan.FromHours(12), WatchLasts = TimeSpan.FromSeconds(20);
    internal const int MostPhones = 5, MostWrongTries = 10, MostRefusalsAMinute = 60, MostActionsAMinute = 60, LongestMessage = 20_000;
    private static readonly byte[] PairContext = "yardcat remote pair 1"u8.ToArray(), PairedContext = "yardcat remote paired 1"u8.ToArray(), UpContext = "yardcat remote up 1"u8.ToArray(), DownContext = "yardcat remote down 1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IRemoteWorkplace _workplace;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<RemotePhone> _phones = [];
    private readonly Dictionary<IPAddress, Queue<DateTimeOffset>> _refused = [];
    private readonly ConcurrentDictionary<RemotePhone, Queue<DateTimeOffset>> _acted = [];
    private RemoteHttpServer? _server;
    private byte[]? _secret;
    private int _wrongTries;
    private DateTimeOffset _codeUntil;
    private RemoteState _state = new();
    private TaskCompletionSource _news = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _reading;

    public RemoteControl(IRemoteWorkplace workplace, TimeProvider? time = null) => (_workplace, _time) = (workplace, time ?? TimeProvider.System);

    /// <summary>On or off, the code or the phones changed. Comes on any thread.</summary>
    public event Action? Changed;

    /// <summary>How often the Workplace is looked at while a phone watches.</summary>
    internal TimeSpan ReadEvery { get; init; } = TimeSpan.FromMilliseconds(400);

    public bool IsOn { get { lock (_gate) return _server != null; } }

    /// <summary>The address without the secret, or empty.</summary>
    public string Address { get { lock (_gate) return _server?.Address ?? string.Empty; } }

    public DateTimeOffset CodeUntil { get { lock (_gate) return _codeUntil; } }

    /// <summary>What the QR code says, or null when the code was used, ran out, or the remote control is off.</summary>
    public string? Link { get { lock (_gate) return _server != null && CodeWorks() ? _server.Address + "#" + RemoteSeal.ToText(_secret) : null; } }

    /// <summary>The code was given up because somebody tried wrong ones.</summary>
    public bool CodeGivenUp { get { lock (_gate) return _wrongTries >= MostWrongTries; } }

    public IReadOnlyList<RemotePhone> Phones { get { lock (_gate) { ForgetOldPhones(); return [.. _phones]; } } }

    public bool IsHere(RemotePhone phone) => _time.GetUtcNow() - phone.LastSeen < PhoneIsHere;

    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(_secret))]
    private bool CodeWorks() => _secret != null && _time.GetUtcNow() < _codeUntil;

    /// <summary>Turns it on at one private address of this computer, with a fresh code.</summary>
    public void Start(IPAddress address)
    {
        lock (_gate)
        {
            if (_server != null)
                return;
            _server = new RemoteHttpServer(address, AnswerAsync);
            _state = new RemoteState();
            _reading = new CancellationTokenSource();
            _ = Task.Run(() => ReadWorkplaceAsync(_reading.Token));
            MakeCode();
        }
        Changed?.Invoke();
    }

    /// <summary>Turns it off: the server and every connection end at once, and neither code nor keys work any more.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (_server == null)
                return;
            _server.Dispose();
            _server = null;
            DropCode();
            foreach (RemotePhone phone in _phones)
                Forget(phone);
            _phones.Clear();
            _refused.Clear();
            _acted.Clear();
            _reading?.Cancel();
        }
        Changed?.Invoke();
    }

    /// <summary>A new code for one more phone. The one before it stops working.</summary>
    public void NewCode()
    {
        lock (_gate)
        {
            if (_server == null)
                return;
            MakeCode();
        }
        Changed?.Invoke();
    }

    public void Remove(RemotePhone phone)
    {
        lock (_gate)
        {
            _phones.Remove(phone);
            Forget(phone);
        }
        Changed?.Invoke();
    }

    private void MakeCode()
    {
        DropCode();
        _secret = RemoteSeal.NewKey();
        _codeUntil = _time.GetUtcNow() + CodeLasts;
        _wrongTries = 0;
    }

    private void DropCode()
    {
        if (_secret != null)
            CryptographicOperations.ZeroMemory(_secret);
        _secret = null;
    }

    private static void Forget(RemotePhone phone)
    {
        phone.Removed.Cancel();
        CryptographicOperations.ZeroMemory(phone.Up);
        CryptographicOperations.ZeroMemory(phone.Down);
    }

    private void ForgetOldPhones()
    {
        foreach (RemotePhone phone in _phones.Where(phone => _time.GetUtcNow() - phone.LastSeen > PhoneForgottenAfter).ToList())
        {
            _phones.Remove(phone);
            Forget(phone);
        }
    }

    // ── Requests ────────────────────────────────────────────────────────

    private async Task<RemoteAnswer> AnswerAsync(RemoteRequest request)
    {
        if (request.Method == "GET")
            return RemotePage.File(request.Path) ?? new RemoteAnswer(404);
        if (RefusedTooOften(request.From))
            return new RemoteAnswer(429);
        RemoteAnswer answer = request.Path switch
        {
            "/pair" => Pair(request),
            "/m" => await MessageAsync(request).ConfigureAwait(false),
            _ => new RemoteAnswer(404)
        };
        if (answer.Status is 403 or 404)
            lock (_gate)
            {
                if (!_refused.TryGetValue(request.From, out var times) && _refused.Count < 256)
                    _refused[request.From] = times = new Queue<DateTimeOffset>();
                times?.Enqueue(_time.GetUtcNow());
            }
        return answer;
    }

    private bool RefusedTooOften(IPAddress from)
    {
        lock (_gate)
            return _refused.TryGetValue(from, out var times) && Recent(times) >= MostRefusalsAMinute;
    }

    private int Recent(Queue<DateTimeOffset> times)
    {
        while (times.TryPeek(out DateTimeOffset first) && _time.GetUtcNow() - first > TimeSpan.FromMinutes(1))
            times.Dequeue();
        return times.Count;
    }

    private RemoteAnswer Pair(RemoteRequest request)
    {
        byte[] answer;
        lock (_gate)
        {
            if (_server == null || !CodeWorks())
                return new RemoteAnswer(403);
            if (RemoteSeal.Open(_secret, PairContext, request.Body) is not { } text)
            {
                if (++_wrongTries < MostWrongTries)
                    return new RemoteAnswer(403);
                DropCode();
                goto changed;
            }
            string name = "Phone";
            try
            {
                using JsonDocument asked = JsonDocument.Parse(text);
                if (asked.RootElement.TryGetProperty("name", out JsonElement said) && said.ValueKind == JsonValueKind.String)
                    name = TidyName(said.GetString()!);
            }
            catch (JsonException)
            {
                return new RemoteAnswer(400);
            }
            ForgetOldPhones();
            if (_phones.Count >= MostPhones)
                return new RemoteAnswer(409);
            var phone = new RemotePhone { Name = name, Since = _time.GetUtcNow(), LastSeen = _time.GetUtcNow() };
            _phones.Add(phone);
            // The answer names the question it belongs to, by that question's nonce.
            answer = RemoteSeal.Seal(_secret, [.. PairedContext, .. request.Body.AsSpan(0, RemoteSeal.NonceLength)], JsonSerializer.SerializeToUtf8Bytes(new
            {
                id = RemoteSeal.ToText(phone.Id), up = RemoteSeal.ToText(phone.Up), down = RemoteSeal.ToText(phone.Down)
            }));
            DropCode(); // One phone for each code.
        }
        Changed?.Invoke();
        return new RemoteAnswer(200, "application/octet-stream", answer);

    changed:
        Changed?.Invoke();
        return new RemoteAnswer(403);
    }

    /// <summary>A name to show in the list: letters, digits and simple signs, and short.</summary>
    internal static string TidyName(string name)
    {
        string tidy = new(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '.' or '(' or ')').Take(40).ToArray());
        return tidy.Trim().Length == 0 ? "Phone" : tidy.Trim();
    }

    /// <summary>One message: phone (16 bytes), number (8), sealed text. Its answer opens only for this message.</summary>
    private async Task<RemoteAnswer> MessageAsync(RemoteRequest request)
    {
        byte[] body = request.Body;
        if (body.Length < 24 + RemoteSeal.NonceLength + RemoteSeal.TagLength)
            return new RemoteAnswer(403);
        byte[] text, answerContext, down;
        RemotePhone phone;
        lock (_gate)
        {
            ForgetOldPhones();
            if (_phones.Find(known => CryptographicOperations.FixedTimeEquals(known.Id, body.AsSpan(0, 16))) is not { } found
                || RemoteSeal.Open(found.Up, [.. UpContext, .. body.AsSpan(0, 24)], body.AsSpan(24)) is not { } opened)
                return new RemoteAnswer(403);
            // Only now, after the check: a forged message must not use up numbers.
            if (!found.Used.TryUse(BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(16, 8))))
                return new RemoteAnswer(409);
            (phone, text) = (found, opened);
            phone.LastSeen = _time.GetUtcNow();
            if (phone.Open >= 6)
                return new RemoteAnswer(429);
            phone.Open++;
            down = [.. phone.Down];
            answerContext = [.. DownContext, .. body.AsSpan(0, 24 + RemoteSeal.NonceLength)];
        }
        try
        {
            using var over = CancellationTokenSource.CreateLinkedTokenSource(request.Closed, phone.Removed.Token);
            object answer;
            try
            {
                using JsonDocument message = JsonDocument.Parse(text);
                answer = await DoAsync(phone, message.RootElement, over.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                answer = new { problem = "The app did not understand that. Reload the page." };
            }
            over.Token.ThrowIfCancellationRequested();
            return new RemoteAnswer(200, "application/octet-stream", RemoteSeal.Seal(down, answerContext, JsonSerializer.SerializeToUtf8Bytes(answer, Json)));
        }
        finally
        {
            lock (_gate)
                phone.Open--;
        }
    }

    // ── What a phone can do ─────────────────────────────────────────────

    private async Task<object> DoAsync(RemotePhone phone, JsonElement message, CancellationToken token)
    {
        string kind = message.GetProperty("t").GetString() ?? string.Empty;
        if (kind == "watch")
            return await WatchAsync(message.GetProperty("rev").GetInt64(), token).ConfigureAwait(false);
        if (kind != "diff")
        {
            Queue<DateTimeOffset> times = _acted.GetOrAdd(phone, _ => new Queue<DateTimeOffset>());
            lock (times)
            {
                if (Recent(times) >= MostActionsAMinute)
                    return new { problem = "That was a lot at once. Wait a minute." };
                times.Enqueue(_time.GetUtcNow());
            }
        }

        string? problem = await _workplace.OnUiAsync(async () =>
        {
            // Turned off or removed while the message waited for its turn: it no longer counts.
            if (token.IsCancellationRequested)
                return "The remote control is off.";
            RemoteSource now = _workplace.Read();
            switch (kind)
            {
                case "send":
                    string text = (message.GetProperty("text").GetString() ?? string.Empty).Trim();
                    if (text.Length == 0)
                        return "Write a message first.";
                    if (text.Length > LongestMessage)
                        return "That message is too long.";
                    if (ComputerUseMention.IsInvoked(text))
                        return "@ComputerUse can only be started at the computer.";
                    if (now.Question != null)
                        return "Answer the question first.";
                    return await _workplace.SendAsync(text);
                case "approve":
                    if (now.Approval is not { } approval || _state.Number(approval.Key) != message.GetProperty("id").GetInt64())
                        return "That was already answered.";
                    bool yes = message.GetProperty("yes").GetBoolean();
                    _workplace.Approve(yes);
                    _workplace.Note((yes ? "Approved" : "Denied") + " from the phone: " + approval.Title);
                    return null;
                case "answer":
                    if (now.Question is not { } question || _state.Number(question) != message.GetProperty("id").GetInt64())
                        return "That was already answered.";
                    _workplace.Answer(ReadAnswers(question, message.GetProperty("answers")));
                    _workplace.Note("Answered from the phone.");
                    return null;
                case "stop":
                    if (!now.Running)
                        return "Nothing is running.";
                    _workplace.Stop();
                    _workplace.Note("Stopped from the phone.");
                    return null;
                case "pause" when now.Goal is { Active: true }:
                    _workplace.PauseGoal();
                    return null;
                case "resume" when now.Goal is { Active: false, Done: false } && !now.Running:
                    _workplace.ResumeGoal();
                    return null;
                case "pause" or "resume":
                    return "There is nothing to pause or resume right now.";
                case "undo":
                    if (now.Running)
                        return "Wait for the current run to finish, then undo.";
                    if (_state.Message(message.GetProperty("card").GetInt64()) is not { CanUndoFileChanges: true } card || !now.Cards.Contains(card))
                        return "That can no longer be undone.";
                    _workplace.Note("Undo from the phone.");
                    return await _workplace.UndoAsync(card);
                case "open":
                    return _workplace.OpenChat(message.GetProperty("id").GetInt32());
                case "diff":
                    return null;
                default:
                    return "The app did not understand that. Reload the page.";
            }
        }).ConfigureAwait(false);

        if (kind == "diff")
        {
            WorkplaceFileChange? change = await _workplace.OnUiAsync(() => Task.FromResult(
                _state.Message(message.GetProperty("card").GetInt64())?.FileChanges.ElementAtOrDefault(message.GetProperty("file").GetInt32()))).ConfigureAwait(false);
            return change == null ? new { problem = "That change is no longer in the chat." } : RemoteState.Diff(change);
        }
        await ReadOnceAsync().ConfigureAwait(false);
        return problem == null ? new { ok = true } : new { problem };
    }

    /// <summary>Only what the card offers counts as a choice.</summary>
    private static List<AskAnswer> ReadAnswers(AskUserRequest question, JsonElement said)
    {
        var answers = new List<AskAnswer>();
        for (int i = 0; i < question.Questions.Count; i++)
        {
            AskQuestion page = question.Questions[i];
            if (i >= said.GetArrayLength())
            {
                answers.Add(AskAnswer.Skip);
                continue;
            }
            List<int> picked = said[i].GetProperty("picked").EnumerateArray().Select(number => number.GetInt32()).Where(number => number >= 0 && number < page.Options.Count).Distinct().Order().ToList();
            string written = (said[i].GetProperty("text").GetString() ?? string.Empty).Trim();
            if (written.Length > LongestMessage)
                written = written[..LongestMessage];
            if (!page.MultiSelect && picked.Count > 1)
                picked = [picked[0]];
            answers.Add(picked.Count == 0 && written.Length == 0 ? AskAnswer.Skip : new AskAnswer(picked.Select(number => page.Options[number].Label).ToList(), written, false));
        }
        return answers;
    }

    // ── What a phone sees ───────────────────────────────────────────────

    /// <summary>Waits for something new, up to 20 seconds; then the phone asks again.</summary>
    private async Task<object> WatchAsync(long known, CancellationToken token)
    {
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(token);
        enough.CancelAfter(WatchLasts);
        while (true)
        {
            Task news;
            lock (_gate)
            {
                if (_state.Revision > 0 && (known != _state.Revision))
                    return _state.Since(known);
                news = _news.Task;
                Interlocked.Increment(ref _watching);
            }
            try
            {
                await news.WaitAsync(enough.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return new { rev = known, same = true };
            }
            finally
            {
                Interlocked.Decrement(ref _watching);
            }
        }
    }

    private int _watching;

    private async Task ReadWorkplaceAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                if (Volatile.Read(ref _watching) > 0)
                    await ReadOnceAsync().ConfigureAwait(false);
                await Task.Delay(ReadEvery, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ReadOnceAsync()
    {
        try
        {
            await _workplace.OnUiAsync(() =>
            {
                RemoteSource source = _workplace.Read();
                lock (_gate)
                {
                    if (_server == null || !_state.Update(source, _time.GetUtcNow().UtcDateTime))
                        return Task.FromResult(false);
                    TaskCompletionSource told = _news;
                    _news = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    told.SetResult();
                    return Task.FromResult(true);
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            // Only what kind of problem: the message could hold text of the chat.
            _ = BackendLogService.LogEventAsync("Remote.Read", ex.GetType().Name);
        }
    }

    public void Dispose() => Stop();
}
