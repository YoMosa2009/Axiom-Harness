using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Malx_AI.Remote;

/// <summary>What the phone may see of the Workplace, read on the UI thread.</summary>
internal sealed record RemoteSource
{
    public string Title { get; init; } = string.Empty;
    public string Folder { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    /// <summary>What the Workplace is doing, as the cat sees it, and the line that says it.</summary>
    public CatSituation Situation { get; init; }
    public string Detail { get; init; } = string.Empty;
    public bool Running => Situation.Working;
    public IReadOnlyList<WorkplaceChatMessage> Cards { get; init; } = [];
    public RemoteApproval? Approval { get; init; }
    public AskUserRequest? Question { get; init; }
    public RemoteGoal? Goal { get; init; }
    public IReadOnlyList<RemoteChat> Chats { get; init; } = [];
}

/// <param name="Key">The waiting step itself: another one gets another number, so that a late answer never counts for it.</param>
internal sealed record RemoteApproval(object Key, string Title, string Detail, string Reason);
internal sealed record RemoteGoal(string Text, string Status, bool Active, bool Done);
internal sealed record RemoteChat(int Id, string Name, string Folder, bool Open);

/// <summary>The Workplace as the remote control uses it. Everything but <see cref="OnUiAsync"/> is called on the UI thread.</summary>
internal interface IRemoteWorkplace
{
    Task<T> OnUiAsync<T>(Func<Task<T>> work);
    RemoteSource Read();

    /// <summary>These return why it was refused, or null. They follow the same rules as the buttons in the app.</summary>
    Task<string?> SendAsync(string text);
    string? OpenChat(int id);
    Task<string?> UndoAsync(WorkplaceChatMessage message);
    void Approve(bool yes);
    void Answer(IReadOnlyList<AskAnswer> answers);
    void Stop();
    void PauseGoal();
    void ResumeGoal();

    /// <summary>Shows in the app that something was done from the phone.</summary>
    void Note(string text);
}

/// <summary>Keeps what the phones were told, so that each gets only what changed.</summary>
internal sealed class RemoteState
{
    internal const int MostCards = 40, LongestCard = 24_000, LongestDiff = 200_000;
    private readonly ConditionalWeakTable<object, StrongBox<long>> _numbers = [];
    private readonly Dictionary<long, (long Revision, string Hash, object Card)> _cards = [];
    private Dictionary<long, WorkplaceChatMessage> _messages = [];
    private List<long> _order = [];
    private object? _head;
    private string _headHash = string.Empty;
    private long _lastNumber;
    // The phone has a cat of its own: "Done" stays there until the next run, also when somebody sits at the computer.
    private readonly CatMoodTracker _cat = new();

    /// <summary>Goes up with every change.</summary>
    public long Revision { get; private set; }

    public long Number(object item) => _numbers.GetValue(item, _ => new StrongBox<long>(++_lastNumber)).Value;

    /// <summary>The message behind a card the phone names, if it is still shown.</summary>
    public WorkplaceChatMessage? Message(long number) => _messages.GetValueOrDefault(number);

    /// <summary>Takes in the current state. True when something changed.</summary>
    public bool Update(RemoteSource source, DateTime time)
    {
        bool changed = false;
        _cat.Update(source.Situation with { Watched = false }, time, source.Detail);
        var head = new
        {
            title = source.Title, folder = source.Folder, model = source.Model, running = source.Running, mood = _cat.Mood.ToString(),
            shape = CatMoods.Shape(_cat.Mood), eyes = CatMoods.Eyes, words = _cat.Words.Length > 200 ? _cat.Words[..200] + "…" : _cat.Words,
            // The whole text of a command, always: nobody may be asked to allow something they cannot see to the end.
            approval = source.Approval is { } approval ? new { id = Number(approval.Key), title = approval.Title, detail = approval.Detail, reason = approval.Reason } : null,
            question = source.Question is { } question ? new
            {
                id = Number(question),
                pages = question.Questions.Select(page => new { header = page.Header, text = page.Text, many = page.MultiSelect, options = page.Options.Select(option => new { label = option.Label, about = option.Description }) })
            } : null,
            goal = source.Goal is { } goal ? new { text = Clip(goal.Text, 1000), status = goal.Status, active = goal.Active, done = goal.Done } : null,
            chats = source.Chats.Take(60).Select(chat => new { id = chat.Id, name = Clip(chat.Name, 120), folder = chat.Folder, open = chat.Open })
        };
        string hash = Hash(head);
        if (hash != _headHash)
            (_head, _headHash, changed) = (head, hash, true);

        var order = new List<long>();
        var messages = new Dictionary<long, WorkplaceChatMessage>();
        foreach (WorkplaceChatMessage message in source.Cards.TakeLast(MostCards))
        {
            long id = Number(message);
            order.Add(id);
            messages[id] = message;
            var card = new
            {
                id, role = message.Role, label = message.ModelLabel ?? string.Empty, text = Clip(message.Content ?? string.Empty, LongestCard), undo = message.CanUndoFileChanges && !source.Running,
                files = message.FileChanges.Take(200).Select((change, i) => new { n = i, name = change.DisplayPath, kind = change.Kind, plus = change.Additions, minus = change.Removals })
            };
            string cardHash = Hash(card);
            if (_cards.TryGetValue(id, out var before) && before.Hash == cardHash)
                continue;
            changed = true;
            _cards[id] = (Revision + 1, cardHash, card);
        }
        if (!order.SequenceEqual(_order))
            changed = true;
        foreach (long gone in _cards.Keys.Except(order).ToList())
            _cards.Remove(gone);
        (_order, _messages) = (order, messages);
        if (changed)
            Revision++;
        return changed;
    }

    /// <summary>What changed since the revision the phone knows; everything for 0.</summary>
    public object Since(long known) => new
    {
        rev = Revision, head = _head, order = _order,
        cards = _order.Select(id => _cards[id]).Where(card => known <= 0 || known > Revision || card.Revision > known).Select(card => card.Card)
    };

    /// <summary>The lines of one changed file, as the review window shows them.</summary>
    public static object Diff(WorkplaceFileChange change)
    {
        if (change.BeforeText == null || change.AfterText == null)
            return new { name = change.DisplayPath, problem = change.UnavailableReason ?? "No text comparison is available for this file." };
        int length = 0;
        bool cut = false;
        var rows = new List<object>();
        foreach (DiffReviewRow row in DiffReview.BuildRows(change.BeforeText, change.AfterText))
        {
            if ((length += row.Text.Length + 40) > LongestDiff)
            {
                cut = true;
                break;
            }
            rows.Add(new { k = row.Kind.ToString(), t = row.Text, o = row.OldLine, n = row.NewLine, hidden = row.HiddenLines });
        }
        return new { name = change.DisplayPath, rows, cut };
    }

    private static string Clip(string text, int most) => text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)] + "\n\n… (the rest is in the app)";

    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
