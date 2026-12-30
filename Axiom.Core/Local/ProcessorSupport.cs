using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace Axiom.Core.Local;

internal static class ProcessorSupport
{
    /// <summary>Every Linux build of llama.cpp that comes with LLamaSharp uses AVX, also the one called "noavx"; without it the app would be killed.</summary>
    public static bool CanRunModels =>
        !OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 || Avx.IsSupported;
}
