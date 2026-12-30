using Malx_AI;
using Xunit;

namespace Malx_AI.Tests;

/// <summary>
/// The app was renamed twice: Malx_AI.exe, then "Axiom Harness.exe" (V1.12), now Yardcat.exe. A package
/// carries all three, because older copies update and restart only through the name they know. The
/// updater must work whichever name the install or the running copy uses.
/// </summary>
public sealed class UpdateExecutableNameTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"AxiomExeNameTest-{Guid.NewGuid():N}");

    public UpdateExecutableNameTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AnInstallWithAllNamesStartsYardcat()
    {
        foreach (string name in new[] { "Yardcat.exe", "Axiom Harness.exe", "Malx_AI.exe" })
            File.WriteAllText(Path.Combine(_root, name), "");
        Assert.Equal(Path.Combine(_root, "Yardcat.exe"), UpdateApplyService.InstalledExecutablePath(_root));
    }

    [Fact]
    public void AnInstallBeforeTheNewNameStartsAxiomHarness()
    {
        File.WriteAllText(Path.Combine(_root, "Axiom Harness.exe"), "");
        File.WriteAllText(Path.Combine(_root, "Malx_AI.exe"), "");
        Assert.Equal(Path.Combine(_root, "Axiom Harness.exe"), UpdateApplyService.InstalledExecutablePath(_root));
    }

    [Fact]
    public void AnOlderInstallStartsMalxAi()
    {
        File.WriteAllText(Path.Combine(_root, "Malx_AI.exe"), "");
        Assert.Equal(Path.Combine(_root, "Malx_AI.exe"), UpdateApplyService.InstalledExecutablePath(_root));
    }

    [Theory]
    [InlineData("Malx_AI", "Malx_AI.exe")]
    [InlineData("malx_ai", "Malx_AI.exe")]
    [InlineData("Axiom Harness", "Axiom Harness.exe")]
    [InlineData("Yardcat", "Yardcat.exe")]
    [InlineData("anything else", "Yardcat.exe")]
    public void TheRunningCopyIsMatchedByItsOwnName(string processName, string expected)
        => Assert.Equal(expected, UpdateApplyService.ExecutableFileNameForProcess(processName));
}
