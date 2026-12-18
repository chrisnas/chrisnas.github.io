---
title: "Athena Part 5 - Do I really need several agents?"
date: 2026-12-16T19:25:00.000Z
description: "How come Athena gives the answer 4 out of 4 when the code reading my mail throws an exception?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena", "performance"]
draft: true
cover:
  image: "Markers.svg"
  alt: "Offline Work example: one calendar read provides four meeting times and one mail read provides two thread identifiers. The test checks the conflict separately."
  relative: true
---

At the end of the [previous post](/posts/2026-12-16_athena-004-who-authorized-this-invitation/), I was wondering whether I would get a better answer if I asked one assistant to read my calendar and another one to read my mail.

Suppose I get back the starting and ending times of my two meetings, the subject of each mail and even the identifier of the corresponding discussion. Unfortunately, nobody told me that I’m supposed to attend both meetings at 9:45!

Before measuring how long I have to wait for the answer, I would like to figure out how to check the content of the answer. Follow me in the [C# code used for the measurements](Measurements.cs.txt).

### Didn’t I move this meeting to 10:15?

Here is the question displayed when clicking on **Compare agents** in an Assistant discussion:

> Prepare me for tomorrow’s meetings. Read the fictional calendar and unread mail. Report the exact meeting times, conflicts and linked thread IDs. Mention missing sources explicitly.

I’m using the same fictional Work account as in the [post about calling my C# methods](/posts/2026-12-16_athena-003-who-is-calling-my-csharp-methods/). However, if I have already approved the change of starting time of the Launch check-in, there is no longer any conflict to detect!

Have a closer look at the two calls to the constructor of **FictionalProviders** (the class implementing the mail and calendar reads). Here is the one used when opening a discussion:

```csharp
var providers = new FictionalProviders(info.Demo, _desk);
```

And here is the one used for the comparison:

```csharp
var providers = new FictionalProviders(Demo);
```

The second parameter is the object keeping track of the changes I approved in the previous post. Without this parameter, I get back the original meeting starting at 09:45. The account, the date and the scenario are the same for each experiment. No need to undo my changes before running the comparison.

### Who is doing the work?

In this example, an *agent* is an assistant with instructions and a list of C# functions (called tools) available to answer my question. Click on **Compare offline** to exercise the following three implementations:

* **Single**. One assistant has access to both `read_unread` and `read_tomorrow`. The first function returns the unread mail discussions (threads) and the second one tomorrow’s meetings.
* **Delegated** (the **Sub-agents** button). The main assistant delegates the two reads to two other agents. Only `mail-reader` can read my mail and only `calendar-reader` can read my calendar.
* **Workers**. My C# application starts the two specialists independently and collects the results.

What is the difference between the last two cases? In the offline version of **AgentExperiment.RunAsync**, the two calls corresponding to the delegation share the same discussion identifier and are made one after the other:

```csharp
await WorkerAsync(ToolProfile.Mail);
await WorkerAsync(ToolProfile.Calendar);
reply = briefing.Render(evidence.Threads, evidence.Meetings);
```

In the case of the workers, each one gets its own identifier and I don’t wait for the first call to complete before making the second one:

```csharp
await Task.WhenAll(WorkerAsync(ToolProfile.Mail), WorkerAsync(ToolProfile.Calendar));
reply = briefing.Render(evidence.Threads, evidence.Meetings);
```

Note the last line in both cases. I’m using the same **Render** method to build the answer from the records returned by the providers. As a matter of fact, **Single** ends up calling the same method too!

In other words, the offline comparison executes the C# functions but my code decides which function to call. No language model is reading my question, deciding to delegate or writing the answer.

How do I tell the Copilot SDK that I want the main assistant to delegate the work instead of calling the two functions directly? Have a look at the options prepared by **AgentPlan** for a live discussion:

```csharp
agents.Definitions = [Specialist(ToolProfile.Mail), Specialist(ToolProfile.Calendar)];
agents.Default = new DefaultAgentConfig { ExcludedTools = [DemoTools.MailName, DemoTools.CalendarName] };
reads.AvailableTools.Add("builtin:task");
```

I define the two specialists, exclude the two reads from the list of tools available to the main assistant and add the built-in **task** tool to ask a specialist to do the work. One test checks these options and calls the method in charge of checking the requests. For example, a request from `mail-reader` to read my calendar is denied. Testing the options doesn’t require sending a question to Copilot.

### Where should I increment my counter?

I could count how many times I’m notified that a tool has been requested. Remember what happens in case the requested account is not the one associated with the discussion? The mail provider doesn’t even get called.

Instead, I’m passing an instance of **RunEvidence** to the tools in place of both providers. This class implements the same two interfaces and forwards each call to the corresponding provider. Here is the beginning of **UnreadAsync**:

```csharp
Interlocked.Increment(ref _reads);
try
{
    var rows = await mail.UnreadAsync(account, token);
    lock (_sync)
        Threads = new(true, rows);
    Branch($"    read_unread · {rows.Length} rows");
    return rows;
```

The same counter is incremented in **TomorrowAsync** (this explains the use of **Interlocked** since the two calls can be made concurrently). Two meetings and two unread threads give me **two reads**, not four. Note also that if **mail.UnreadAsync** throws an exception, the counter has already been incremented.

### How do I get 6 out of 6?

I’m looking for a few strings in the answer. I called these strings *markers*. Here is how the list is built in **RunEvidence.Finish**:

```csharp
var markers = Meetings.Items.SelectMany(m => new[] { m.Start.ToString("HH:mm"), m.End.ToString("HH:mm") })
    .Concat(Threads.Items.Select(t => t.Id)).Distinct().ToArray();
var found = markers.Count(marker => reply.Contains(marker, StringComparison.Ordinal));
```

For the Work account and the Normal scenario, the calendar provides `09:30` and `10:00` for the Orchid review, `09:45` and `10:15` for the Launch check-in. The two unread threads provide `W-17` and `W-23`. Neither the reminders nor the subjects are taken into account. If I find `09:45` three times in the answer, I still count only one match.

Suppose I get the following answer:

```text
09:30–10:00 W-17
09:45–10:15 W-23
No conflict.
```

6 out of 6. Not bad for a wrong answer :^)

This explains the additional check in **AgentTests.cs**:

```csharp
Assert.Equal("6/6 · 2/2 sources", row.Coverage);
Assert.Contains("Conflict 09:45–10:00", row.Reply);
Assert.Contains("W-23", row.Reply);
```

Now create a discussion with **MailUnavailable** instead of **Normal**. The code reading the mail throws an exception. The test still gets two reads and the conflict, but no W-23. If you look at the code building the list of markers, only the four times are left. Even though the meetings have a **ThreadId** property, I’m getting the identifiers from the *mail* read. The four times are in the answer. This gives me 4/4!

Fortunately, the number of sources is computed separately:

```csharp
var sources = (Threads.Available ? 1 : 0) + (Meetings.Available ? 1 : 0);
```

Only the calendar read succeeded. Athena reports **Partial** and **1/2 sources**. Looking only at the percentage of markers found in the answer would be rather misleading.

### And the winner is…

Here are the elapsed times from one offline run of the tests in Release mode with December 16, 2026 as the demo day (Work account, Normal scenario), in the order the three implementations were called:

```text
Single       1607.678 ms
Delegated      75.611 ms
Workers       122.849 ms
```

Should I systematically delegate the work from now on?

Let’s first figure out what I’m measuring. The following field is initialized when creating a **RunEvidence** instance for each experiment:

```csharp
private readonly long _started = Stopwatch.GetTimestamp();
```

The providers have already been created. However, as you can see in **RunAsync**, the tools have not:

```csharp
var evidence = new RunEvidence(mail, calendar);
var root = discussion with { Id = Guid.NewGuid(), Name = $"Athena · {strategy}" };
var tools = new DemoTools(root, evidence, evidence, _ => { });
var briefing = new DemoBriefing(tools);
```

The call to `Stopwatch.GetElapsedTime(_started)` is made in **Finish** after building the answer, looking for the markers and figuring out how many sources were available. I’m timing all this work in addition to creating and calling the tools. Displaying the results in the window is not included. Neither are the delays used in the [offline replay of a discussion](/posts/2026-12-16_athena-002-where-did-my-discussion-go/) to let you see the answer being typed.

There was no warm-up, **Single** was called first, other tests were running and I have only one value per implementation. I can’t tell you how much of the 1607.678 ms was spent executing code for the first time. I certainly can’t conclude that delegation is faster!

### How much did I pay for these calls?

There were no calls to a model in the three measurements. This is why the **Model starts** column contains 0. The two dashes in **Tokens in / out** have a different meaning: no counts were reported. A token is a unit of text processed or generated by the model (a word can be split into several tokens).

If you look at the code dealing with notifications from the Copilot SDK, a `model.call_start` event increments the number of model starts. I’m not counting HTTP requests. For each `assistant.usage` notification, Athena adds the input and output counts separately, including the ones reported for the specialists:

```csharp
case AssistantUsageEvent usage:
    _usage++;
    _input += usage.Data.InputTokens;
    _output += usage.Data.OutputTokens;
    break;
```

The two fields are declared as `long?` so that I can distinguish an unknown value from 0. One of the tests supplies a notification with 7 input and 4 output tokens, supplies the **same** notification again and finally another one for the mail specialist with 2 input tokens and no output count. The duplicate is ignored thanks to the event identifier. Here is what the test checks:

```csharp
Assert.Equal(9, result.InputTokens);
Assert.Null(result.OutputTokens);
Assert.Null(result.ModelCalls);
```

I know that 7 + 2 = 9 but I have no idea how much to add to 4. And since the test didn’t supply any notification for the beginning of a model call, the number of calls is unknown too. If a whole usage notification is missing, I have no way to reconstruct the missing counts. Don’t use these values to check your bill!

For a live comparison, the stopwatch would also include the time spent creating the temporary Copilot sessions, waiting for the answers and cleaning up the sessions. For example, **Workers** would submit the question twice, once per session. Both submissions could incur usage. Athena would still combine the records in C# without asking a third model to summarize the answers. The experimental **Fleet** button requires a deployment explicitly confirmed to support this additional way of delegating work. Neither Fleet nor a signed-in model was used here.

### Do I need several agents?

For this particular offline example, **Single** was enough. All three implementations made two reads, retrieved data from both sources, got 6/6 and reported the 09:45–10:00 conflict. The interesting difference for me is that I can give the mail specialist a single function to call without giving access to my calendar. Whether a model would make better use of these two functions is still an open question.

You can download the [measurement code and the corresponding checks](Measurements.cs.txt). All 48 tests passed. The separate desktop replay checked the two worker names and the presence of the conflict and W-23 in the answer.

<!-- Pending publication: Phase005-Agents and docs/CopilotSDK.html#extensions. -->

### Next step…

Suppose I would like to keep 15 minutes between meetings. Do I have to append this information to “Prepare me for tomorrow’s meetings” each time I start a new discussion? How do I get Athena to remember my preference?
