using Axiom.Core.Local;
using Malx_AI;
using Xunit;
using static Malx_AI.LocalChatPrompting;

namespace Axiom.Core.Tests;

/// <summary>What a small local model is shown of the chat. Builds prompts only; no model is loaded.</summary>
public sealed class SmallModelHistoryTests
{
    private const string Sub = "Qwen3.5-0.8B-Q4_0.gguf";
    private const string Compact = "Qwen3.5-2B-Q4_0.gguf";

    // The conversation of SmallModelMeasure's "remember the start".
    private static readonly string[] Cooking =
    [
        "How long do I boil an egg?", "About eight minutes for a hard yolk.", "And rice?", "Around twelve minutes, then let it rest.",
        "What goes well with rice?", "Beans, vegetables or fish.", "How do I keep it from sticking?", "Rinse it first and use enough water.",
        "Thanks, that helps.", "You're welcome.",
    ];

    private static List<ChatMessage> Chat(params string[] turns) =>
        turns.Select((text, index) => new ChatMessage(index % 2 == 0 ? "user" : "assistant", text)).ToList();

    private static string Prompt(string model, List<ChatMessage> chat)
    {
        LocalRequest request = LocalRequest.Build(new LocalRequestInput(model, model, 8192,
            new LocalChatSettings(LocalModelDefaults.SystemPrompt, 0.7f, 0.05f), chat));
        List<(string Role, string Content)> turns = BuildChatMlHistoryTurns(request.History);
        if (turns.Count > 0 && turns[^1].Content == request.UserText)
            turns.RemoveAt(turns.Count - 1);
        return BuildStrictChatMlPrompt(request.SystemPrompt, turns, request.ModelUserText);
    }

    [Theory]
    [InlineData(Sub)]
    [InlineData(Compact)]
    public void TheFirstMessageIsStillThereInTheMeasuredChat(string model)
    {
        string prompt = Prompt(model, Chat(["My dog is called Biscuit.", "Nice name!", .. Cooking, "What is my dog called?"]));

        Assert.Contains("My dog is called Biscuit.", prompt);
    }

    [Theory]
    [InlineData(Sub)]
    [InlineData(Compact)]
    public void NothingTheUserSaidIsDroppedWhileItFits(string model)
    {
        string long1 = "My notes: " + new string('n', 1200) + " The code is 7741.";
        string prompt = Prompt(model, Chat(["My dog is called Biscuit.", "Nice name!", long1, "Noted.", .. Cooking, .. Cooking, "What is my dog called?"]));

        Assert.Contains("Biscuit", prompt);
        Assert.Contains(long1, prompt);
        foreach (string said in Cooking.Where((_, index) => index % 2 == 0))
            Assert.Contains(said, prompt);
    }

    [Theory]
    [InlineData(false, 3600)]
    [InlineData(true, 31_200)]
    public void LongAnswersGiveWayBeforeTheUsersMessages(bool compact, int budget)
    {
        var chat = new List<ChatMessage>();
        for (int i = 0; i < 20; i++)
        {
            chat.Add(new ChatMessage("user", $"Question number {i}?"));
            chat.Add(new ChatMessage("assistant", $"Answer {i}. " + new string('a', budget / 4)));
        }

        List<ChatMessage> kept = compact ? ReduceHistoryForCompactLocalModel(chat) : ReduceHistoryForSubOneB(chat);

        Assert.Equal(20, kept.Count(message => message.Role == "user"));
        Assert.Equal(40, kept.Count);
        Assert.InRange(kept.Sum(message => message.Content.Length), 1, budget);
        Assert.StartsWith("Answer 19.", kept[^1].Content);
        Assert.True(kept[^1].Content.Length > kept[1].Content.Length, "The newest answer is the last to be shortened.");
    }

    [Theory]
    [InlineData(false, 3600)]
    [InlineData(true, 31_200)]
    public void WhenEvenTheQuestionsAreTooManyTheOldestGo(bool compact, int budget)
    {
        List<ChatMessage> chat = Chat(Enumerable.Range(0, 2000).Select(i => $"Message number {i} of this chat.").ToArray());

        List<ChatMessage> kept = compact ? ReduceHistoryForCompactLocalModel(chat) : ReduceHistoryForSubOneB(chat);

        Assert.InRange(kept.Sum(message => message.Content.Length), 1, budget);
        Assert.Equal("user", kept[0].Role);
        Assert.Equal(chat[^1].Content, kept[^1].Content);
    }
}
