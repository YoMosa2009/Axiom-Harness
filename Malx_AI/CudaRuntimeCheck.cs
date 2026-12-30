using System;
using System.Linq;

namespace Malx_AI
{
    /// <summary>
    /// The bundled CUDA engine links to two libraries of the CUDA 12 runtime that the app does not ship. Without them
    /// it cannot load, so the card must not be reported as in use just because an NVIDIA driver is there.
    /// </summary>
    internal static class CudaRuntimeCheck
    {
        internal static readonly string[] Required = ["cudart64_12.dll", "cublas64_12.dll"];

        internal static string[] Missing(Func<string, bool> canLoad) => Required.Where(name => !canLoad(name)).ToArray();
    }
}
