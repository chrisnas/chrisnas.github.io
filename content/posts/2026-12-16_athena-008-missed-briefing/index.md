---
title: "Athena Part 8 - What happens to my 8 AM briefing when my laptop is asleep?"
date: 2026-12-16T22:52:00.000Z
description: "My laptop wakes up at 08:15 and my mailbox is unavailable. How does Athena remember to try again at 08:20 even after a restart?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena"]
draft: true
cover:
  image: "SleepDemo.svg"
  alt: "Offline rehearsal with a simulated clock: the 08:00 briefing starts at 08:15, retries at 08:20 and generates one notification."
  relative: true
---

At the end of the [previous post](/posts/2026-12-16_athena-007-reading-mail-through-mcp/), I still had to click on a button to get the list of unread mails and tomorrow’s meetings. I would like to get the same information every morning at 8:00 (except that tomorrow’s meetings are now today’s meetings).

Easy enough. Create a timer and check whether the time is 8:00 in the method called periodically by the timer (the timer callback).

What if the last time my code was called was 7:59 and the next time is 8:15? I could simply check whether the current time is **greater than or equal to** 8:00. I’m afraid I’m going to get quite a few briefings during the rest of the day :^)

And if I keep a Boolean telling me that I already got my briefing, what happens when I exit Athena and restart the application?

### Let’s put my laptop to sleep

I would rather not have to wait until tomorrow morning to debug this code. Open **Schedule**, select the **Sleep rehearsal** tab and click on **Simulate sleep + restart**. Here is the beginning of the output:

```text
07:59 · 0 runs. Sleep through 08:00.
08:15 · Retry · Fictional · 2026-12-16 · UTC
Work meetings today: 2
09:30–10:00 Orchid review · reminder 09:15
09:45–10:15 Launch check-in · reminder 09:40
Unread yesterday / today: unavailable
```

Have a look at [SleepRehearsal.cs](SleepRehearsal.cs). Instead of calling **DateTime.Now** directly, the class in charge of scheduling the briefing asks an instance of **TimeProvider** for the current time and the local time zone. In the application, I’m using **TimeProvider.System**. For this experiment, I’m using my own implementation with a writable **Now** property and UTC as the local time zone.

Here is how I put my laptop to sleep for 16 minutes:

```csharp
await host.CheckAsync(false, token);
var before = host.Snapshot.Runs.Length;
clock.Now = clock.Now.AddMinutes(16);
await host.CheckAsync(false, token);
```

Neither Windows nor my laptop noticed anything. The two calls to **CheckAsync** are made by the test code. The first parameter tells the scheduler whether I clicked on the owl (more on this later).

Why do I get **Retry** instead of **Complete**? I also decided that my mailbox would be unavailable the first time I try to read my mail:

```csharp
var job = new BriefingJob(scenario: attempt => attempt == 1 ? DemoScenario.MailUnavailable : DemoScenario.Normal);
```

The calendar read succeeded. I know when I have to attend the Orchid review but I have no idea how many unread mails I have. Displaying 0 would be a bug.

### Didn’t I already ask for this briefing?

Let’s call the briefing scheduled for December 16 at 8:00 an *occurrence*. I might have to try twice to prepare this particular briefing. Each time Athena starts the work, I count one *attempt*.

Before reading the calendar or the mailbox, Athena looks for an existing occurrence in the history loaded from **Schedule.json**:

```csharp
var previous = Snapshot.Runs.SingleOrDefault(r => r.Date == date && r.Trigger == trigger);
```

Where is the test against 8:00?

There is none in this line! Each application profile (offline replay for example) has its own folder for the schedule. Within this file, I’m only interested in the **local date** and what caused the briefing to be prepared (the *trigger*). For example, if I already got my daily briefing at 8:00 and change the time to 9:00, I don’t want another daily briefing at 9:00.

On the other hand, if I also checked **On opening the owl**, I can have two entries for December 16. One for **Daily** and one for **Avatar**. Clicking ten times on the owl doesn’t give me ten additional entries. The desktop test enables both options, sets the daily time to midnight and saves. The first check catches up with the daily briefing. Opening the owl again gives the second entry.

Once **CheckTriggerAsync** has eliminated the case of an already completed occurrence, here is the test against the current time:

```csharp
var due = previous?.Due ?? (trigger == Trigger.Avatar ? now : new WallClock(zone).Resolve(date, Snapshot.Settings.At));
if ((previous?.RetryAt ?? due) > now)
    return;
```

For the first call at 07:59, **due** is 08:00. Nothing to do. At 08:15 there is still no entry for today and 08:00 is in the past. Before calling **BriefingJob.ExecuteAsync**, I save the following information:

```csharp
var claim = new Occurrence(date, trigger, previous?.Zone ?? zone.Id, due, now,
    (previous?.Attempts ?? 0) + 1, RunState.Running);
await UpsertAsync(claim);
```

**Due** is 08:00, **Started** is 08:15 and **Attempts** is 1. The **UpsertAsync** method adds an entry or replaces the one corresponding to the same date and trigger.

### When should I try again?

Since the first read of the mailbox failed, the following code updates the same entry:

```csharp
if (result.Incomplete && claim.Attempts == 1)
{
    await UpsertAsync(claim with { State = RunState.Retry, RetryAt = clock.GetUtcNow().AddMinutes(5), Fixture = result.FictionalFacts });
    Pending?.Invoke(result.VolatileText);
    return;
}
```

Note that I’m adding five minutes to the time when the incomplete result is processed, not to the original 08:00 deadline. In my example, adding five minutes to 08:00 would cause the next check to retry immediately!

Let’s get rid of the scheduler and create another one:

```csharp
Schedule Restart()
{
    var schedule = new Schedule(file, clock, job);
    schedule.Published += (_, _) => count++;
    return schedule;
}
```

The new instance reads the same file (`SleepDemo\Schedule.json`, separate from the application’s schedule). Remember the `previous?.RetryAt ?? due` expression? The value compared with the current time is now 08:20. Restarting at 08:15 doesn’t buy me a second attempt.

Here is the rest of the output after advancing the clock by five minutes, checking again and recreating the scheduler one more time:

```text
Restart before retry: 1 attempt.
08:20 · Complete · 2 attempts · 1 notification.
Restart again: 1 occurrence.
Fictional · 2026-12-16 · UTC
Work meetings today: 2
09:30–10:00 Orchid review · reminder 09:15
09:45–10:15 Launch check-in · reminder 09:40
Unread yesterday: 2 W-17 Orchid review material, W-23 Launch check-in moved
Unread today: 1 H-04 Garden club
```

The whole briefing is prepared again, including the calendar read. **Due** is still 08:00 but **Started** is now 08:20. There is only one entry in the rehearsal file. The **Run history** tab of the application hasn’t been touched. If the second attempt also returns an incomplete result, Athena records **Partial** and stops trying. There is no third attempt.

### Who notified the owl?

In the previous code, `count` is incremented each time the **Published** event is raised. The rehearsal counts notifications without changing the owl. In the [Windows Presentation Foundation (WPF) application](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/), the handler for this event sets **HasNotice** to true. This is how the yellow exclamation mark appears on the owl. Opening **Schedule** resets the property.

Why did I get only one notification? The first attempt raised **Pending**, not **Published**. Only a final result (**Complete** or **Partial**) goes through **FinishAsync**:

```csharp
private async Task FinishAsync(Occurrence run, string transient)
{
    await UpsertAsync(run);
    Published?.Invoke(run, transient);
}
```

These two lines have to be executed in this order. In **ScheduleTests.cs**, one of the tests opens Schedule.json with **FileShare.Read** while the briefing is being prepared. The file can still be read but Athena can’t replace the file with the one containing the result. After a few unsuccessful attempts to rename the file, **UpsertAsync** throws an exception. No notification is sent and the entry on disk is still marked **Running**. After the file is closed, a new scheduler can recover the interrupted work.

Note that retrying the rename doesn’t call the mail provider again. Recovering an interrupted briefing can. And if the process dies *between* the two lines of **FinishAsync**, the result is in the history but I might never see the exclamation mark.

### What about my timer?

In **AutomationDesk.Start**, I start a WPF timer and immediately check the schedule. The timer asks the thread managing the window to check again every 15 seconds. I’m not counting how many times the timer callback gets called.

How do I know that the timer works since I explicitly called **CheckAsync** in my example? Have a look at `RealDispatcherTimerObservesMissedDeadlineWithoutUserInteraction` in ReplayTests.cs:

```csharp
desk.Start("recorded");
Assert.Empty(file.Load().Runs);
clock.Now = clock.Now.AddMinutes(16);
// No Poll or avatar call: let the actual 15-second WPF timer observe the changed clock.
await notified.Task.WaitAsync(TimeSpan.FromSeconds(45));
var run = Assert.Single(file.Load().Runs);
Assert.Equal(RunState.Complete, run.State);
Assert.Equal(TimeSpan.FromMinutes(15), run.Started - run.Due);
```

Same simulated clock but a real timer this time. The test waits for **HasNotice** to become true. The 45 seconds are a timeout for the test, not a measurement of the time taken to prepare the briefing. In this test the mailbox is available on the first attempt.

If I exit Athena, there is no timer left! With **Daily at** enabled, starting Athena at 9:00 allows me to catch up with today’s 8:00 briefing, not with all the briefings I missed during my vacation. To run while Athena is closed, I would need another program or a task started by Windows.

### Who asked Copilot?

So far, nobody. The two experiments used fictional data and C# code. If I explicitly enable the optional Copilot summary in `--live` mode, Athena prepares a message for a separate discussion:

```csharp
internal MessageOptions Message(Trigger trigger, string fictionalFacts) => new()
{
    Source = MessageSource.Automation($"briefing-{trigger}"),
    Prompt = "Summarize these fictional facts only. Keep times, unavailable sources and IDs. Take no actions.\n" + fictionalFacts
};
```

Have a look at the [implementation of MessageSource.Automation](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Types.cs#L3083-L3094). For my daily briefing, the resulting string is `automation-briefing-Daily`. No date, no time and no retry count! **Source** tells the SDK who initiated the message. The SDK doesn’t schedule anything on my behalf and the message doesn’t give [permission to change my calendar](/posts/2026-12-16_athena-004-who-authorized-this-invitation/).

The test with the native runtime created and deleted a background session, checked the source of the message, the empty list of tools and the refusal of a permission request. The test didn’t send the message. Athena also skips the call to the model on a recovery attempt to avoid submitting a potentially billed question twice.

What about the accounts selected in the **Providers + MCP** window of the previous post? In `--providers` mode, I have to select the accounts separately in **Schedule**. The counts are displayed in **Latest temporary result**. Athena doesn’t save these counts in the history or send them to Copilot.

You can download the [C# code simulating sleep and restarting the scheduler](SleepRehearsal.cs). All 84 offline tests, two signed-out native tests and both desktop checks passed. No live mailbox or model was queried.

<!-- Pending publication: Phase008-Automation and docs/CopilotSDK.html#interaction. -->

### Next step…

Now that I don’t have to type my first question in the morning, I would like to ask the next one without using the keyboard either. And if Athena starts reading the answer aloud, how do I interrupt her?
