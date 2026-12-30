using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LLama.Native;

namespace Malx_AI
{
    /// <summary>
    /// Configures the LLamaSharp native library backend ONCE at application startup,
    /// before any other LLamaSharp types are touched. This is critical because
    /// NativeLibraryConfig is frozen the moment any native call is made.
    /// </summary>
    public static class NativeBackendInit
    {
        private static bool _initialized;
        private static readonly object _lock = new();

        public static bool GpuConfigured { get; private set; }
        /// <summary>"CUDA" for an NVIDIA card with the CUDA 12 runtime, else "Vulkan": AMD, Intel, and NVIDIA without that runtime.</summary>
        public static string GpuBackendName { get; private set; } = "Vulkan";
        public static string DiagnosticMessage { get; private set; } = "";

        /// <summary>
        /// Must be called as early as possible in App startup — before MainWindow,
        /// before HardwareProfiler, before any LLamaWeights or ModelParams usage.
        /// </summary>
        public static void Configure()
        {
            lock (_lock)
            {
                if (_initialized) return;
                _initialized = true;

                try
                {
                    string baseNativePath = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");
                    string cudaPath = Path.Combine(baseNativePath, "cuda12");
                    bool cudaDirExists = Directory.Exists(cudaPath);
                    bool hasCudaDll = cudaDirExists && File.Exists(Path.Combine(cudaPath, "ggml-cuda.dll"));
                    bool hasNvidiaGpu = ProbeNvidiaPresence();

                    Debug.WriteLine($"[NativeBackendInit] baseNativePath={baseNativePath}");
                    Debug.WriteLine($"[NativeBackendInit] cudaPath={cudaPath}, exists={cudaDirExists}, hasCudaDll={hasCudaDll}");
                    Debug.WriteLine($"[NativeBackendInit] hasNvidiaGpu={hasNvidiaGpu}");

                    bool enableCuda = hasCudaDll && hasNvidiaGpu;

                    // The CUDA 12 runtime comes from an installed Toolkit (or anywhere on PATH); the
                    // backend package does not carry it and the driver does not either.
                    if (enableCuda)
                    {
                        string? cudaRuntimeDir = FindCuda12RuntimeDir();
                        if (cudaRuntimeDir != null)
                        {
                            PrependToPath(cudaRuntimeDir);
                            Debug.WriteLine($"[NativeBackendInit] CUDA runtime dir added to PATH: {cudaRuntimeDir}");
                        }
                        else
                        {
                            // The libraries may still be on PATH; the check below decides.
                            Debug.WriteLine("[NativeBackendInit] CUDA Toolkit install not found.");
                        }
                    }

                    // Prepend the correct native directory to PATH so the OS loader finds llama DLLs
                    string targetPath = enableCuda ? cudaPath : baseNativePath;
                    PrependToPath(targetPath);

                    // Also ensure the base native path is on PATH
                    if (baseNativePath != targetPath)
                        PrependToPath(baseNativePath);

                    // Asked after the PATH changes above, which are where the loader would find them.
                    string[] missingRuntime = Array.Empty<string>();
                    if (enableCuda)
                    {
                        missingRuntime = CudaRuntimeCheck.Missing(name => System.Runtime.InteropServices.NativeLibrary.TryLoad(name, out _));
                        enableCuda = missingRuntime.Length == 0;
                    }

                    // Configure LLamaSharp's native library selection.
                    var config = NativeLibraryConfig.LLama;
                    string vulkanMessage = string.Empty;

                    if (enableCuda)
                    {
                        config.WithCuda();
                        config.WithSearchDirectory(cudaPath);
                        config.WithSearchDirectory(baseNativePath);
                        Debug.WriteLine("[NativeBackendInit] WithCuda() called");
                    }
                    else if (StartVulkan(out vulkanMessage))
                    {
                        // Its parts are loaded already; these two are the ones LLamaSharp calls.
                        config.WithLibrary(GraphicsCards.Library("llama"));
                        NativeLibraryConfig.Mtmd.WithLibrary(GraphicsCards.Library("mtmd"));
                        HardwareProfiler.GraphicsProbe = GraphicsCards.Profile;
                        HardwareProfiler.FreeGpuMemoryProbe = () => GraphicsCards.FreeBytes(HardwareProfiler.FreeRamBytes());
                    }
                    else
                    {
                        config.WithSearchDirectory(baseNativePath);
                    }

                    bool useVulkan = GraphicsCards.Chosen != null;
                    if (!useVulkan)
                        config.WithAutoFallback();

                    // Capture llama.cpp's native log stream to a file BEFORE any native call.
                    // Native aborts (GGML_ASSERT) log their reason here and then kill the
                    // process with no managed exception — this is the only place that record
                    // survives. Must be registered during config, before the library freezes.
                    try
                    {
                        var logCallback = NativeLlamaLogCapture.TryCreateCallback(AppDataPaths.Logs);
                        if (logCallback != null)
                            config.WithLogCallback(logCallback);
                    }
                    catch (Exception logEx)
                    {
                        Debug.WriteLine($"[NativeBackendInit] native log capture not installed: {logEx.Message}");
                    }

                    GpuConfigured = enableCuda || useVulkan;
                    GpuBackendName = enableCuda ? "CUDA" : "Vulkan";
                    DiagnosticMessage = enableCuda
                        ? $"CUDA backend configured (ggml-cuda.dll found at {cudaPath})"
                        : missingRuntime.Length > 0
                            ? $"{vulkanMessage} (the CUDA 12 runtime is not installed: {string.Join(", ", missingRuntime)} not found)"
                            : vulkanMessage;

                    Debug.WriteLine($"[NativeBackendInit] {DiagnosticMessage}");
                }
                catch (Exception ex)
                {
                    GpuConfigured = false;
                    DiagnosticMessage = $"Backend init failed: {ex.Message}";
                    Debug.WriteLine($"[NativeBackendInit] ERROR: {ex}");
                }
            }
        }

        private static bool StartVulkan(out string message)
        {
            GraphicsCards.Memory = Path.Combine(AppDataPaths.Root, "graphics-card.txt");
            return GraphicsCards.TryStart(out message);
        }

        /// <summary>
        /// Finds the CUDA 12 runtime bin directory containing cudart64_12.dll.
        /// Checks CUDA_PATH env var first, then the standard NVIDIA installation path.
        /// </summary>
        private static string? FindCuda12RuntimeDir()
        {
            // CUDA Toolkit installer sets CUDA_PATH to the versioned install dir
            string? cudaEnvPath = Environment.GetEnvironmentVariable("CUDA_PATH");
            if (!string.IsNullOrEmpty(cudaEnvPath))
            {
                string binDir = Path.Combine(cudaEnvPath, "bin");
                if (File.Exists(Path.Combine(binDir, "cudart64_12.dll")))
                {
                    Debug.WriteLine($"[NativeBackendInit] Found CUDA runtime via CUDA_PATH: {binDir}");
                    return binDir;
                }
            }

            // Fall back to scanning the standard install root for any CUDA 12.x version
            string cudaBase = @"C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA";
            if (!Directory.Exists(cudaBase))
                return null;

            var candidates = Directory.GetDirectories(cudaBase)
                .Where(d => Path.GetFileName(d).StartsWith("v12.", StringComparison.OrdinalIgnoreCase)
                         || Path.GetFileName(d).Equals("v12", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d)
                .ToList();

            foreach (string dir in candidates)
            {
                string binDir = Path.Combine(dir, "bin");
                if (File.Exists(Path.Combine(binDir, "cudart64_12.dll")))
                {
                    Debug.WriteLine($"[NativeBackendInit] Found CUDA runtime at: {binDir}");
                    return binDir;
                }
            }

            return null;
        }

        private static void PrependToPath(string directory)
        {
            if (!Directory.Exists(directory)) return;
            string envPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!envPath.Contains(directory, StringComparison.OrdinalIgnoreCase))
                Environment.SetEnvironmentVariable("PATH", directory + Path.PathSeparator + envPath);
        }

        /// <summary>
        /// Lightweight GPU presence check that does NOT touch any LLamaSharp types.
        /// Uses nvidia-smi which the app already depends on.
        /// </summary>
        private static bool ProbeNvidiaPresence()
        {
            string[] candidates = { "nvidia-smi", @"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe" };

            foreach (var exe in candidates)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = "-L",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

                    using var proc = Process.Start(psi);
                    if (proc == null) continue;

                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(2000);

                    if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output))
                    {
                        Debug.WriteLine($"[NativeBackendInit] nvidia-smi detected GPU: {output.Trim().Split('\n')[0]}");
                        return true;
                    }
                }
                catch
                {
                    continue;
                }
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -Command \"Get-CimInstance Win32_VideoController | Select-Object -ExpandProperty Name\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var proc = Process.Start(psi);
                if (proc == null)
                    return false;

                string output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(2000);
                bool detected = output.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
                if (detected)
                    Debug.WriteLine("[NativeBackendInit] NVIDIA GPU detected via WMI.");
                return detected;
            }
            catch
            {
                return false;
            }
        }
    }
}
