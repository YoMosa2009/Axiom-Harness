using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace Malx_AI
{
    /// <summary>A graphics card as the Vulkan engine sees it. An integrated one shares the computer's normal memory.</summary>
    public sealed record GraphicsCard(string Id, string Name, bool Integrated, long TotalBytes, long FreeBytes);

    /// <summary>
    /// Which cards the Vulkan build of llama.cpp can use: NVIDIA, AMD and Intel, on Windows and Linux. A graphics driver
    /// can end the program that asks it, so the app starts itself once as a helper to ask, and only loads the Vulkan build
    /// when the helper came back with a card. No answer means the processor is used.
    /// </summary>
    internal static class GraphicsCards
    {
        internal const string Argument = "--axiom-graphics";
        private const string LinePrefix = "card\t";
        /// <summary>A card with less memory of its own than this is not worth the trouble.</summary>
        internal const long MinimumBytes = 2L * 1024 * 1024 * 1024;

        private static nint _base, _vulkan;

        /// <summary>The app's own program, which answers to <see cref="Argument"/>. Set at the start of each app.</summary>
        internal static string? Helper { get; set; }

        /// <summary>Where the last answer is kept, so that a start of the app does not wait for the check. Null keeps nothing.</summary>
        internal static string? Memory { get; set; }

        /// <summary>For tests on a computer without a card: a driver that draws on the processor counts too.</summary>
        internal static bool AcceptSoftware { get; set; }

        /// <summary>The card the engine was started for, or null when models run on the processor or through another engine.</summary>
        internal static GraphicsCard? Chosen { get; private set; }

        internal static string Runtime => OperatingSystem.IsWindows() ? "win-x64" : "linux-x64";
        internal static string NativeFolder => Path.Combine(AppContext.BaseDirectory, "runtimes", Runtime, "native");
        private static string LibraryFile(string name) => OperatingSystem.IsWindows() ? name + ".dll" : "lib" + name + ".so";

        /// <summary>The folder of the processor build made for this processor.</summary>
        internal static string ProcessorLevel => Avx512F.IsSupported ? "avx512" : Avx2.IsSupported ? "avx2" : Avx.IsSupported ? "avx" : "noavx";

        internal static string Library(string name) => Path.Combine(NativeFolder, "vulkan", LibraryFile(name));

        /// <summary>This build of the app carries the Vulkan engine.</summary>
        internal static bool Included => RuntimeInformation.ProcessArchitecture == Architecture.X64
            && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && File.Exists(Library("ggml-vulkan"));

        /// <summary>
        /// Loads the engine's parts in the order they need each other, so that the system finds each one by name. The Vulkan
        /// build has no processor part of its own; that comes from the processor build. They are never unloaded.
        /// </summary>
        internal static void LoadEngine()
        {
            if (_vulkan != 0)
                return;
            _base = NativeLibrary.Load(Library("ggml-base"));
            NativeLibrary.Load(Path.Combine(NativeFolder, ProcessorLevel, LibraryFile("ggml-cpu")));
            nint vulkan = NativeLibrary.Load(Library("ggml-vulkan"));
            NativeLibrary.Load(Library("ggml"));
            _vulkan = vulkan;
        }

        /// <summary>Asks for the cards and starts the Vulkan build for the best one. The message says what was decided.</summary>
        internal static bool TryStart(out string message)
        {
            if (!Included)
            {
                message = "This build has no Vulkan backend for this processor — using CPU";
                return false;
            }
            if (!NativeLibrary.TryLoad(OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1", out _))
            {
                message = "Vulkan is not installed — using CPU";
                return false;
            }
            string setup = Memory == null ? string.Empty : GraphicsSetup.Read(Library("ggml-vulkan"));
            var (cards, problem) = Remembered(Memory, setup, () => (Ask(Helper, TimeSpan.FromSeconds(10), out string trouble), trouble));
            if (Best(cards) is not { } card)
            {
                message = problem.Length > 0
                    ? $"The graphics card could not be checked ({problem}) — using CPU"
                    : "No graphics card with 2 GB or more was found — using CPU";
                return false;
            }
            try
            {
                LoadEngine();
            }
            catch (Exception ex)
            {
                message = $"The Vulkan backend did not load ({ex.Message}) — using CPU";
                return false;
            }
            Keep(Memory, setup, cards, problem);
            Chosen = card;
            message = $"Vulkan backend configured for {card.Name}";
            return true;
        }

        /// <summary>The chosen card in the form the planner reads.</summary>
        internal static HardwareProfile Profile() => Chosen is not { } card
            ? new HardwareProfile { HasUsableGpu = false }
            : new HardwareProfile
            {
                PrimaryGpuName = card.Name,
                TotalVramBytes = card.TotalBytes,
                UnifiedMemory = card.Integrated,
                IntegratedGpu = card.Integrated,
                HasNvidiaGpu = card.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || card.Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase),
                HasAmdGpu = card.Name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || card.Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase),
                HasUsableGpu = true
            };

        /// <summary>What the chosen card has free now. A card that shares normal memory can't have more than is free there.</summary>
        internal static long FreeBytes(long freeRamBytes)
        {
            if (Chosen is not { } chosen)
                return 0;
            GraphicsCard card = Read().FirstOrDefault(item => item.Id == chosen.Id) ?? chosen;
            return card.Integrated && freeRamBytes > 0 ? Math.Min(card.FreeBytes, freeRamBytes) : card.FreeBytes;
        }

        /// <summary>
        /// Which of the engine's devices a model may use. One card is named, since with a second one the engine would
        /// spread the model over both, which the plan did not count on. Without layers for the card the engine would still
        /// send it large sums; "CPU" keeps it out, so that a card whose driver crashes is really left alone.
        /// </summary>
        internal static void Limit(LLama.Common.ModelParams parameters)
        {
            if (Chosen is { } card)
                parameters.Devices = [parameters.GpuLayerCount != 0 ? card.Id : "CPU"];
        }

        /// <summary>The helper's side: prints one line for every card.</summary>
        internal static int RunHelper()
        {
            try
            {
                LoadEngine();
                using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
                foreach (GraphicsCard card in Read())
                    output.WriteLine(Format(card));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }

        /// <summary>
        /// The answer kept for this same setup, else a new one. A kept answer is taken off the disk while it is used and put
        /// back once the engine is loaded: should the driver end the app there, the next start asks the helper again. A
        /// failed check is kept too, so that a hanging driver costs one slow start, and is repeated in the background for
        /// the next start.
        /// </summary>
        internal static (IReadOnlyList<GraphicsCard> Cards, string Problem) Remembered(string? file, string setup,
            Func<(IReadOnlyList<GraphicsCard> Cards, string Problem)> ask, Action<Action>? later = null)
        {
            (IReadOnlyList<GraphicsCard> Cards, string Problem)? kept = null;
            try
            {
                if (file != null && File.Exists(file))
                {
                    string text = File.ReadAllText(file);
                    File.Delete(file);
                    string[] lines = text.Split('\n');
                    if (lines.Length >= 2 && lines[0].TrimEnd('\r') == setup)
                        kept = (Parse(text), lines[1].TrimEnd('\r'));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                kept = null;
            }
            var answer = kept ?? ask();
            if (Best(answer.Cards) == null)
                Keep(file, setup, answer.Cards, answer.Problem);
            if (kept is { Problem.Length: > 0 })
                (later ?? (work => System.Threading.Tasks.Task.Run(work)))(() =>
                {
                    var (cards, problem) = ask();
                    Keep(file, setup, cards, problem);
                });
            return answer;
        }

        private static void Keep(string? file, string setup, IReadOnlyList<GraphicsCard> cards, string problem)
        {
            if (file == null)
                return;
            try
            {
                File.WriteAllText(file, string.Join('\n', new[] { setup, problem.ReplaceLineEndings(" ") }.Concat(cards.Select(Format))) + "\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The next start asks again.
            }
        }

        /// <summary>The app's side. Empty when the helper fails, ends early or takes too long.</summary>
        internal static IReadOnlyList<GraphicsCard> Ask(string? program, TimeSpan patience, out string problem)
        {
            problem = string.Empty;
            if (string.IsNullOrEmpty(program))
            {
                problem = "the app's own program was not found";
                return [];
            }
            try
            {
                var start = new ProcessStartInfo(program)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                start.ArgumentList.Add(Argument);
                using Process? process = Process.Start(start);
                if (process == null)
                {
                    problem = "the check did not start";
                    return [];
                }
                var output = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(patience))
                {
                    process.Kill(entireProcessTree: true);
                    problem = "the graphics driver did not answer in time";
                    return [];
                }
                if (process.ExitCode != 0)
                {
                    problem = $"the graphics driver check ended with code {process.ExitCode}";
                    return [];
                }
                _ = errors.Result;
                return Parse(output.Result);
            }
            catch (Exception ex)
            {
                problem = ex.Message;
                return [];
            }
        }

        internal static string Format(GraphicsCard card) => LinePrefix + string.Join('\t',
            Clean(card.Id),
            card.Integrated ? "shared" : "own",
            card.TotalBytes.ToString(CultureInfo.InvariantCulture),
            card.FreeBytes.ToString(CultureInfo.InvariantCulture),
            Clean(card.Name));

        private static string Clean(string text) => text.ReplaceLineEndings(" ").Replace('\t', ' ');

        internal static IReadOnlyList<GraphicsCard> Parse(string output) => output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.StartsWith(LinePrefix, StringComparison.Ordinal))
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length == 6)
            .Select(parts => (Parts: parts,
                TotalOk: long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out long total), Total: total,
                FreeOk: long.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out long free), Free: free))
            .Where(card => card.TotalOk && card.FreeOk)
            .Select(card => new GraphicsCard(card.Parts[1], card.Parts[5].Trim(), card.Parts[2] == "shared", card.Total, Math.Min(card.Free, card.Total)))
            .ToArray();

        /// <summary>The card to run on. One with memory of its own comes before one that shares it; a drawing program on the processor is none.</summary>
        internal static GraphicsCard? Best(IEnumerable<GraphicsCard> cards) => cards
            .Where(card => card.TotalBytes >= MinimumBytes && (AcceptSoftware || !IsSoftware(card.Name)))
            .OrderBy(card => card.Integrated)
            .ThenByDescending(card => card.TotalBytes)
            .FirstOrDefault();

        internal static bool IsSoftware(string name) =>
            new[] { "llvmpipe", "lavapipe", "SwiftShader", "Basic Render" }.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

        /// <summary>The cards as the loaded engine reports them now. Only after <see cref="LoadEngine"/>.</summary>
        internal static unsafe IReadOnlyList<GraphicsCard> Read()
        {
            if (_vulkan == 0)
                return [];
            nint registry = ((delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(_vulkan, "ggml_backend_vk_reg"))();
            if (registry == 0)
                return [];
            var count = (delegate* unmanaged[Cdecl]<nint, nuint>)NativeLibrary.GetExport(_base, "ggml_backend_reg_dev_count");
            var get = (delegate* unmanaged[Cdecl]<nint, nuint, nint>)NativeLibrary.GetExport(_base, "ggml_backend_reg_dev_get");
            var memory = (delegate* unmanaged[Cdecl]<nint, nuint*, nuint*, void>)NativeLibrary.GetExport(_base, "ggml_backend_dev_memory");
            var type = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(_base, "ggml_backend_dev_type");
            var id = (delegate* unmanaged[Cdecl]<nint, nint>)NativeLibrary.GetExport(_base, "ggml_backend_dev_name");
            var description = (delegate* unmanaged[Cdecl]<nint, nint>)NativeLibrary.GetExport(_base, "ggml_backend_dev_description");
            var cards = new List<GraphicsCard>();
            for (nuint i = 0; i < count(registry); i++)
            {
                nint device = get(registry, i);
                nuint free, total;
                memory(device, &free, &total);
                string name = Marshal.PtrToStringUTF8(description(device)) ?? "Graphics card";
                // ggml_backend_dev_type: 1 is a card with memory of its own, 2 one that shares normal memory.
                cards.Add(new GraphicsCard(Marshal.PtrToStringUTF8(id(device)) ?? string.Empty, name, type(device) == 2, (long)total, (long)free));
            }
            return cards;
        }
    }
}
