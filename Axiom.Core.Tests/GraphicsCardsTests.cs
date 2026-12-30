using System.Diagnostics;
using Axiom.Core.Local;
using LLama;
using LLama.Common;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>Which card local models run on, and that a driver that fails leaves the app on the processor.</summary>
public sealed class GraphicsCardsTests
{
    private const long GiB = 1024L * 1024 * 1024;

    [Fact]
    public void ACardWithItsOwnMemoryComesFirstAndASoftwareCardIsNone()
    {
        var intel = new GraphicsCard("Vulkan0", "Intel(R) Iris(R) Plus Graphics", true, 16 * GiB, 9 * GiB);
        var amd = new GraphicsCard("Vulkan1", "AMD Radeon RX 7600", false, 8 * GiB, 7 * GiB);
        var nvidia = new GraphicsCard("Vulkan2", "NVIDIA GeForce RTX 4080", false, 16 * GiB, 15 * GiB);
        Assert.Equal(nvidia, GraphicsCards.Best([intel, amd, nvidia]));
        Assert.Equal(amd, GraphicsCards.Best([intel, amd]));
        Assert.Equal(intel, GraphicsCards.Best([intel]));
        // The run with a software card on purpose (AcceptSoftware) is the one case where it counts.
        var software = new GraphicsCard("Vulkan0", "llvmpipe (LLVM 20.1, 256 bits)", false, 16 * GiB, 16 * GiB);
        Assert.Equal(GraphicsCards.AcceptSoftware ? software : null, GraphicsCards.Best([software]));
        Assert.Null(GraphicsCards.Best([amd with { TotalBytes = GiB }]));
        Assert.Null(GraphicsCards.Best([]));
    }

    [Fact]
    public void TheHelpersLinesAreReadBackAndOtherLinesAreIgnored()
    {
        var card = new GraphicsCard("Vulkan1", "Radeon\tRX\n7600", false, 8 * GiB, 7 * GiB);
        string output = "ggml_vulkan: Found 1 Vulkan devices:\r\n" + GraphicsCards.Format(card) + "\r\ncard\tbroken\ncard\tVulkan2\town\tmany\t3\tX\n";
        Assert.Equal([card with { Name = "Radeon RX 7600" }], GraphicsCards.Parse(output));
        Assert.Equal(5, GraphicsCards.Parse("card\tVulkan0\tshared\t5\t9\tIntel")[0].FreeBytes);
    }

    [Fact]
    public void AHelperThatFailsOrHangsMeansNoCard()
    {
        Assert.Empty(GraphicsCards.Ask(null, TimeSpan.FromSeconds(1), out string problem));
        Assert.NotEmpty(problem);
        Assert.Empty(GraphicsCards.Ask(Path.Combine(TestSetup.NewFolder(), "missing.exe"), TimeSpan.FromSeconds(1), out problem));
        Assert.NotEmpty(problem);
        // A program that doesn't know the argument: it ends with an error, or waits for input and is stopped.
        var clock = Stopwatch.StartNew();
        Assert.Empty(GraphicsCards.Ask(OperatingSystem.IsWindows() ? Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\find.exe") : "/bin/false", TimeSpan.FromSeconds(3), out problem));
        Assert.NotEmpty(problem);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void TheAnswerIsKeptUntilTheCardOrTheDriverChanges()
    {
        string file = Path.Combine(TestSetup.NewFolder(), "card.txt");
        var card = new GraphicsCard("Vulkan0", "AMD Radeon RX 7600", false, 8 * GiB, 7 * GiB);
        int asked = 0;
        (IReadOnlyList<GraphicsCard>, string) None() { asked++; return ([], string.Empty); }
        (IReadOnlyList<GraphicsCard>, string) One() { asked++; return ([card], string.Empty); }

        // "No card" is an answer too and is not asked for again.
        Assert.Empty(GraphicsCards.Remembered(file, "A", None).Cards);
        Assert.Empty(GraphicsCards.Remembered(file, "A", None).Cards);
        Assert.Equal(1, asked);

        // Another card or driver: a new question. The answer is not on the disk until the engine is loaded.
        Assert.Equal([card], GraphicsCards.Remembered(file, "B", One).Cards);
        Assert.Equal(2, asked);
        Assert.False(File.Exists(file));

        File.WriteAllText(file, "B\n\n" + GraphicsCards.Format(card) + "\n");
        Assert.Equal([card], GraphicsCards.Remembered(file, "B", One).Cards);
        Assert.Equal(2, asked);
        Assert.False(File.Exists(file));

        File.WriteAllText(file, "not an answer");
        Assert.Equal([card], GraphicsCards.Remembered(file, "B", One).Cards);
        Assert.Equal(3, asked);
    }

    [Fact]
    public void AFailedCheckCostsOneSlowStartAndIsRepeatedInTheBackground()
    {
        string file = Path.Combine(TestSetup.NewFolder(), "card.txt");
        var card = new GraphicsCard("Vulkan0", "AMD Radeon RX 7600", false, 8 * GiB, 7 * GiB);
        Assert.Equal("no answer", GraphicsCards.Remembered(file, "A", () => ([], "no answer")).Problem);

        Action? later = null;
        var kept = GraphicsCards.Remembered(file, "A", () => ([card], string.Empty), work => later = work);
        Assert.Equal("no answer", kept.Problem);
        Assert.Empty(kept.Cards);
        Assert.NotNull(later);
        later();
        Assert.Equal([card], GraphicsCards.Remembered(file, "A", () => ([], "not asked")).Cards);
    }

    [Fact]
    public void TheSetupStaysTheSameUntilTheEngineChanges()
    {
        string engine = Path.Combine(TestSetup.NewFolder(), "engine");
        File.WriteAllText(engine, "1");
        string first = GraphicsSetup.Read(engine);
        Assert.Equal(first, GraphicsSetup.Read(engine));
        File.WriteAllText(engine, "12");
        Assert.NotEqual(first, GraphicsSetup.Read(engine));
    }

    [Fact]
    public void IntegratedGraphicsDoNotDecideWhichModelIsOffered()
    {
        var shared = new HardwareProfile { HasUsableGpu = true, IntegratedGpu = true, UnifiedMemory = true, TotalVramBytes = 16 * GiB, AvailableRamBytes = 32 * GiB, LogicalProcessorCount = 8 };
        var none = new HardwareProfile { HasUsableGpu = false, AvailableRamBytes = 32 * GiB, LogicalProcessorCount = 8 };
        Assert.Equal(DefaultModelDownloadService.GetRecommendedModel(none).DisplayName, DefaultModelDownloadService.GetRecommendedModel(shared).DisplayName);
        Assert.StartsWith("CPU", InferenceBackendService.GetRecommendedModeLabel(shared));
        Assert.StartsWith("GPU", InferenceBackendService.GetRecommendedModeLabel(new HardwareProfile { HasUsableGpu = true, TotalVramBytes = 8 * GiB }));
        Assert.Equal(InferenceComputeMode.CpuOnly, LocalModelHost.ResolveProcessingMode(string.Empty, shared));
    }

    /// <summary>
    /// The whole way through the Vulkan engine, with a driver that draws on the processor: the check in its own process,
    /// the engine, all layers, and only some of them. AXIOM_SOFTWARE_CARD=1 and GGML_VK_VISIBLE_DEVICES=0 switch it on.
    /// </summary>
    [Theory]
    [InlineData("tiny.gguf", 99)]
    [InlineData("tiny.gguf", 0)]
    [InlineData("Qwen3.5-0.8B-Q4_0.gguf", 99)]
    [InlineData("Qwen3.5-0.8B-Q4_0.gguf", 12)]
    [InlineData("tiny-random-gemma-4-moe-BF16.gguf", 99)]
    public async Task AModelRunsThroughTheVulkanEngine(string file, int layers)
    {
        Assert.SkipUnless(GraphicsCards.AcceptSoftware, "No software card was asked for.");
        NativeBackendInit.Configure();
        Assert.NotNull(GraphicsCards.Chosen);
        Assert.Equal(("Vulkan", true), (NativeBackendInit.GpuBackendName, NativeBackendInit.GpuConfigured));
        Assert.True(GraphicsCards.FreeBytes(0) > 0);
        string path = Path.Combine(Environment.GetEnvironmentVariable("AXIOM_ENGINE_MODELS") ?? string.Empty, file);
        if (file == "tiny.gguf")
            TinyGguf.Write(path = Path.Combine(TestSetup.NewFolder(), file));
        Assert.SkipUnless(File.Exists(path), "The test models are not on this computer.");

        var parameters = new ModelParams(path) { ContextSize = 1024, GpuLayerCount = layers };
        GraphicsCards.Limit(parameters);
        using LLamaWeights weights = LLamaWeights.LoadFromFile(parameters);
        using LLamaContext context = LlamaContextFactory.CreateContext(weights, parameters);
        var reply = new System.Text.StringBuilder();
        await foreach (string piece in new InteractiveExecutor(context).InferAsync(
            "<|im_start|>user\nWhat is the capital of France?<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n",
            new InferenceParams { MaxTokens = 16, AntiPrompts = ["<|im_end|>"], SamplingPipeline = new LLama.Sampling.GreedySamplingPipeline() },
            TestContext.Current.CancellationToken))
            reply.Append(piece);
        TestContext.Current.TestOutputHelper!.WriteLine($"{GraphicsCards.Chosen!.Name}, {layers} layers: [{reply}]");
        if (file == "tiny.gguf")
            Assert.StartsWith("Hello from the tiny", reply.ToString());
        else if (file.StartsWith("Qwen", StringComparison.Ordinal))
            Assert.Contains("Paris", reply.ToString());
        else
            Assert.NotEmpty(reply.ToString());
    }
}
