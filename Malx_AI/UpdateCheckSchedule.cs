using System;
using System.Threading;
using System.Threading.Tasks;

namespace Malx_AI
{
    /// <summary>
    /// When to look for a new version while the app is open: at once, again after growing pauses when that fails, and
    /// every few hours after a success. It goes by the clock and looks at it every minute, because a long timer does not
    /// count the time the computer sleeps.
    /// </summary>
    internal sealed class UpdateCheckSchedule(Func<DateTimeOffset>? clock = null, Func<double>? random = null)
    {
        internal static readonly TimeSpan Regular = TimeSpan.FromHours(6);
        internal static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
        private static readonly int[] RetryMinutes = [1, 5, 15, 60];
        private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
        private readonly Func<double> _random = random ?? Random.Shared.NextDouble;
        private DateTimeOffset _due = DateTimeOffset.MinValue;
        private int _failures;

        /// <summary>Also true when the clock was set back so far that the next check would be a long way off.</summary>
        public bool IsDue => _clock() is var now && (now >= _due || _due - now > Regular * 1.5);

        /// <summary>Takes the outcome of a check, whether the loop or the person started it.</summary>
        public void Report(bool succeeded)
        {
            _failures = succeeded ? 0 : Math.Min(_failures + 1, RetryMinutes.Length);
            TimeSpan wait = succeeded ? Regular : TimeSpan.FromMinutes(RetryMinutes[_failures - 1]);
            // Up to a tenth more or less, so that many copies do not ask at the same moment.
            _due = _clock() + wait * (0.9 + 0.2 * _random());
        }

        /// <param name="check">True or false for a check that worked or failed; null when there was none, because the app was busy.</param>
        public async Task RunAsync(Func<Task<bool?>> check, Func<TimeSpan, CancellationToken, Task>? wait = null, CancellationToken token = default)
        {
            wait ??= Task.Delay;
            // The caller's thread is kept: the check changes what is on screen.
            while (!token.IsCancellationRequested)
            {
                if (IsDue)
                {
                    bool? succeeded;
                    try { succeeded = await check(); }
                    catch (Exception) { succeeded = false; }
                    if (succeeded is { } outcome)
                        Report(outcome);
                }
                await wait(Tick, token);
            }
        }
    }
}
