using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI;

/// <summary>
/// The folders that Python and Java code from Chat ran in. Each is deleted after its run; one stays behind when the
/// computer went off or the app was ended in the middle.
/// </summary>
internal static class CodeFolders
{
    private static int _cleaned;

    /// <summary>Deletes what is left of earlier days, once and in the background.</summary>
    public static void CleanOnce()
    {
        if (Interlocked.Exchange(ref _cleaned, 1) == 0)
            _ = Task.Run(() => Clean(Path.GetTempPath(), DateTime.UtcNow.AddDays(-1)));
    }

    internal static void Clean(string temp, DateTime before)
    {
        foreach ((string folder, string pattern) in new[] { (temp, "axiom-python-*"), (temp, "axiom-java-*"), (Path.Combine(temp, "Axiom", "JavaSandbox"), "*") })
        {
            try
            {
                foreach (string old in Directory.EnumerateDirectories(folder, pattern))
                {
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(old) < before)
                            Directory.Delete(old, recursive: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Another user's, or still in use.
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
