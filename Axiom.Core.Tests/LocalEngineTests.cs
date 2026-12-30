using Axiom.Core.Local;
using Axiom.Core.Platform;
using LLama.Common;
using LLama.Extensions;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>The newer model families, and what the engine is asked to keep.</summary>
public sealed class LocalEngineTests
{
    [Theory]
    [InlineData("Qwen3-4B-Q4_K_M.gguf", true, false)]
    [InlineData("qwen3-5b-merge.gguf", true, false)]
    [InlineData("Qwen3.5-0.8B-Q4_0.gguf", false, true)]
    [InlineData("qwen3_5-9b.gguf", false, true)]
    [InlineData("Qwen35-4B.gguf", false, true)]
    [InlineData("Qwen2.5-4B.gguf", false, false)]
    public void TellsQwen3FromQwen35(string file, bool qwen3, bool qwen35)
    {
        Assert.Equal(qwen3, LocalChatPrompting.IsQwen3Model(file));
        Assert.Equal(qwen35, LocalChatPrompting.IsQwen35Model(file));
    }

    [Fact]
    public void Qwen35IsNotHeldToQwen3sContextAndGetsItsThinkingBlock()
    {
        const string open = "<|im_start|>user\nhi<|im_end|>\n<|im_start|>assistant\n";
        Assert.Equal(open + "<think>\n\n</think>\n\n", LocalChatPrompting.OpenAssistantTurn(open, "Qwen3.5-2B", thinking: false));
        Assert.Equal(open + "<think>\n", LocalChatPrompting.OpenAssistantTurn(open, "Qwen3.5-2B", thinking: true));
        Assert.Equal(open, LocalChatPrompting.OpenAssistantTurn(open, "Qwen3-4B", thinking: false));
        Assert.Equal("reasoned", ReasoningParser.Parse("reasoned</think>answer").ThinkingContent);
    }

    [Fact]
    public void Gemma4TurnsAreWrittenAsTheModelsTemplateWritesThem()
    {
        string plain = LocalChatPrompting.Gemma4Formatter.BuildPrompt("Be brief.", [("user", "a"), ("model", "b")], "c", enableThinking: false);
        Assert.StartsWith("<|turn>system\n", plain);
        Assert.EndsWith("<|turn>user\nc<turn|>\n<|turn>model\n<|channel>thought\n<channel|>", plain);
        Assert.DoesNotContain("<|think|>", plain);

        string thinking = LocalChatPrompting.Gemma4Formatter.BuildPrompt("Be brief.", [], "c", enableThinking: true);
        Assert.StartsWith("<|turn>system\n<|think|>", thinking);
        Assert.EndsWith("<|turn>model\n", thinking);

        ReasoningParser.ParsedResponse parsed = ReasoningParser.Parse("<|channel>thought\nlet me see\n<channel|>Four.", true);
        Assert.Equal(("let me see", "Four."), (parsed.ThinkingContent.Trim(), parsed.Answer.Trim()));
    }

    [Fact]
    public void AModelOfAnUnknownKindIsNamedAndNotMistakenForAnEarlierOne()
    {
        const string log = "error loading model: unknown model architecture: 'qwen4'\nllama_model_load_from_file_impl: failed to load model\n";
        Assert.Equal("qwen4", ModelFile.Unknown(log, "qwen4"));
        Assert.Equal("qwen4", ModelFile.Unknown(log, null));
        Assert.Null(ModelFile.Unknown(log, "llama"));
        Assert.Null(ModelFile.Unknown("failed to allocate buffer", "qwen4"));
    }

    [Fact]
    public void TheEngineSaysThatItDoesNotKnowQwen4()
    {
        Assert.SkipUnless(ProcessorSupport.CanRunModels, "This processor cannot run models.");
        string path = Path.Combine(TestSetup.NewFolder(), "Qwen4-tiny.gguf");
        TinyGguf.Write(path);
        byte[] file = File.ReadAllBytes(path), name = "general.architecture"u8.ToArray();
        // After the name: the value's type (4 bytes) and length (8 bytes). "llama" and "qwen4" are equally long.
        "qwen4"u8.CopyTo(file.AsSpan(file.AsSpan().IndexOf(name) + name.Length + 12));
        File.WriteAllBytes(path, file);
        NativeBackendInit.Configure();
        // Other tests take the engine's log for themselves; the app keeps it for the whole run.
        LLama.Native.NativeLogConfig.llama_log_set(NativeLlamaLogCapture.TryCreateCallback(TestSetup.NewFolder())!);
        var refused = Assert.Throws<NotSupportedException>(() => ModelFile.Load(new ModelParams(path) { GpuLayerCount = 0 }));
        Assert.Contains("\"qwen4\"", refused.Message);
        Assert.Null(refused.InnerException);
    }

    [Fact]
    public void TheEngineKeepsTheOneSequenceAskedFor()
    {
        var parameters = new ModelParams("unused.gguf") { ContextSize = 8192, SeqMax = 1 };
        parameters.ToLlamaContextParams(out var native);
        Assert.Equal(1u, native.n_seq_max);
    }

    public static TheoryData<string> RealModels => new("Qwen3.5-0.8B-Q4_0.gguf", "tiny-random-gemma-4-moe-BF16.gguf");

    /// <summary>This test file lacks a header entry that llama.cpp asks of every Gemma 4 model.</summary>
    [Fact]
    public async Task AModelTheEngineCannotReadIsRefusedWithAMessage()
    {
        string path = Path.Combine(Environment.GetEnvironmentVariable("AXIOM_ENGINE_MODELS") ?? string.Empty, "inferyard-tiny-gemma4-q8_0.gguf");
        Assert.SkipUnless(File.Exists(path), "The test models are not on this computer.");
        NativeBackendInit.Configure();
        InferenceBackendService.CurrentMode = InferenceComputeMode.CpuOnly;
        var engine = new LocalChatEngine();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.LoadAsync(path));
        Assert.Contains("could not be loaded", error.Message);
        Assert.False(engine.IsLoaded);
    }

    /// <summary>Set AXIOM_ENGINE_MODELS to a folder holding these files.</summary>
    [Theory]
    [MemberData(nameof(RealModels))]
    public async Task ARealModelLoadsAndAnswers(string file)
    {
        string path = Path.Combine(Environment.GetEnvironmentVariable("AXIOM_ENGINE_MODELS") ?? string.Empty, file);
        Assert.SkipUnless(File.Exists(path), "The test models are not on this computer.");
        NativeBackendInit.Configure();
        InferenceBackendService.CurrentMode = InferenceComputeMode.CpuOnly;
        var engine = new LocalChatEngine
        {
            Settings = () => new LocalChatSettings(LocalModelDefaults.SystemPrompt, 0.1f, 0.05f)
        };
        var said = new List<string>();
        engine.Status += said.Add;
        ITestOutputHelper output = TestContext.Current.TestOutputHelper!;
        LLama.Native.NativeLogConfig.llama_log_set((level, line) =>
        {
            if (level == LLama.Native.LLamaLogLevel.Error || line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("ASSERT"))
                Console.Error.WriteLine("native: " + line.TrimEnd());
        });
        await engine.LoadAsync(path);
        try
        {
            var chat = new List<ChatMessage> { new("user", "Reply with one short greeting.") };
            await engine.SendAsync(chat, [], TestContext.Current.CancellationToken);
            TestContext.Current.TestOutputHelper!.WriteLine(string.Join("\n", said));
            TestContext.Current.TestOutputHelper!.WriteLine($"{file}: [{chat[^1].Content}]");
            Assert.Equal("assistant", chat[^1].Role);
            Assert.NotEmpty(chat[^1].Content.Trim());
        }
        finally
        {
            await engine.UnloadAsync();
        }
    }
}
