using Malx_AI;
using Malx_AI.Agent;
using Xunit;
using static Axiom.Core.Tests.FakeChatServer;

namespace Axiom.Core.Tests;

public sealed class AgentRepeatedRequestTests
{
    // "continue" sent twice: the second one is a new request, not the one already in the history.
    [Fact]
    public async Task ARequestWithTheWordsOfAnEarlierOneIsStillSent()
    {
        using var server = new FakeChatServer(new Reply(["Done."]));
        var service = new OpenRouterChatService();
        service.SetCustomEndpoint(server.Url, "test-key-not-real-123", "test-model", contextWindowTokens: 32768);
        // As the Workplace hands it over: the current request is the last turn.
        var model = new CloudAgentModel(service, "test-model", "Agent.", [("user", "continue"), ("assistant", "Step one."), ("user", "continue")]);

        await model.NextAsync("continue", [], default);

        var messages = server.Requests[0].GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal("user", messages[^1].GetProperty("role").GetString());
        Assert.Equal("continue", messages[^1].GetProperty("content").ToString());
        Assert.Equal(4, messages.Count);
    }
}
