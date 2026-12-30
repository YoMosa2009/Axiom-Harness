namespace Axiom.Core.Updates;

/// <summary>
/// The entry in the Linux app menu, made by install.sh. An update inside the app changes only the program folder, so without
/// this the menu would keep the app's former name and picture.
/// </summary>
internal static class MenuEntry
{
    private const string Id = "work.axiominference.axiom";

    public static void Refresh()
    {
        try
        {
            Refresh(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The former entry still works.
            _ = Malx_AI.BackendLogService.LogErrorAsync("MenuEntry.Refresh", ex);
        }
    }

    /// <summary>Changes only an entry that starts the copy in this folder, and only the name that install.sh wrote.</summary>
    internal static void Refresh(string programFolder, string dataFolder)
    {
        string entry = Path.Combine(dataFolder, "applications", Id + ".desktop");
        if (!File.Exists(entry))
            return;
        string text = File.ReadAllText(entry);
        if (!text.Contains($"\nExec=\"{programFolder}/Axiom\"\n", StringComparison.Ordinal))
            return;
        string named = text.Replace("\nName=Axiom\n", "\nName=Yardcat\n", StringComparison.Ordinal);
        if (named != text)
            Replace(entry, System.Text.Encoding.UTF8.GetBytes(named));
        string picture = Path.Combine(programFolder, "Axiom.png"), shown = Path.Combine(dataFolder, "icons", "hicolor", "512x512", "apps", Id + ".png");
        if (File.Exists(picture) && File.Exists(shown) && File.ReadAllBytes(picture) is var data && !data.AsSpan().SequenceEqual(File.ReadAllBytes(shown)))
            Replace(shown, data);
    }

    private static void Replace(string path, byte[] data)
    {
        string half = path + ".new";
        File.WriteAllBytes(half, data);
        File.Move(half, path, overwrite: true);
    }
}
