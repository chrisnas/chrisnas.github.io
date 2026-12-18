using System.IO;

namespace Athena;

internal sealed class RehearsalClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public TimeZoneInfo Zone { get; set; } = zone;
    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    public override TimeZoneInfo LocalTimeZone => Zone;
}

internal sealed class SleepRehearsal(string root)
{
    public async Task<string> RunAsync(CancellationToken token)
    {
        var clock = new RehearsalClock(new(2026, 12, 16, 7, 59, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
        var file = new ScheduleFile(Path.Combine(root, "SleepDemo"));
        await file.SaveAsync(new(new(true, new(8, 0), false, false, []), []));
        var job = new BriefingJob(scenario: attempt => attempt == 1 ? DemoScenario.MailUnavailable : DemoScenario.Normal);
        var count = 0;
        Schedule Restart()
        {
            var schedule = new Schedule(file, clock, job);
            schedule.Published += (_, _) => count++;
            return schedule;
        }
        var host = Restart();
        await host.CheckAsync(false, token);
        var before = host.Snapshot.Runs.Length;
        clock.Now = clock.Now.AddMinutes(16);
        await host.CheckAsync(false, token);
        var missed = host.Snapshot.Runs.Single();
        host = Restart();
        await host.CheckAsync(false, token);
        var attempts = host.Snapshot.Runs.Single().Attempts;
        clock.Now = clock.Now.AddMinutes(5);
        await host.CheckAsync(false, token);
        host = Restart();
        await host.CheckAsync(false, token);
        var final = host.Snapshot.Runs.Single();
        return $"07:59 · {before} runs. Sleep through 08:00.\n08:15 · {missed.State} · {missed.Fixture}\n" +
            $"Restart before retry: {attempts} attempt.\n08:20 · {final.State} · {final.Attempts} attempts · {count} notification.\n" +
            $"Restart again: {host.Snapshot.Runs.Length} occurrence.\n{final.Fixture}";
    }
}
