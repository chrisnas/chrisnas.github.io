---
title: "Athena Part 3 - Who is calling my C# methods?"
date: 2026-12-16T17:40:00.000Z
description: "My calendar tells me that I should attend two meetings at 09:45. How do I get Athena to retrieve the mail explaining why I can be 15 minutes late for the second one?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena"]
draft: true
cover:
  image: "WorkCalendar.svg"
  alt: "The fictional Orchid review and Launch check-in overlap from 09:45 to 10:00. In W-23, Sam offers to cover the first 15 minutes."
  relative: true
---

Suppose I have a design review tomorrow from 9:30 to 10:00 and somebody moves another meeting to 9:45. Before asking one of the organizers to change the starting time, I should have a closer look at my unread mail:

> Launch check-in moved to 09:45 tomorrow. Sam can cover the first 15 minutes.

This is exactly the kind of information I would like to get back when asking Athena to prepare me for tomorrow’s meetings. I could spend quite some time looking at my calendar without figuring out that Sam can help me!

In the [previous post](/posts/2026-12-16_athena-002-where-did-my-discussion-go/), the answer was already in a file. Remember `read_tomorrow` and `read_unread` in the [console application](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/)? A model could request either tool. I’ve brought both back into the WPF application, this time with a choice of accounts. But if I’m still replaying a file without a model, who calls my methods? Follow me in the [corresponding C# code](WorkCallbacks.cs.txt).

### Where does the answer come from?

In the [WPF application](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/), here is the question submitted to the offline replay when clicking on **Run demo** in a new discussion:

> Prepare me for tomorrow’s meetings. Use your available tools to find conflicts, reminders and supporting email. Cite the thread IDs.

A mail *thread* groups a message and the corresponding replies. In my example, `W-23` identifies the one about the change of starting time.

The desktop test used the **Assistant** profile (access to both mail and calendar), the **Work** account and the **Normal** scenario. Here are the interesting lines of the answer built by Athena:

```text
09:30–10:00  Orchid review · reminder 09:15
09:45–10:15  Launch check-in · reminder 09:40
Conflict 09:45–10:00: Orchid review / Launch check-in.
```

And a little bit further down:

```text
For Launch check-in [W-23] Launch check-in moved: Launch check-in moved to 09:45 tomorrow. Sam can cover the first 15 minutes.
```

If you remember the file used to simulate the notifications sent by the Copilot SDK, you might be tempted to look for “09:45” in Orchid.jsonl. Good luck :^)

For the final answer, the file only provides a prefix (“Local briefing” in this case). Here is the line added to **PlayAsync** in ReplayRuntime.cs:

```csharp
final.Data.Content += await briefing.PrepareAsync(token);
```

I’m still using the offline replay of the previous post. No question is sent to Copilot. However, if you set a breakpoint in either of my two C# methods, the breakpoint can now be hit!

### Which methods can Copilot call?

In the [first post](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/), I used **CopilotTool.DefineTool** to give a name and a description to a C# function that Copilot could ask my application to execute. The SDK calls such a function a *tool*.

When I open a discussion, I create an object in charge of returning the data (a *provider*). Have a look at the parameters passed to the **DemoTools** constructor:

```csharp
var providers = new FictionalProviders(info.Demo);
var tools = new DemoTools(info, providers, providers, Trace);
```

No, this is not a cut and paste bug. The second parameter is an **IMailProvider** and the third one an **ICalendarProvider**. For the time being, the same class implements both interfaces.

Depending on the profile selected when creating the discussion, the constructor registers the following callbacks (the C# methods to call back when a tool is requested):

```csharp
if (Scope.CanReadMail)
    Register(MailName, ReadMailAsync, "Read fictional unread threads with their IDs and previews.");
if (Scope.CanReadCalendar)
    Register(CalendarName, ReadCalendarAsync, $"Read fictional meetings for tomorrow ({Scope.Tomorrow:yyyy-MM-dd}), including reminders and linked thread IDs.");
```

**Register** passes the method to **CopilotTool.DefineTool** and keeps the returned object (an **AIFunction**) in a dictionary indexed by the tool name. For my discussion, I have two entries: `read_unread` for **ReadMailAsync** and `read_tomorrow` for **ReadCalendarAsync**. Had I selected **Calendar** instead of **Assistant** when creating the discussion, only `read_tomorrow` would be in the dictionary.

What about the parameters? Here is the complete implementation of **ReadMailAsync**:

```csharp
private Task<ReadResult<MailThread>> ReadMailAsync(
    [Description("Exact fictional account ID listed in the tool description.")] string accountId,
    CancellationToken token) => ExecuteAsync(MailName, accountId, _mail.UnreadAsync, token);
```

Two parameters in C# but only one to specify when asking to execute the tool:

```json
{"accountId":"Work"}
```

The second parameter allows the caller to interrupt the operation. The following test checks the list of parameters exposed to the model for each registered function:

```csharp
var input = tool.JsonSchema.GetProperty("properties");
Assert.Equal("accountId", Assert.Single(input.EnumerateObject()).Name);
```

### Who is calling ReadMailAsync?

In the offline example, the answer is in **DemoBriefing.PrepareAsync**:

```csharp
var mail = scope.CanReadMail ? tools.InvokeDemoAsync<MailThread>(DemoTools.MailName, token) : null;
var calendar = scope.CanReadCalendar ? tools.InvokeDemoAsync<Meeting>(DemoTools.CalendarName, token) : null;
if (mail is not null && calendar is not null)
    await Task.WhenAll(mail, calendar);
```

Notice that my question is not even passed to **PrepareAsync**. If I ask for the weather forecast, I’ll still get my two meetings!

**InvokeDemoAsync** first asks **DecideAsync** for permission to execute the function. For example, the request must correspond to the current discussion, `read_unread` must be registered and the only argument must be `accountId` with the value `Work`. If the call is approved, here is where the dictionary comes in handy:

```csharp
var arguments = new AIFunctionArguments { ["accountId"] = accountId };
var value = await _functions[name].InvokeAsync(arguments, token);
```

For `read_unread`, **InvokeAsync** calls **ReadMailAsync** which passes `_mail.UnreadAsync` to **ExecuteAsync**. The same **ExecuteAsync** method is used for the calendar but this time with `_calendar.TomorrowAsync`. In both cases, the parameter named `read` below is the method of the provider to call:

```csharp
if (!_functions.ContainsKey(name) || accountId != Scope.Account.ToString())
    throw new UnauthorizedAccessException("Account outside the discussion.");
token.ThrowIfCancellationRequested();
var rows = await read(Scope.Account, token);
outcome = $"ok · {rows.Length} rows";
return new(true, rows);
```

Why check the account again? One of the tests calls **InvokeAsync** directly with `Home` on a function registered for `Work`. **DecideAsync** is never called. Without even getting to the provider, **ExecuteAsync** throws an **UnauthorizedAccessException**.

### Am I going to get two calls at the same time?

Here is how Athena displays the beginning of each call in the event inspector for a new Assistant discussion (I’m only showing the `started` lines):

```text
REPLAY  host · C# #1 read_unread · started
REPLAY  host · C# #2 read_tomorrow · started
```

`host` means that Athena generated the trace. The number following `C#` allows me to find the corresponding completion with the number of rows returned and the elapsed time in milliseconds. The time is measured in **ExecuteAsync** (certainly not the time taken by a model to answer my question). The replay test checks that both calls returned two rows each.

The call to **Task.WhenAll** doesn’t tell me whether the first method has already returned by the time the second one is called. As a matter of fact, my fictional providers simply return an array wrapped in a completed task.

In **DemoToolsTests.cs**, I replaced both providers with a single class where each method waits until the test allows the method to return. The test waits for both methods to be entered, checks that **PrepareAsync** has not completed and only then lets the two calls return. This shows that my code supports two outstanding calls. This doesn’t tell me anything about the order in which Copilot would ask for these calls.

### Who figured out that I have a conflict?

Neither provider! The calendar returns the starting time, the end time, a reminder, the subject and the identifier of the corresponding mail thread for each meeting. **PrepareAsync** sorts the meetings by starting time. For each meeting, I only need to look at the next ones starting before the end of the current one:

```csharp
foreach (var second in ordered.Skip(i + 1).TakeWhile(item => item.Start < first.End))
{
    var end = first.End < second.End ? first.End : second.End;
    lines.Add($"Conflict {second.Start:HH:mm}–{end:HH:mm}: {first.Subject} / {second.Subject}.");
}
```

The Launch check-in starts at 09:45, before the end of the Orchid review at 10:00. The first meeting ends at 10:00 and the second one at 10:15. Taking the earliest of the two end times gives me the end of the conflict. Note the strict comparison with `first.End`. Moving the Launch check-in to 10:00 would be enough to get rid of the conflict.

How do I find Sam’s mail? I don’t have to parse “09:45” in the body of the message nor compare the subjects. In my fictional data, the **ThreadId** of the Launch check-in and the **Id** of the unread thread are both equal to `W-23`. Here is the code executed for each unread thread:

```csharp
var linked = meetings?.Items.FirstOrDefault(item => item.ThreadId == thread.Id);
var label = linked is null ? "Unread" : $"For {linked.Subject}";
lines.Add($"{label} [{thread.Id}] {thread.Subject}: {thread.Preview}");
```

The text about Sam covering the first 15 minutes comes from **Preview**. Athena added “For Launch check-in”.

### What if I can’t read my mail?

In the **MailUnavailable** scenario, the mail provider throws an exception. **ExecuteAsync** catches the exception and returns an empty array with **Available** set to false. Have a look at the checks made on the resulting partial answer:

```csharp
Assert.Contains("Conflict 09:45–10:00", partial);
Assert.Contains("Mail unavailable", partial);
Assert.DoesNotContain("No unread", partial);
Assert.DoesNotContain("W-23", partial);
```

I still have enough information to detect the conflict but I have no way to know whether Sam can help me. In the **Empty** scenario, both calls succeed and return zero rows with **Available** set to true. Only in this second case can I tell the user “No unread threads.”

### And Copilot?

When running with `--live`, Athena gives the SDK the functions registered for this discussion and **DecideAsync** as the method to call to request permission. The language model decides which tools to request, if any. For an approved call, the [.NET implementation of the Copilot SDK](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Session.cs#L1612-L1616) calls **InvokeAsync** on the corresponding function. **DemoBriefing.PrepareAsync** is not involved in this case.

All 18 tests passed. The desktop replay test checked the presence of the 09:45–10:00 conflict and `W-23` in the answer displayed by Athena. The separate test with the native Copilot runtime stopped at “Copilot: Signed out”. No question was sent to Copilot. Which tools a model would request and how the model would explain the conflict remain to be seen.

You can download the [C# extracts from DemoTools.cs and DemoBriefing.cs](WorkCallbacks.cs.txt) to follow the calls.

<!-- Pending publication: Phase003-Tools and docs/CopilotSDK.html#tools-policy. -->

### Next step…

So far, the only thing I’ve allowed Athena to do is read my mail and my calendar. Suppose I now ask Athena to move the Launch check-in to 10:00. I would like to have a look at the invitation before anybody receives it. Where should I put the breakpoint this time?
