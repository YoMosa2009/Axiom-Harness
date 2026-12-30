using System.IO;
using Malx_AI;
using Microsoft.Win32;
using Xunit;

namespace Malx_AI.Tests;

/// <summary>An update inside the app changes the program folder only. The shortcuts that Setup made earlier get the new name afterwards.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class InstalledNamesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("AxiomNames").FullName;
    private readonly string _app, _menu;

    public InstalledNamesTests()
    {
        _app = Directory.CreateDirectory(Path.Combine(_root, "app")).FullName;
        _menu = Directory.CreateDirectory(Path.Combine(_root, "menu")).FullName;
        foreach (string name in new[] { "Yardcat.exe", "Axiom Harness.exe", "Malx_AI.exe", "other.exe" })
            File.WriteAllText(Path.Combine(_app, name), "");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Old => Path.Combine(_menu, "Axiom.lnk");
    private string New => Path.Combine(_menu, "Yardcat.lnk");

    [Theory]
    [InlineData("Axiom Harness.exe")]
    [InlineData("Malx_AI.exe")]
    public void AShortcutToThisCopyGetsTheNewName(string target)
    {
        InstalledNames.WriteShortcut(Old, Path.Combine(_app, target), _app);
        InstalledNames.RenameShortcuts(_app, [_menu]);
        Assert.False(File.Exists(Old));
        Assert.Equal(Path.Combine(_app, "Yardcat.exe"), InstalledNames.ShortcutTarget(New), ignoreCase: true);
    }

    [Fact]
    public void AShortcutToAnythingElseStays()
    {
        InstalledNames.WriteShortcut(Old, Path.Combine(_app, "other.exe"), _app);
        InstalledNames.RenameShortcuts(_app, [_menu]);
        InstalledNames.WriteShortcut(Old, Path.Combine(_app, "Axiom Harness.exe"), _app);
        InstalledNames.RenameShortcuts(_menu, [_menu]); // Another copy of the app.
        Assert.True(File.Exists(Old));
        Assert.False(File.Exists(New));
    }

    [Fact]
    public void ANewShortcutThatIsThereAlreadyIsKeptAndTheOldOneGoes()
    {
        InstalledNames.WriteShortcut(Old, Path.Combine(_app, "Axiom Harness.exe"), _app);
        InstalledNames.WriteShortcut(New, Path.Combine(_app, "Yardcat.exe"), _app);
        InstalledNames.RenameShortcuts(_app, [_menu]);
        Assert.Equal(["Yardcat.lnk"], Directory.GetFiles(_menu).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("Axiom", true)] // Setup of the former name, then an update inside the app.
    [InlineData("Yardcat", true)]
    [InlineData("Yardcat", false)] // Another copy: the installed one keeps its entry.
    public void TheListOfAppsShowsTheNameAndVersionOfTheInstalledCopy(string name, bool thisCopy)
    {
        string path = @"Software\YardcatTests\" + Path.GetFileName(_root);
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(path))
            {
                key.SetValue("DisplayName", name);
                key.SetValue("DisplayVersion", "1.18.0");
                key.SetValue("InstallLocation", _app + "\\");
            }
            InstalledNames.RefreshEntry(path, thisCopy ? _app : _menu, "1.19.0");
            using RegistryKey after = Registry.CurrentUser.OpenSubKey(path)!;
            Assert.Equal(("Yardcat", thisCopy ? "1.19.0" : "1.18.0"), (after.GetValue("DisplayName"), after.GetValue("DisplayVersion")));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\YardcatTests", throwOnMissingSubKey: false);
        }
        InstalledNames.RefreshEntry(path, _app, "1.19.0"); // Not installed with Setup.
        Assert.Null(Registry.CurrentUser.OpenSubKey(path));
    }

    [Fact]
    public void NothingHappensWhereThereIsNoShortcut()
    {
        InstalledNames.RenameShortcuts(_app, [_menu, Path.Combine(_root, "missing")]);
        Assert.Empty(Directory.GetFiles(_menu));
    }
}
