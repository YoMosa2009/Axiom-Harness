using System.Runtime.InteropServices;
using Malx_AI;
using LLama.Native;

namespace Axiom.Core.Local;

/// <summary>Which graphics backend this computer gets.</summary>
internal sealed record GpuBackend(bool Usable, string Name, string Message, bool Vulkan)
{
    public static GpuBackend Detect()
    {
        if (OperatingSystem.IsMacOS())
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? new(true, "Metal", "Metal backend configured", false)
                : new(false, "Metal", "Metal needs an Apple silicon Mac — using CPU", false);
        if (!OperatingSystem.IsLinux())
            return new(false, "Vulkan", "Using CPU", false);
        GraphicsCards.Memory = Path.Combine(AppDataPaths.Root, "graphics-card.txt");
        bool started = GraphicsCards.TryStart(out string message);
        return new(started, "Vulkan", message, started);
    }

    public void Apply(NativeLibraryConfig config, NativeLibraryConfig vision)
    {
        // LLamaSharp only looks for its Vulkan build when the "vulkaninfo" tool is installed. GraphicsCards checked the
        // card and loaded the parts already.
        if (Vulkan)
        {
            config.WithLibrary(GraphicsCards.Library("llama"));
            vision.WithLibrary(GraphicsCards.Library("mtmd"));
        }
        else if (OperatingSystem.IsLinux() && RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal))
        {
            // LLamaSharp only takes its musl build when the system calls itself "alpine"; a packaged app says "linux-musl-x64".
            string native = Path.Combine(AppContext.BaseDirectory, "runtimes", "linux-musl-x64", "native", GraphicsCards.ProcessorLevel);
            config.WithLibrary(Path.Combine(native, "libllama.so"));
            vision.WithLibrary(Path.Combine(native, "libmtmd.so"));
        }
        else
        {
            config.WithVulkan(false);
            vision.WithVulkan(false);
        }
    }
}
