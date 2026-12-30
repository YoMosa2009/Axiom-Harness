using Malx_AI;
using Malx_AI.Agent;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>Small-model handling for a model on the person's own server.</summary>
public sealed class ServedModelSizeTests
{
    [Theory]
    [InlineData("""{"data":[{"id":"/models/a.gguf","meta":{"n_params":751000000}}]}""", "mine", 751000000L)]
    [InlineData("""{"details":{"parameter_size":"7.6B"},"model_info":{}}""", "qwen:7b", 7600000000L)]
    [InlineData("""{"model_info":{"general.parameter_count":3200000000}}""", "x", 3200000000L)]
    [InlineData("""{"models":[{"name":"small:1b","details":{"parameter_size":"999.89M"}}]}""", "small:1b", 999890000L)]
    [InlineData("""{"models":[{"name":"other:70b","details":{"parameter_size":"70B"}}]}""", "small:1b", null)]
    [InlineData("""{"data":[{"id":"a","meta":{"n_params":1}},{"id":"b","meta":{"n_params":2}}]}""", "c", null)]
    public void ReadsTheSizeAServerReportsForTheModelAskedFor(string json, string model, long? expected) =>
        Assert.Equal(expected, CustomEndpointMetadataParser.Parse(json, model).ParameterCount);

    [Theory]
    [InlineData("qwen3:0.6b", "SubOneB")]
    [InlineData("gemma-4-E2B-it", "OneToFourB")]
    [InlineData("smollm2:360m", "SubOneB")]
    [InlineData("llama3.1:8b", "FourToTenB")]
    [InlineData("qwen3.5-35b-a3b", "TenBPlus")]
    [InlineData("some-model-1m", null)]
    [InlineData("my-model", null)]
    public void TakesTheSizeFromTheModelIdWhenTheServerSaysNothing(string model, string? expected) =>
        Assert.Equal(expected, LocalModelCapabilityProfile.ForServedModel(model, null)?.SizeClass.ToString());

    [Fact]
    public void ASmallServedModelGetsTheSmallModelHandlingAndOthersDoNot()
    {
        LocalModelCapabilityProfile? Sized(long? parameters) => LocalModelCapabilityProfile.ForServedModel("m", parameters);
        Assert.Equal(AgentTier.Micro, AgentPromptBuilder.TierFor(Sized(500_000_000), cloudMode: true));
        Assert.Equal(AgentTier.Compact, AgentPromptBuilder.TierFor(Sized(2_000_000_000), cloudMode: true));
        Assert.Equal(AgentTier.Full, AgentPromptBuilder.TierFor(Sized(8_000_000_000), cloudMode: true));
        Assert.Equal(AgentTier.Full, AgentPromptBuilder.TierFor(null, cloudMode: true));
    }

    [Fact]
    public async Task TheSizeAServerReportsReachesTheService()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        Task answering = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.HttpListenerContext context;
                try { context = await server.GetContextAsync(); }
                catch (Exception ex) when (ex is System.Net.HttpListenerException or ObjectDisposedException) { return; }
                bool models = context.Request.Url!.AbsolutePath == "/v1/models";
                context.Response.StatusCode = models ? 200 : 404;
                if (models)
                    context.Response.OutputStream.Write("""{"data":[{"id":"mine","meta":{"n_params":800000000,"n_ctx_train":8192}}]}"""u8);
                context.Response.Close();
            }
        }, TestContext.Current.CancellationToken);

        var service = new OpenRouterChatService();
        service.SetCustomEndpoint($"http://127.0.0.1:{port}/v1", "test", "mine");
        Assert.Null(service.CustomEndpointCapability);
        await service.RefreshCustomEndpointMetadataAsync(TestContext.Current.CancellationToken);
        Assert.Equal(LocalModelSizeClass.SubOneB, service.CustomEndpointCapability?.SizeClass);
        service.SetCustomEndpoint($"http://127.0.0.1:{port}/v1", "test", "another");
        Assert.Null(service.CustomEndpointCapability);
        server.Stop();
        await answering;
    }
}
