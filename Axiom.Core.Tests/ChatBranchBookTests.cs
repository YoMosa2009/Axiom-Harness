using Axiom.Core.Chat;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

public sealed class ChatBranchBookTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("branches").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static ChatSession Chat(int id, params string[] texts)
    {
        var chat = new ChatSession($"Chat{id}") { Id = id };
        for (int i = 0; i < texts.Length; i++)
            chat.Messages.Add(new ChatMessage(i % 2 == 0 ? "user" : "assistant", texts[i]));
        return chat;
    }

    private static string Texts(IEnumerable<ChatMessage> messages) => string.Join(",", messages.Select(m => m.Content));

    [Fact]
    public void ABranchBelongsToTheChatItWasMadeIn()
    {
        var book = new ChatBranchBook(_folder);
        ChatSession first = Chat(1, "a1", "a2"), second = Chat(2, "b1", "b2");
        ChatBranch branch = book.Fork(first, 1, 0, "Edit");

        Assert.DoesNotContain(book.Of(second.Id).Items, b => b.Id == branch.Id);
        Assert.Null(book.Switch(second, branch.Id));
    }

    [Fact]
    public void MainKeepsTheMessagesAChatAlreadyHad()
    {
        var book = new ChatBranchBook(_folder);
        ChatSession chat = Chat(1, "a1", "a2", "a3", "a4");
        book.Fork(chat, 2, 2, "Regenerate");

        Assert.Equal("a1,a2,a3,a4", Texts(book.Switch(chat, book.Of(1).Items[0].Id)!));
    }

    [Fact]
    public void ForkingAndSwitchingBackAndForthLosesNothingAndSurvivesARestart()
    {
        var book = new ChatBranchBook(_folder);
        ChatSession chat = Chat(1, "a1", "a2", "a3", "a4");
        book.Fork(chat, 2, 2, "Edit");
        chat.Messages.Clear();
        foreach (string text in new[] { "a1", "a2", "edited", "reply" })
            chat.Messages.Add(new ChatMessage("user", text));
        book.Save(chat);

        var reopened = new ChatBranchBook(_folder);
        ChatBranches branches = reopened.Of(1);
        Guid main = branches.Items[0].Id, edit = branches.Items[1].Id;
        Assert.Equal("a1,a2,a3,a4", Texts(reopened.Switch(chat, main)!));
        ChatSession shown = Chat(1, "a1", "a2", "a3", "a4", "a5");
        Assert.Equal("a1,a2,edited,reply", Texts(reopened.Switch(shown, edit)!));
        Assert.Equal("a1,a2,a3,a4,a5", Texts(ChatBranches.Open(reopened.Of(1).Items[0])));
    }

    [Fact]
    public void AStopInTheMiddleOfASwitchDoesNotOverwriteTheOtherBranch()
    {
        var library = new ChatLibrary(_folder);
        library.StartNew();
        int id = library.Current.Id;
        foreach (string text in new[] { "a1", "a2" })
            library.Current.Messages.Add(new ChatMessage("user", text));
        library.BranchFrom(library.Current.Messages[0]);
        library.Current.Messages.Add(new ChatMessage("user", "other"));
        library.Save(library.Current);
        Guid main = library.Branches[0].Id, other = library.ActiveBranchId;
        string file = Path.Combine(_folder, $"chat_{id}.json"), before = File.ReadAllText(file);

        library.OpenBranch(main);
        File.WriteAllText(file, before); // The computer went off after the branches were written and before the chat was.

        var reopened = new ChatLibrary(_folder);
        Assert.True(reopened.Open(id));
        Assert.Equal("a1,other", Texts(reopened.Current.Messages));
        Assert.Equal(other, reopened.ActiveBranchId);
        reopened.Save(reopened.Current);
        Assert.Equal("a1,a2", Texts(ChatBranches.Open(reopened.Branches[0])));
        reopened.OpenBranch(main);
        Assert.Equal("a1,a2", Texts(reopened.Current.Messages));
    }

    [Fact]
    public void MessagesCapturedBeforeASwitchStayInTheirOwnBranch()
    {
        var book = new ChatBranchBook(_folder);
        ChatSession chat = Chat(1, "a1", "a2");
        ChatBranch edit = book.Fork(chat, 1, 1, "Edit");
        ChatSession captured = Chat(1, "a1", "typed in the branch");
        captured.BranchId = book.Of(1).ActiveId;
        Guid main = book.Of(1).Items[0].Id;
        book.Switch(captured, main);

        captured.BranchId = edit.Id; // A save that began before the switch comes through only now.
        book.Save(captured);

        Assert.Equal("a1,a2", Texts(ChatBranches.Open(book.Of(1).Items[0])));
        Assert.Equal("a1,typed in the branch", Texts(ChatBranches.Open(book.Of(1).Items[1])));
    }

    [Fact]
    public void DeletingAChatDeletesItsBranchesOnly()
    {
        var book = new ChatBranchBook(_folder);
        ChatSession first = Chat(1, "a1", "a2"), second = Chat(2, "b1", "b2");
        ChatBranch gone = book.Fork(first, 1, 0, "Edit");
        book.Fork(second, 1, 0, "Edit");
        book.Save(second);

        Assert.Contains(gone.Id, book.Delete(1));

        var reopened = new ChatBranchBook(_folder);
        Assert.Empty(reopened.Of(1).Items);
        Assert.Equal(2, reopened.Of(2).Items.Count);
        Assert.Empty(Directory.GetFiles(_folder, "branches_1.*"));
    }

    private static ChatBranch Old(string name, params ChatMessage[] messages) =>
        new() { Name = name, Messages = messages.Select(ChatBranchStates.FromMessage).ToList() };

    [Fact]
    public void TheOldSingleListIsHandedOutByTheMessagesAndTheRestIsKept()
    {
        var book = new ChatBranchBook(_folder);
        ChatSession first = Chat(1, "a1", "a2"), second = Chat(2, "b1", "b2");
        ChatBranch ofFirst = Old("Edit: x", first.Messages[0], new ChatMessage("user", "x"));
        ChatBranch ofSecond = Old("Main", second.Messages[0], new ChatMessage("user", "lost"));
        ChatBranch mixed = Old("Regenerate", first.Messages[0], second.Messages[0]);
        ChatBranch stranger = Old("Branch", new ChatMessage("user", "from a chat that is gone"));
        ChatBranch empty = Old("Main");
        ChatBranch copy = Old("Main", first.Messages.ToArray());

        List<ChatBranch> unknown = book.Adopt([ofFirst, ofSecond, mixed, stranger, empty, copy], [first, second]);

        Assert.Equal([mixed, stranger, empty], unknown);
        Assert.Equal(["Main", "Edit: x"], book.Of(1).Items.Select(b => b.Name));
        Assert.Equal(["Main", "Main (earlier)"], book.Of(2).Items.Select(b => b.Name));
        // Nothing is opened: the open branch of each chat is the chat as it was.
        Assert.Equal("a1,a2", Texts(ChatBranches.Open(book.Of(1).Active!)));
        Assert.Equal("b1,b2", Texts(ChatBranches.Open(book.Of(2).Active!)));
        // A second start with the same old list adds nothing.
        var again = new ChatBranchBook(_folder);
        again.Adopt([ofFirst], [first, second]);
        Assert.Equal(2, again.Of(1).Items.Count);
    }

    [Fact]
    public void ASlowJobDoesNotCutTheMessagesOfAChatOpenedMeanwhile()
    {
        ChatSession then = Chat(1, "a1", "a2", "a3"), other = Chat(2, "b1", "b2", "b3");

        Assert.True(ChatBranches.SameAt(then.Messages, then.Messages, [0, 1]));
        Assert.False(ChatBranches.SameAt(other.Messages, then.Messages, [0, 1]));
        Assert.False(ChatBranches.SameAt(Chat(2).Messages, then.Messages, [0]));
    }
}
