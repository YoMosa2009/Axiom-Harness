using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Python.Included;

namespace Malx_AI
{
    /// <summary>
    /// Runs Python for Chat and the Workplace with the portable Python the app sets up. The code runs in its own locked-in
    /// process (see <see cref="PythonSession"/>). A persistent session keeps its variables for one turn.
    /// </summary>
    public sealed class PythonExecutionService
    {
        private static readonly SemaphoreSlim SetupGate = new(1, 1);
        private static readonly ConcurrentDictionary<PythonSession, bool> Running = new();
        private static string? _interpreter;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private PythonSession? _session;

        public async Task InitializeAsync(CancellationToken token = default)
        {
            if (_interpreter != null)
                return;
            await SetupGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_interpreter != null)
                    return;
                await Task.Run(() => Installer.SetupPython(), token).ConfigureAwait(false);
                _interpreter = Path.Combine(Installer.EmbeddedPythonHome, "python.exe");
                await BackendLogService.LogEventAsync("PythonExecutionService.Initialize", "Portable Python runtime initialized.").ConfigureAwait(false);
            }
            finally
            {
                SetupGate.Release();
            }
        }

        /// <summary>Ends every Python that still runs. Safe to call when Python was never started.</summary>
        public static void ShutdownRuntime()
        {
            foreach (PythonSession session in Running.Keys)
                _ = session.DisposeAsync();
        }

        public async Task StartPersistentSessionAsync(CancellationToken token = default)
        {
            await InitializeAsync(token).ConfigureAwait(false);
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                _session ??= Create();
                _session.ForgetOutput();
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task EndPersistentSessionAsync(CancellationToken token = default)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_session is { } session)
                {
                    _session = null;
                    await EndAsync(session).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task<PythonExecutionResult> ExecuteMathScriptAsync(string code, int timeoutMs = PythonSession.DefaultTimeoutMs, CancellationToken token = default, bool sanitizeInput = true) =>
            ExecuteMathScriptAsync(code, string.Empty, timeoutMs, token, sanitizeInput);

        public async Task<PythonExecutionResult> ExecuteMathScriptAsync(string code, string preamble, int timeoutMs = PythonSession.DefaultTimeoutMs, CancellationToken token = default, bool sanitizeInput = true)
        {
            if (string.IsNullOrWhiteSpace(code))
                return PythonExecutionResult.Fail("Python code is empty.", TimeSpan.Zero);
            await InitializeAsync(token).ConfigureAwait(false);
            await _gate.WaitAsync(token).ConfigureAwait(false);
            PythonSession? once = null;
            try
            {
                PythonSession session = _session ?? (once = Create());
                return await session.RunAsync(string.IsNullOrWhiteSpace(preamble) ? code : preamble.TrimEnd() + "\n\n" + code, timeoutMs, token, sanitizeInput).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return PythonExecutionResult.Fail("Python execution was stopped.", TimeSpan.Zero, code, 0, true, "Timeout");
            }
            finally
            {
                if (once != null)
                    await EndAsync(once).ConfigureAwait(false);
                _gate.Release();
            }
        }

        public string GetPersistentStdoutHistoryBlock() => _session?.PriorOutput ?? string.Empty;

        private static PythonSession Create()
        {
            var session = new PythonSession(_interpreter!);
            Running[session] = true;
            return session;
        }

        private static async Task EndAsync(PythonSession session)
        {
            Running.TryRemove(session, out _);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }
}
