using System.Text.RegularExpressions;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>The models offered for download, and the ones an earlier version offered.</summary>
public sealed class DefaultModelListTests
{
    [Fact]
    public void EveryEntryIsPinnedAndComplete()
    {
        var models = DefaultModelDownloadService.AvailableModels;
        Assert.Equal(4, models.Count);
        foreach (var model in models)
        {
            Assert.Matches(new Regex(@"^https://huggingface\.co/[\w.-]+/[\w.-]+/resolve/[0-9a-f]{40}/[\w.-]+\.gguf\?download=true$"), model.Manifest.DownloadUrl);
            Assert.Matches("^[0-9a-f]{64}$", model.Manifest.Sha256);
            // The file is saved under the name it has at the publisher.
            Assert.EndsWith("/" + Path.GetFileName(model.Manifest.DestinationPath) + "?download=true", model.Manifest.DownloadUrl);
            Assert.Equal(model.DisplayName, ModelInferenceProfiles.GetQwen3DisplayName(model.Manifest.DestinationPath));
        }
        long[] sizes = models.Select(model => model.Manifest.ExpectedSizeBytes).ToArray();
        Assert.Equal(sizes.Order().Distinct().ToArray(), sizes);
    }

    [Theory]
    [InlineData(32, 12, 16, "9B")]
    [InlineData(16, 8, 8, "4B")] // 9B needs 6.85 GB; 85% of an 8 GB card is 6.8
    [InlineData(16, 6, 8, "4B")]
    [InlineData(16, 4, 8, "2B")]
    [InlineData(16, 0, 12, "4B")]
    [InlineData(16, 0, 8, "2B")] // four cores with two threads each
    [InlineData(8, 0, 8, "2B")]
    [InlineData(4, 0, 4, "2B")]
    [InlineData(2, 0, 2, "0.8B")]
    public void TheRecommendationStillFitsTheComputer(double ramGb, double vramGb, int cores, string size)
    {
        var candidates = DefaultModelDownloadService.AvailableModels.Select(DefaultModelDownloadService.ToFitCandidate).ToArray();
        int index = LocalModelFitAdvisor.ChooseRecommendedIndex(candidates, new LocalModelFitHardware(ramGb, vramGb, vramGb > 0, cores));
        Assert.EndsWith("-" + size, candidates[index].DisplayName);
    }

    [Fact]
    public void AnEarlierDownloadThatIsOnTheDiskIsStillOffered()
    {
        string folder = Directory.CreateTempSubdirectory("axiom-models-").FullName;
        try
        {
            Assert.Empty(DefaultModelDownloadService.EarlierDownloadsIn(folder));

            string old = Path.Combine(folder, "Qwen3-4B-Q4_K_M.gguf");
            File.WriteAllText(old, "stands in for the model");

            var found = Assert.Single(DefaultModelDownloadService.EarlierDownloadsIn(folder));
            Assert.Equal(old, found.Manifest.DestinationPath);
            Assert.Equal("Yardcat Qwen3-4B", found.DisplayName);
            Assert.Equal("stands in for the model", File.ReadAllText(old));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("Qwen3-0.6B-Q4_0.gguf", "Yardcat Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B-Q4_K_M.gguf", "Yardcat Qwen3-1.7B")]
    [InlineData("Qwen3-4B-Q4_K_M.gguf", "Yardcat Qwen3-4B")]
    [InlineData("Qwen3-8B-Q4_K_M.gguf", "Yardcat Qwen3-8B")]
    [InlineData("Qwen3.5-4B-Q4_K_M.gguf", "Yardcat Qwen3.5-4B")]
    [InlineData("Qwen3-14B-Q4_K_M.gguf", "Qwen3-14B-Q4_K_M")]
    public void AModelFileKeepsItsOwnName(string file, string name) =>
        Assert.Equal(name, ModelInferenceProfiles.GetQwen3DisplayName(file));
}
