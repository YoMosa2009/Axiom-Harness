using LLama;
using Axiom.Core.Platform;
using LLama.Common;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>What stays in normal memory and how long the context may be, on computers described by hand.</summary>
public sealed class LocalMemoryTests : IDisposable
{
    private const long GiB = 1024L * 1024 * 1024;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "axiom-memory-tests-" + Guid.NewGuid().ToString("N"));

    public LocalMemoryTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static HardwareProfile Card(long vram, long ram = 32 * GiB, long? freeRam = null, bool unified = false) => new()
    {
        HasNvidiaGpu = true,
        AvailableVramBytes = vram,
        TotalVramBytes = vram,
        AvailableRamBytes = ram,
        FreeRamBytes = freeRam ?? ram / 2,
        UnifiedMemory = unified,
        PrimaryGpuName = "Test card"
    };

    private static GgufModelMetadata Model(long expertBytes = 0, int context = 32768, int embedding = 2048) => new()
    {
        Architecture = "llama", BlockCount = 32, ContextLength = context, EmbeddingLength = embedding, HeadCount = 16,
        HeadCountKv = 4, ExpertCount = expertBytes > 0 ? 8 : 0, ExpertTensorBytes = expertBytes
    };

    private static ModelParams Plan(GgufModelMetadata meta, long fileBytes, HardwareProfile hardware,
        LocalMemoryChoice choice = LocalMemoryChoice.Automatic, uint context = 8192, bool card = true) =>
        HardwareProfiler.BuildSafeModelParams("model.gguf", fileBytes, meta, context, hardware, card, choice);

    private static bool ExpertsOnProcessor(ModelParams parameters) =>
        parameters.TensorBufferOverrides.Any(item => item.BufferType == "CPU" && item.Pattern == LocalModelMemory.ExpertTensorPattern);

    [Fact]
    public void ReadsTheExpertsAndTheirSizeFromTheFile()
    {
        string path = Path.Combine(_folder, "moe.gguf");
        TinyGguf.Write(path, experts: 4);
        GgufModelMetadata meta = GgufMetadataReader.TryRead(path)!;
        Assert.Equal(4, meta.ExpertCount);
        // gate, up and down of four experts, 320 wide and 8 deep, as 32-bit numbers.
        Assert.Equal(3 * 320 * 8 * 4 * 4, meta.ExpertTensorBytes);

        TinyGguf.Write(path = Path.Combine(_folder, "plain.gguf"));
        Assert.Equal((0, 0L), (GgufMetadataReader.TryRead(path)!.ExpertCount, GgufMetadataReader.TryRead(path)!.ExpertTensorBytes));
    }

    [Theory]
    [InlineData("blk.0.ffn_up_exps.weight", true)]
    [InlineData("blk.31.ffn_gate_exps.weight", true)]
    [InlineData("blk.3.ffn_down_exps.weight", true)]
    [InlineData("blk.3.ffn_up_chexps.weight", true)]
    [InlineData("blk.0.ffn_up.weight", false)]
    [InlineData("blk.0.ffn_gate_inp.weight", false)]
    [InlineData("token_embd.weight", false)]
    public void TheExpertPatternTakesOnlyExpertWeights(string tensor, bool expert) =>
        Assert.Equal(expert, System.Text.RegularExpressions.Regex.IsMatch(tensor, LocalModelMemory.ExpertTensorPattern));

    [Fact]
    public void AnExpertModelTooBigForTheCardKeepsItsExpertsInNormalMemory()
    {
        ModelParams parameters = Plan(Model(expertBytes: 10 * GiB), 14 * GiB, Card(vram: 8 * GiB));
        Assert.True(ExpertsOnProcessor(parameters));
        Assert.True(parameters.GpuLayerCount >= 32);
    }

    [Fact]
    public void AnExpertModelThatFitsStaysWholeOnTheCard()
    {
        ModelParams parameters = Plan(Model(expertBytes: 2 * GiB), 3 * GiB, Card(vram: 12 * GiB));
        Assert.False(ExpertsOnProcessor(parameters));
        Assert.True(parameters.GpuLayerCount >= 32);
        Assert.True(ExpertsOnProcessor(Plan(Model(expertBytes: 2 * GiB), 3 * GiB, Card(vram: 12 * GiB), LocalMemoryChoice.KeepPart)));
    }

    [Fact]
    public void ExpertsAreNotMovedWhenNormalMemoryCannotHoldThem() =>
        Assert.False(ExpertsOnProcessor(Plan(Model(expertBytes: 10 * GiB), 14 * GiB, Card(vram: 8 * GiB, ram: 8 * GiB))));

    [Fact]
    public void SharedGraphicsMemoryHasNothingToMoveExpertsTo() =>
        Assert.False(ExpertsOnProcessor(Plan(Model(expertBytes: 10 * GiB), 14 * GiB, Card(vram: 8 * GiB, unified: true))));

    [Fact]
    public void KeepingPartPutsFewerLayersOnTheCardAndNoSplitAllOrNone()
    {
        int automatic = Plan(Model(), 9 * GiB, Card(vram: 8 * GiB)).GpuLayerCount;
        Assert.InRange(automatic, 4, 31); // the card holds only part of it
        Assert.InRange(Plan(Model(), 9 * GiB, Card(vram: 8 * GiB), LocalMemoryChoice.KeepPart).GpuLayerCount, 4, automatic - 1);
        Assert.Equal(0, Plan(Model(), 9 * GiB, Card(vram: 8 * GiB), LocalMemoryChoice.NoSplit).GpuLayerCount);
        Assert.Equal(33, Plan(Model(), 2 * GiB, Card(vram: 8 * GiB), LocalMemoryChoice.NoSplit).GpuLayerCount);
        Assert.Equal(0, Plan(Model(), 9 * GiB, Card(vram: 8 * GiB), LocalMemoryChoice.KeepPart, card: false).GpuLayerCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AContextAboveTheUsualLimitNeedsAModelThatHasItAndFreeMemory(bool card)
    {
        HardwareProfile roomy = Card(vram: 24 * GiB, ram: 128 * GiB, freeRam: 100 * GiB);
        Assert.Equal(131072u, Plan(Model(context: 131072), 2 * GiB, roomy, context: 131072, card: card).ContextSize);
        Assert.Equal(16384u, Plan(Model(context: 16384), 2 * GiB, roomy, context: 131072, card: card).ContextSize);
        // The same computer with its memory in use by other programs.
        HardwareProfile busy = Card(vram: card ? 4 * GiB : 0, ram: 128 * GiB, freeRam: 3 * GiB);
        Assert.InRange(Plan(Model(context: 131072), 2 * GiB, busy, context: 131072, card: card).ContextSize!.Value, 8192u, 32768u);
        // Free memory unknown: nothing above the usual limit.
        HardwareProfile unknown = Card(vram: 0, ram: 128 * GiB, freeRam: 0);
        Assert.Equal(32768u, Plan(Model(context: 131072), 2 * GiB, unknown, context: 131072, card: false).ContextSize);
    }

    [Fact]
    public void LongestAsksForAllTheModelWasMadeFor()
    {
        string path = Path.Combine(_folder, "long.gguf");
        TinyGguf.Write(path, contextLength: 65536);
        Assert.Equal(16384u, LocalChatPrompting.GetDefaultContextForModel(path, LocalContextChoice.Automatic));
        Assert.Equal(65536u, LocalChatPrompting.GetDefaultContextForModel(path, LocalContextChoice.Longest));
    }

    [Fact]
    public void ReadsFreeMemoryAsLinuxAndMacOSTellIt()
    {
        Assert.Equal(8L * GiB, HardwareProbes.ParseMemAvailable("MemTotal:       16000000 kB\nMemFree:  100 kB\nMemAvailable:    8388608 kB\n"));
        Assert.Equal(0, HardwareProbes.ParseMemAvailable(string.Empty));
        Assert.Equal(16384L * 600, HardwareProbes.ParseVmStat("Mach Virtual Memory Statistics: (page size of 16384 bytes)\n"
            + "Pages free:                 100.\nPages active:              9999.\nPages inactive:             300.\nPages speculative:          200.\n"));
    }

    [Fact]
    public void SavedChoicesReadBackAndAnythingElseIsAutomatic()
    {
        foreach (LocalMemoryChoice choice in Enum.GetValues<LocalMemoryChoice>())
            Assert.Equal(choice, LocalModelMemory.ParseMemory(LocalModelMemory.Save(choice)));
        foreach (LocalContextChoice choice in Enum.GetValues<LocalContextChoice>())
            Assert.Equal(choice, LocalModelMemory.ParseContext(LocalModelMemory.Save(choice)));
        Assert.Equal((LocalMemoryChoice.Automatic, LocalContextChoice.Automatic), (LocalModelMemory.ParseMemory(""), LocalModelMemory.ParseContext(null)));
    }

    [Fact]
    public async Task ARealExpertModelLoadsAndAnswersWithItsExpertsSetToTheProcessor()
    {
        NativeBackendInit.Configure();
        string path = Path.Combine(_folder, "moe.gguf");
        TinyGguf.Write(path, experts: 4);
        var parameters = new ModelParams(path) { ContextSize = 512, GpuLayerCount = 0 };
        HardwareProfiler.KeepExpertsInMemory(parameters);
        var moved = new System.Collections.Concurrent.ConcurrentBag<string>();
        LLama.Native.NativeLogConfig.llama_log_set((_, line) =>
        {
            if (line.Contains("overrid", StringComparison.OrdinalIgnoreCase))
                moved.Add(line);
        });
        using LLamaWeights weights = LLamaWeights.LoadFromFile(parameters);
        // llama.cpp itself names each weight that the choice moved.
        Assert.Contains(moved, line => line.Contains("ffn_up_exps"));
        Assert.DoesNotContain(moved, line => line.Contains("attn_q"));
        using LLamaContext context = LlamaContextFactory.CreateContext(weights, parameters);
        var reply = new System.Text.StringBuilder();
        await foreach (string piece in new InteractiveExecutor(context).InferAsync("<|im_start|>user\nhi<|im_end|>\n<|im_start|>assistant\n",
            new InferenceParams { MaxTokens = 16, AntiPrompts = ["<|im_end|>"] }))
            reply.Append(piece);
        Assert.StartsWith("Hello from the tiny", reply.ToString());
    }
}
