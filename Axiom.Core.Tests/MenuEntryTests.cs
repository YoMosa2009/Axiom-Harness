using Axiom.Core.Updates;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>An update inside the app changes the program folder only. The entry in the app menu that install.sh made earlier follows afterwards.</summary>
public sealed class MenuEntryTests
{
    private readonly string _data = TestSetup.NewFolder(), _app = TestSetup.NewFolder();

    private string Entry => Path.Combine(_data, "applications", "work.axiominference.axiom.desktop");
    private string Icon => Path.Combine(_data, "icons", "hicolor", "512x512", "apps", "work.axiominference.axiom.png");

    private void Install(string folder, string name = "Axiom")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Entry)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Icon)!);
        File.WriteAllText(Entry, $"[Desktop Entry]\nType=Application\nName={name}\nExec=\"{folder}/Axiom\"\nStartupWMClass=Axiom\n");
        File.WriteAllText(Icon, "old picture");
        File.WriteAllText(Path.Combine(_app, "Axiom.png"), "new picture");
    }

    [Fact]
    public void TheEntryOfThisCopyGetsTheNewNameAndPicture()
    {
        Install(_app);
        MenuEntry.Refresh(_app, _data);
        Assert.Equal($"[Desktop Entry]\nType=Application\nName=Yardcat\nExec=\"{_app}/Axiom\"\nStartupWMClass=Axiom\n", File.ReadAllText(Entry));
        Assert.Equal("new picture", File.ReadAllText(Icon));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(Entry)!));
    }

    [Fact]
    public void ANameThatThePersonChoseStays()
    {
        Install(_app, "My assistant");
        MenuEntry.Refresh(_app, _data);
        Assert.Contains("Name=My assistant\n", File.ReadAllText(Entry));
    }

    [Fact]
    public void TheEntryOfAnotherCopyStays()
    {
        Install("/somewhere/else");
        MenuEntry.Refresh(_app, _data);
        Assert.Contains("Name=Axiom\n", File.ReadAllText(Entry));
        Assert.Equal("old picture", File.ReadAllText(Icon));
    }

    [Fact]
    public void WithoutAnEntryNoneIsMade()
    {
        MenuEntry.Refresh(_app, _data);
        Assert.Empty(Directory.GetFileSystemEntries(_data));
    }
}
