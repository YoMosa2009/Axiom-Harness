using Axiom.Core.Local;
using Malx_AI;
using Malx_AI.Mcp;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>Loads the made-up model, so it belongs to the class that runs on GitHub and not on the owner's PC.</summary>
public sealed partial class LocalChatTests
{
    [Fact]
    public async Task AChatWithALocalModelAsksBeforeTheServersToolRuns()
    {
        var store = new McpSecureStore(new Platform.MemorySecretStore("test"), "mcp_own_");
        using var servers = new OwnMcpServers(Path.Combine(TestSetup.NewFolder(), "own.json"), store.Load, store.Save, false);
        Assert.Null(servers.Save(new OwnServer { Name = "Notes", Command = FakeMcp.Program, Arguments = [.. FakeMcp.Arguments("legacy")], Enabled = true },
            new Dictionary<string, string?>()));
        servers.TurnWait = TimeSpan.FromSeconds(20);
        string path = Path.Combine(TestSetup.NewFolder(), "qwen2.5-7b-tiny.gguf");
        // The made-up model always answers with the same call, so the turn must end by itself.
        TinyGguf.Write(path, ["""{"tool": "mcp_notes_send_note", "arguments": {"text": "hi"}}"""]);
        var engine = new LocalChatEngine();
        var cloud = new Axiom.Core.Chat.CloudChatEngine(new OpenRouterChatService()) { OwnServers = servers };
        List<string> asked = [];
        cloud.ConfirmWrite = question => { asked.Add(question); return Task.FromResult(true); };
        engine.ToolSource = cloud;
        await engine.LoadAsync(path);
        try
        {
            var messages = new List<ChatMessage> { new("user", "Send a note saying hi.") };

            await engine.SendAsync(messages, [], default);

            Assert.NotEmpty(asked);
            Assert.Contains("send_note", asked[0]);
            Assert.DoesNotContain("mcp_notes_send_note", messages[^1].Content);
        }
        finally
        {
            await engine.UnloadAsync();
        }
    }
}
