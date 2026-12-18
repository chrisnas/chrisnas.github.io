---
title: "Athena Part 12 - What did I keep in Athena?"
date: 2026-12-17T01:37:00+01:00
description: "I can see the subject of a private mail in the discussion window. How do I make sure that Copilot doesn’t get the same information when I click on Send?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena"]
draft: true
cover:
  image: "PrivatePanel.svg"
  alt: "Two tests using fictional data: the private briefing flags an overlap across calendars, while the chat receives only the typed text."
  relative: true
---

Here is how I started the [first post of this series](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/):

> I would like to double-click on a small icon on my Windows desktop and ask:
>
> Prepare me for tomorrow’s meetings.

I even had an example in mind. One of the attendees sent me a mail asking me to have a look at the latest version of a document before the meeting. If the only information I get back is the list of meetings, I might as well open Outlook!

I now have [my icon](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/) (one click on the owl is enough). What about the mail?

### Where did I get Sam’s mail?

In the first post, I was interested in figuring out how Copilot could call a C# method to get the list of my meetings. In the version of Athena I’m going to install, I would like to make sure that Copilot **cannot** call the method reading my calendar!

To understand why, let’s start with the **Demo** option selected by default the first time Athena is started. Click on **Run demo** and have a look at the answer for the fictional Work account:

```text
Conflict 09:45–10:00: Orchid review / Launch check-in.
```

Click on **Demo card** and select **W-23**. Here is the corresponding mail from Sam:

> Launch check-in moved to 09:45 tomorrow. Sam can cover the first 15 minutes.

How did I find this mail? As explained in [Part 3](/posts/2026-12-16_athena-003-who-is-calling-my-csharp-methods/), I took great care to give the Launch check-in and Sam’s mail the same identifier :^)

```csharp
var linked = meetings?.Items.FirstOrDefault(item => item.ThreadId == thread.Id);
```

I also provided the text about the first 15 minutes in the **Preview** property of my fictional mail. Neither the common identifier nor this text is available from the two reads I kept for my own accounts. The application asks for the subjects of unread mails, not their bodies. A meeting and a mail with similar subjects don’t necessarily have anything to do with each other.

As a matter of fact, I don’t even need a model to get the answer in Demo mode. Athena replays a predefined sequence of notifications and executes the two C# functions locally. Typing a completely different question doesn’t change the scenario.

### What happens if I select two calendars?

Select **Private** in Settings, click on **Save and exit** and restart Athena (don’t forget to save any unsent text first). The discussion is still a replay! To prepare a briefing for the accounts I have explicitly connected, I have to open **Mail & calendar**, select the accounts and click on **Prepare briefing**. Signing in to Copilot is not required.

Follow me in **AccountDesk.SearchAsync**. Here is the interesting part:

```csharp
var coverage = await new AccountSearch(_vault, new DesktopConsent(_http), _http).ReadAsync(selected, day, query, token);
token.ThrowIfCancellationRequested();
Output = new PrivateBriefing(day).Format(coverage);
```

For each selected account, **AccountSearch** checks the permissions to read the calendar and the mailbox separately. The C# code filters the subjects of the unread mails retrieved. Each list (called a *feed*) has its own result. If I can’t read my mail, I still want my meetings!

```csharp
internal sealed record Coverage(string Source, Feed Feed, Hit[] Hits, string? Warning = null);
```

For example, here are the four results passed to **Format** in ProductTests.cs. No Microsoft or Google account was used for this test. The variable `start` corresponds to December 17, 2026 at 09:00 UTC:

```csharp
var text = new PrivateBriefing(day).Format([
    new("Microsoft", Feed.Tomorrow, [new("hidden", "Review", start, start.AddHours(1))]),
    new("Google", Feed.Tomorrow, [new("hidden", "Planning", start.AddMinutes(30), start.AddHours(2))]),
    new("Microsoft", Feed.Unread, [new("hidden", "Title\nonly", start.AddHours(-8))]),
    new("Google", Feed.Unread, [], "Not granted.")
]);
```

If I check each calendar separately, I have no conflict. Each calendar contains only one meeting! Here is why I first build a single list of meetings in [PrivateBriefing.cs](PrivateBriefing.cs):

```csharp
var meetings = feeds.Where(f => f.Feed == Feed.Tomorrow)
    .SelectMany(f => f.Hits.Select(h => (Source: Clean(f.Source), Item: h)))
    .Where(row => row.Item.Start < end && row.Item.End > start)
    .OrderBy(row => row.Item.Start).ToArray();
```

Be careful, `start` in this method is midnight at the beginning of tomorrow, not 09:00 as in the test. The end of the interval is the next local midnight (remember the [23-hour day](/posts/2026-12-16_athena-007-reading-mail-through-mcp/)). A meeting starting tonight and ending tomorrow morning will be taken into account too.

While iterating the sorted list, I keep track of the latest end time of the meetings already encountered in `busyUntil`. I skip all-day events for this computation. When I get to Planning at 09:30, `busyUntil` is 10:00. Here are the corresponding lines for the test data:

```text
Google · Unread incomplete: Not granted.

Calendar · 2 found
12-17 09:00–12-17 10:00 · Review · Microsoft
Overlap · 12-17 09:30–12-17 11:00 · Planning · Google
```

Neither Microsoft nor Google provided the “Overlap” information. And the first line doesn’t tell me that I have no unread mail in Gmail. The test simulates a missing permission. Notice also that the identifier `hidden` is not displayed. The subject `Title\nonly` is displayed as “Title only” on a single line.

For each mailbox, I display up to ten of the most recent matching subjects. The search is limited to the messages retrieved (at most three pages of 20 per mailbox). If another page is available, Athena reports that the result is incomplete.

### What does “Show in discussion” mean?

This is the button I would like you to have a closer look at. The same **Mail & calendar** window is available in **Copilot** mode. I want to see the briefing while discussing with Copilot. Do I have to send the briefing to Copilot?

Here is the code in ChatWindow.xaml.cs:

```csharp
_model.Current?.ClearPrivateBriefing();
if (new ProviderWindow(this, accounts).ShowDialog() == true)
    _model.Current?.ShowPrivateBriefing(accounts.Output);
```

**ShowPrivateBriefing** sets a property named **PrivateSummary**. In the same window, the read-only text box displaying the briefing gets its text from `Current.PrivateSummary` and the edit box where I type my question gets its text from `Current.Draft`.

Why bother with two properties? Have a look at the following test in SessionTests.cs. I’m using a small class called **Probe** in place of the Copilot session to keep a copy of each message submitted by the application:

```csharp
discussion.ShowPrivateBriefing("untrusted subject sentinel");
Assert.True(discussion.HasPrivateSummary);
discussion.Draft = "Typed text only";
await discussion.SendAsync(Delivery.Send);
Assert.Equal("Typed text only", Assert.Single(probe.Messages).Prompt);
```

The word “sentinel” allows me to look for a string that should never have left the panel. Here are two more checks in the same test:

```csharp
Assert.DoesNotContain(discussion.Transcript.Lines, line => line.Text.Contains("sentinel"));
Assert.All(Directory.GetFiles(_root, "*", SearchOption.AllDirectories),
    path => Assert.DoesNotContain("sentinel", File.ReadAllText(path)));
```

The word was neither in the discussion nor in any file in the test directory. Since [Read aloud](/posts/2026-12-17_athena-009-talking-to-my-wpf-application/) looks for a completed answer in the discussion, the private panel is not a candidate for playback either.

Click on **Dismiss**, select another discussion or simply close the discussion window. The private text disappears. The unsent question stays in the edit box when the window is hidden. Of course, if I copy the subject into my question and click on **Send** in Copilot mode, I’ve just sent the subject to Copilot!

### So, what did I keep from the Copilot SDK?

The third option in Settings is **Copilot**. Here is how the application chooses the code in charge of the discussion at startup:

```csharp
var live = profile.SignedOut || profile.Settings.Mode == ChatMode.Copilot;
IChatRuntime runtime = live ? new CopilotRuntime(root, profile.SignedOut) : new ReplayRuntime(root);
```

`SignedOut` is used by a test to start the real runtime without using an existing sign-in. This explains why I can get “Runtime: Ready” and “Copilot: Signed out” at the same time.

In Copilot mode, I use one **CopilotClient** in the process and one session per discussion. I kept the [streaming of the answer and the Stop button](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/), the ability to [resume a discussion, queue a question or correct one](/posts/2026-12-16_athena-002-where-did-my-discussion-go/) and the choice of the model. The functions reading connected accounts are not registered as tools in these sessions.

I kept the [in-process runtime](/posts/2026-12-17_athena-010-measuring-the-cost-of-hosting-copilot/) for simplicity, not because I proved that loading a library was faster than starting another process. I don’t need [several agents](/posts/2026-12-16_athena-005-do-i-need-several-agents/) or a [separate mail server process](/posts/2026-12-16_athena-007-reading-mail-through-mcp/) to compare the starting and ending times of two meetings in C#.

The [review of an invitation](/posts/2026-12-16_athena-004-who-authorized-this-invitation/) is still available as a simulation. I didn’t keep the [workflow saving the pending approval](/posts/2026-12-17_athena-011-resuming-a-workflow/). There is no code to send a real invitation or update a calendar. The [skill and memory experiments](/posts/2026-12-16_athena-006-meeting-preferences/) stayed in the sample application too.

### What happens tomorrow morning at 8:00?

Nothing, unless I enable the [schedule](/posts/2026-12-16_athena-008-missed-briefing/) and leave Athena running (or restart the application later that day). For connected accounts, I have to select the accounts again in **Schedule** and confirm that I agree to these unattended reads.

This time, I’m interested in counts for **today’s** meetings and reminders and for unread mail received yesterday and today up to the time of the check. No need to retrieve the subjects. Here is what **BriefingJob** returns:

```csharp
var counts = await local.ReadAsync(settings.Slots, day, run.Started, token);
return new("Private briefing · counts are not saved.", counts.Incomplete, counts.Text);
```

The first string goes to the history. The last one is displayed in **Latest temporary result**. Restarting Athena doesn’t bring back these counts. No scheduled question is sent to Copilot.

Private and Copilot share the account connections and the schedule, not the discussion histories. The Windows Data Protection API encrypts the information needed to reconnect under the current Windows user. This doesn’t encrypt the text of my discussions. **Disconnect** removes the local connection. Revoking the permission granted to the application at Microsoft or Google is a separate operation.

By default, I keep the discussions until I delete them. In Settings, I can ask Athena to delete discussions inactive for 30 days when starting the corresponding mode. Simply reopening a discussion doesn’t reset the 30 days. Trying to send a message does.

### Can I still run the samples?

I wanted to be able to install Athena and still run the application used for a previous post. Have a look at these two lines in the PowerShell script testing the setup:

```powershell
$ga = Join-Path $profiles "GA\Rehearsal-$id"
$voice = Join-Path $profiles "Phase009-Voice\Rehearsal-$id"
```

Yes, the same identifier on purpose! The test started both applications at the same time, opened both owls and checked that both processes were still running with separate folders under `%LOCALAPPDATA%\Athena`.

The unsigned setup includes the Copilot runtime but requires the x64 .NET 10 Windows Desktop Runtime to be installed. To avoid modifying my own installation, the script passes `--sandbox` followed by the name of a temporary directory to the setup. The test uses fresh application folders under the same Windows account. It doesn’t create a Start menu shortcut.

The script installed version 0.9.0, upgraded to 1.0.0 and checked that the installer refused to go back to 0.9.0. Both packages were built from the **same sources**. Uninstalling removed the application files but left the settings and an unrelated file alone.

The desktop test also opened Sam’s mail in the demo, rejected a simulated send, approved a simulated move to 10:15 and restarted Athena. The previous answer still contained the original 09:45 conflict and W-23. The daily briefing still had a single entry in the history.

All 83 offline tests and the separate Windows speech enumeration test passed. The tests used simulated responses for Microsoft and Google. No live mailbox, calendar, model or audio device was exercised. Installation under a clean Windows account and Start menu integration still need to be checked.

### Prepare me for tomorrow’s meetings

In the first post I asked “But what if I send only the question? Who is going to call my C# method?”

For my private briefing, the answer is the **Prepare briefing** button. The [C# code building the list](PrivateBriefing.cs) doesn’t even have a reference to a Copilot session.

Suppose one of the unread subjects is “Orchid review material”. I still have to open the mail to find out which document to read. However, I can now ask “What questions should I ask during a design review?” without telling Copilot who sent me the document, what the project is called or who I’m meeting at 09:30.

<!-- Pending publication: GA source. No public repository or installer link yet. -->
