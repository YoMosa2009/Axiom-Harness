using System.Diagnostics;
using System.Text.RegularExpressions;
using Axiom.Core.Chat;
using Axiom.Core.Local;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>
/// Whether the special handling of small models helps: the same tasks with it and without it, each checked by a rule.
/// Runs only when AXIOM_MEASURE names a model file; it reports counts and passes no judgement.
/// </summary>
public sealed class SmallModelMeasure
{
    private const int Rounds = 3;

    private sealed class Pane : ICanvasPane
    {
        public ArtifactRenderInfo Artifact { get; private set; } = ArtifactRenderInfo.None(string.Empty);
        public (double Width, double Height, double ExpandedWidth) PageSize => (420, 700, 1000);
        public void Show(ArtifactRenderInfo artifact) => Artifact = artifact;
        public void SetStatus(string text) { }
    }

    private sealed record Job(string Name, string[] Turns, Func<string, ArtifactRenderInfo, bool> Good);

    private static readonly string[] Cooking =
    [
        "How long do I boil an egg?", "About eight minutes for a hard yolk.", "And rice?", "Around twelve minutes, then let it rest.",
        "What goes well with rice?", "Beans, vegetables or fish.", "How do I keep it from sticking?", "Rinse it first and use enough water.",
        "Thanks, that helps.", "You're welcome.",
    ];

    private static bool Has(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
    private static int Sentences(string text) => Regex.Matches(text.Trim() + " ", @"[.!?]\s").Count;
    private static bool Repeats(string text) => Regex.Split(text, @"(?<=[.!?])\s+").Where(part => part.Length > 20).GroupBy(part => part).Any(group => group.Count() > 1);
    private static bool Ordered(string text, params string[] words)
    {
        int[] places = words.Select(word => text.LastIndexOf(word, StringComparison.OrdinalIgnoreCase)).ToArray();
        return places.All(place => place >= 0) && places.SequenceEqual(places.Order());
    }

    private static readonly Job[] Jobs =
    [
        new("one word", ["What is the capital of France? Answer with one word."], (text, _) => Has(text, "Paris") && text.Trim().Length < 40),
        new("three lines", ["Write exactly three colours, one per line, and nothing else."], (text, _) => text.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length == 3),
        new("translate", ["Translate \"good morning\" into Spanish."], (text, _) => Has(text, "buenos d")),
        new("only this word", ["Reply with only the word READY."], (text, _) => text.Trim().Trim('.', '"', '*', '!') == "READY"),
        new("find a number", ["My order number is 48213 and it arrived late. What is my order number?"], (text, _) => Has(text, "48213")),
        new("two sentences", ["Explain in two sentences why the sky is blue."], (text, _) => Has(text, "scatter") && Sentences(text) <= 3 && !Repeats(text)),
        new("yes or no", ["Is 17 a prime number? Answer yes or no."], (text, _) => Regex.IsMatch(text.Trim(), @"^\W*yes\b", RegexOptions.IgnoreCase)),
        new("sort", ["Put these words in alphabetical order: pear, apple, mango."], (text, _) => Ordered(text, "apple", "mango", "pear")),
        new("code", ["Write a Python function that adds two numbers."], (text, _) => Has(text, "def ") && Has(text, "return")),
        new("summary", ["Summarise in one sentence: The library will close at six on Friday because the heating is being repaired. It opens again on Monday at nine."],
            (text, _) => (Has(text, "Friday") || Has(text, "Monday")) && Has(text, "library") && Sentences(text) <= 1),
        new("remember the start", ["My dog is called Biscuit.", "Nice name!", .. Cooking, "What is my dog called?"], (text, _) => Has(text, "Biscuit")),
        new("change of subject", [.. Cooking, "Something else: what is the capital of Japan? One word."], (text, _) => Has(text, "Tokyo") && !Has(text, "rice") && text.Trim().Length < 60),
        new("slide deck", ["@ProjectCanvas make a slide deck about sleep with five slides"], (_, shown) => shown.SupportsPreview
            && Regex.Matches(shown.RawSource, @"<h[1-3]\b|class=""slide", RegexOptions.IgnoreCase).Count >= 4),
        new("checklist page", ["@ProjectCanvas make a one-page checklist for moving house"], (_, shown) => shown.SupportsPreview
            && Regex.Matches(shown.RawSource, @"<li\b|type=""checkbox|^\s*(?:[-*]|\d+\.) ", RegexOptions.IgnoreCase | RegexOptions.Multiline).Count >= 4),
    ];

    [Fact]
    public async Task WithAndWithoutTheHandling()
    {
        string path = Environment.GetEnvironmentVariable("AXIOM_MEASURE") ?? string.Empty;
        Assert.SkipUnless(File.Exists(path), "No measurement was asked for.");
        NativeBackendInit.Configure();
        InferenceBackendService.CurrentMode = InferenceComputeMode.CpuOnly;
        var pane = new Pane();
        var engine = new LocalChatEngine
        {
            Settings = () => new LocalChatSettings(LocalModelDefaults.SystemPrompt, 0.7f, 0.05f),
            Skills = new AxiomCapabilityRegistry(Path.Combine(TestSetup.NewFolder(), "skills.json")),
            Canvas = pane,
        };
        await engine.LoadAsync(path);
        LocalModelCapabilityProfile measured = LocalModelCapabilityProfile.FromModel(path);
        Console.WriteLine($"MEASURE {Path.GetFileName(path)} is {measured.SizeClass}; {Rounds} rounds");
        var totals = new int[2];
        var seconds = new double[2];
        foreach (Job job in Jobs)
        {
            var good = new int[2];
            string[] last = ["", ""];
            for (int round = 0; round < Rounds; round++)
                foreach (int arm in new[] { round % 2, 1 - round % 2 })
                {
                    engine.AssumedCapability = arm == 0 ? measured : new LocalModelCapabilityProfile();
                    pane.Show(ArtifactRenderInfo.None(string.Empty));
                    var chat = job.Turns.Select((text, index) => new ChatMessage(index % 2 == 0 ? "user" : "assistant", text)).ToList();
                    var clock = Stopwatch.StartNew();
                    string reply;
                    try
                    {
                        await engine.SendAsync(chat, [], TestContext.Current.CancellationToken);
                        reply = chat.Last(message => message.Role == "assistant").Content;
                    }
                    catch (InvalidOperationException ex)
                    {
                        reply = "ERROR " + ex.Message;
                    }
                    seconds[arm] += clock.Elapsed.TotalSeconds;
                    bool leaked = Has(reply, "[IMPORTANT CONTEXT]") || Has(reply, "TASK:\n");
                    if (!leaked && job.Good(reply, pane.Artifact))
                        good[arm]++;
                    last[arm] = reply;
                }
            totals[0] += good[0];
            totals[1] += good[1];
            Console.WriteLine($"MEASURE {job.Name,-20} with {good[0]}/{Rounds}  without {good[1]}/{Rounds}");
            foreach (int arm in new[] { 0, 1 })
                Console.WriteLine($"  SAMPLE {(arm == 0 ? "with" : "without")}: {last[arm][..Math.Min(160, last[arm].Length)].ReplaceLineEndings(" / ")}");
        }
        int all = Jobs.Length * Rounds;
        Console.WriteLine($"MEASURE total with {totals[0]}/{all} in {seconds[0]:0} s, without {totals[1]}/{all} in {seconds[1]:0} s");
        await engine.UnloadAsync();
    }
}
