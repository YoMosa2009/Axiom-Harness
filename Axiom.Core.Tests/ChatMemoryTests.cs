using System.Collections.ObjectModel;
using Axiom.Core;
using Axiom.Core.Chat;
using Malx_AI;
using Xunit;
using static Axiom.Core.Tests.FakeChatServer;

namespace Axiom.Core.Tests;

public sealed class ChatMemoryTests
{
    [Fact]
    public async Task AStandingRuleFromAnEarlierTurnTravelsWithTheQuestion()
    {
        using var server = new FakeChatServer(new Reply(["Done."]));
        var service = new OpenRouterChatService();
        service.SetCustomEndpoint(server.Url, "test-key-not-real-123", "test-model", contextWindowTokens: 32768);
        var messages = new ObservableCollection<ChatMessage>
        {
            new("user", "Never use tables in your answers."),
            new("assistant", "Understood."),
            new("user", "Compare apples and pears."),
        };

        await new CloudChatEngine(service) { ModelId = OpenRouterChatService.CustomEndpointModelId }.SendAsync(messages, [], default);

        var sent = server.Requests[0].GetProperty("messages");
        Assert.Contains("Never use tables", sent[sent.GetArrayLength() - 1].GetProperty("content").ToString());
    }

    // The size of the model is in its name. Small models were sent the last 4 or 12 messages when a request brought no tools.
    [Theory]
    [InlineData("qwen3.5:0.8b")]
    [InlineData("qwen3.5:2b")]
    public async Task ASmallModelOnAnOwnServerIsSentTheStartOfTheChat(string model)
    {
        using var server = new FakeChatServer(new Reply(["Biscuit."]));
        var service = new OpenRouterChatService();
        service.SetCustomEndpoint(server.Url, "test-key-not-real-123", model, contextWindowTokens: 32768);
        List<OpenRouterMessage> messages = [new("user", "My dog is called Biscuit."), new("assistant", "Nice name!")];
        for (int i = 0; i < 7; i++)
            messages.AddRange([new("user", $"Question {i}?"), new("assistant", $"Answer {i}.")]);
        messages.Add(new("user", "What is my dog called?"));

        await service.SendConversationStreamAsync(messages, modelId: OpenRouterChatService.CustomEndpointModelId, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains("Biscuit", server.Requests[0].GetProperty("messages").ToString());
    }

    [Fact]
    public void AChatReopensOnTheBranchThatWasOpen()
    {
        string folder = TestSetup.NewFolder();
        var chats = new ChatLibrary(folder);
        chats.OpenLatest();
        chats.AddUserMessage("Question");
        chats.Current.Messages.Add(new ChatMessage("assistant", "Answer"));
        chats.Save(chats.Current);
        chats.ForkBeforeQuestion(chats.Current.Messages[0], "edit", "Another question");
        chats.AddUserMessage("Another question");
        chats.Save(chats.Current);
        Guid open = chats.ActiveBranchId;

        var reopened = new ChatLibrary(folder);
        reopened.OpenLatest();

        Assert.Equal(open, reopened.ActiveBranchId);
        Assert.Equal("Another question", Assert.Single(reopened.Current.Messages).Content);
    }
}
