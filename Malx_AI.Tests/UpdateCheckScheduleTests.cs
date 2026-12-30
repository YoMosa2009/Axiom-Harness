using Malx_AI;
using Xunit;

namespace Malx_AI.Tests;

public sealed class UpdateCheckScheduleTests
{
    private DateTimeOffset _now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private UpdateCheckSchedule Schedule(double random = 0.5) => new(() => _now, () => random);

    /// <summary>Checks that the next check is due after exactly this long, and not a second before.</summary>
    private void DueAfter(UpdateCheckSchedule schedule, TimeSpan wait)
    {
        _now += wait - TimeSpan.FromSeconds(1);
        Assert.False(schedule.IsDue);
        _now += TimeSpan.FromSeconds(1);
        Assert.True(schedule.IsDue);
    }

    [Fact]
    public void TheFirstCheckIsDueAtOnce() => Assert.True(Schedule().IsDue);

    [Fact]
    public void FailuresWaitLongerEachTimeAndASuccessStartsOver()
    {
        UpdateCheckSchedule schedule = Schedule();
        foreach (int minutes in new[] { 1, 5, 15, 60, 60 })
        {
            schedule.Report(succeeded: false);
            DueAfter(schedule, TimeSpan.FromMinutes(minutes));
        }
        schedule.Report(succeeded: true);
        DueAfter(schedule, TimeSpan.FromHours(6));
        schedule.Report(succeeded: false);
        DueAfter(schedule, TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData(0.0, 54)]
    [InlineData(1.0, 66)]
    public void ThePauseVariesByATenth(double random, int seconds)
    {
        UpdateCheckSchedule schedule = Schedule(random);
        schedule.Report(succeeded: false);
        DueAfter(schedule, TimeSpan.FromSeconds(seconds));
    }

    [Fact]
    public void ACheckIsDueAfterTheComputerSlept()
    {
        UpdateCheckSchedule schedule = Schedule();
        schedule.Report(succeeded: true);
        _now += TimeSpan.FromDays(3);
        Assert.True(schedule.IsDue);
    }

    [Fact]
    public void AClockThatWasSetBackDoesNotStopTheChecks()
    {
        UpdateCheckSchedule schedule = Schedule();
        schedule.Report(succeeded: true);
        _now -= TimeSpan.FromDays(30);
        Assert.True(schedule.IsDue);
    }

    [Fact]
    public async Task TheLoopLooksAtTheClockEveryMinuteAndChecksWhenDue()
    {
        DateTimeOffset start = _now;
        var checkedAt = new List<double>();
        var answers = new Queue<bool?>([false, null, true, true]);
        using var stop = new CancellationTokenSource();
        await Schedule().RunAsync(
            () =>
            {
                checkedAt.Add((_now - start).TotalMinutes);
                if (answers.Count == 1)
                    stop.Cancel();
                return Task.FromResult(answers.Dequeue());
            },
            (wait, _) =>
            {
                Assert.Equal(TimeSpan.FromMinutes(1), wait);
                _now += wait;
                return Task.CompletedTask;
            },
            stop.Token);
        // Failed at once; busy a minute later, which does not count; then again the next minute; then six hours.
        Assert.Equal([0, 1, 2, 362], checkedAt);
    }

    [Fact]
    public async Task ACheckThatThrowsCountsAsFailed()
    {
        using var stop = new CancellationTokenSource();
        int checks = 0;
        await Schedule().RunAsync(
            () => ++checks == 1 ? throw new InvalidOperationException("offline") : Task.FromResult<bool?>(true),
            (wait, _) =>
            {
                _now += wait;
                if (checks == 2)
                    stop.Cancel();
                return Task.CompletedTask;
            },
            stop.Token);
        Assert.Equal(2, checks);
    }
}
