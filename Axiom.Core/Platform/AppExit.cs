using System.Runtime.InteropServices;

namespace Axiom.Core.Platform;

/// <summary>
/// The last step on Linux and macOS, after everything is saved. An ordinary end takes down the native libraries one by one
/// while the voice engine or a local model may still compute in them, and that can crash (seen in libGLX) or hang.
/// </summary>
public static class AppExit
{
    /// <summary>What handlers of ProcessExit still have to do is done first: this one is added last.</summary>
    public static void Now(int code = 0)
    {
        if (!OperatingSystem.IsWindows())
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Leave(code);
        Environment.Exit(code);
    }

    private static unsafe void Leave(int code) =>
        ((delegate* unmanaged<int, void>)NativeLibrary.GetExport(NativeLibrary.GetMainProgramHandle(), "_exit"))(code);
}
