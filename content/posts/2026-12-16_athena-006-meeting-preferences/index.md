---
title: "Athena Part 6 - How does Athena remember my meeting preferences?"
date: 2026-12-16T22:05:00.000Z
description: "I changed my mind about the starting time of my meetings. How do I tell Athena once and get the new preference taken into account in another discussion?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena"]
draft: true
cover:
  image: "WorkPreference.svg"
  alt: "Offline Work example: the 09:30 and 09:45 meetings are too early for a 10:00 start but both start before noon."
  relative: true
---

At the end of the [previous post](/posts/2026-12-16_athena-005-do-i-need-several-agents/), I wanted Athena to remember that I would like to have 15 minutes between two meetings.

Suppose I type “Leave 15 minutes between meetings” and, a few minutes later, I ask Athena how much time I would like to have between two meetings. If I get “15 minutes” back, what have I proved? Not much if I’m still in the same discussion!

I would rather exit Athena, restart the application, create a **new** discussion and ask the following question:

> Prepare me for tomorrow’s meetings

For this first experiment, let’s pick a preference that is even easier to check. I don’t want any meeting to start before 10:00. Remember the [Orchid review and the Launch check-in](/posts/2026-12-16_athena-003-who-is-calling-my-csharp-methods/) starting at 09:30 and 09:45? I should be able to complain twice :^)

### Who counted my meetings?

In the offline version of Athena, open an Assistant discussion for the fictional Work account with the Normal scenario. Click on **Account memory**, select **Start at or after 10:00** and click on **Save**. Create another Work discussion, type “Prepare me for tomorrow’s meetings” and click on **Send**.

Here is the additional information provided at the end of the briefing:

```text
Scheduling preference: Prefer meetings starting at or after 10:00. Outside preference: 2.
```

What if I exit Athena? The test in **ReplayTests.cs** shuts down the code managing the discussions and the offline replay, creates new instances in the same process and reopens the second Work discussion using the same files. The test checks the text of the previous answer and asks the question again. Still two meetings starting too early.

Now select **Start before 12:00**, save and ask the same question:

```text
Scheduling preference: Prefer meetings starting before 12:00. Outside preference: 0.
```

Neither meeting has been moved (and I still have a conflict). The calendar provider returns the same two meetings. Follow me in **SessionKnowledge.FormatReplay** to figure out where the two values come from:

```csharp
var outside = calendar.Items.Count(item => Settings.Preference == MeetingPreference.AfterTen
    ? item.Start.Hour < 10 : item.Start.Hour >= 12);
text += $" Outside preference: {outside}.";
```

No need to ask a language model to count the meetings. As a matter of fact, **FormatReplay** doesn’t even look at the text of my question. The interesting part is how **Settings.Preference** got initialized in a discussion where I never specified any preference.

### Where did I save 10:00?

Here is the list of choices in KnowledgeStore.cs:

```csharp
internal enum MeetingPreference { None, AfterTen, BeforeNoon }
```

Clicking on **Save** stores the selected value along with the state of a few check boxes (more on this later) in a file. If you are running the offline example with `--replay`, look for:

```text
%LOCALAPPDATA%\Athena\Phase006-Memory\Replay\Memory\Work.preference.json
```

Notice that the name of the file doesn’t contain the identifier of the discussion. Two Work discussions share the same file. What about my garden club meeting at 14:00? This meeting belongs to the Home account. The corresponding file is **Home.preference.json**. Neither Work nor Home is the account used to sign in to Copilot.

What if I already have two Work discussions open when I change the preference in one of them? Have a closer look at the last line of **KnowledgeStore.Save** inside the `lock`:

```csharp
Write(file, settings with { Revision = Guid.NewGuid() });
```

Each time the settings are saved, I generate a new identifier. Before sending a question, Athena checks whether the copy of the settings loaded for the discussion is still up to date:

```csharp
public bool Current => Settings == _store.Read(Settings.Account);
```

**AccountSettings** is a C# `record`. The comparison takes the values of the properties into account (including **Revision**). If the settings have changed, Athena reopens the idle discussion to reload the settings. If the discussion is still busy, I have to wait.

### But I didn’t type 10:00!

The Copilot SDK calls the text of the question a *prompt*. In **Discussion.SendAsync**, just before submitting the question, I give **SessionKnowledge.ApplyTo** a chance to modify the prompt:

```csharp
message.DisplayPrompt = message.Prompt;
var text = Preference.Length == 0 ? "No saved scheduling preference." : Preference;
message.Prompt = $"Current account ({Settings.Account}) · {text}\n\n{message.Prompt}";
```

Set a breakpoint after the last line. With my first preference, here is the content of **Prompt**:

```text
Current account (Work) · Prefer meetings starting at or after 10:00.

Prepare me for tomorrow’s meetings
```

**DisplayPrompt** still contains only what I typed. The replay code uses this property to display my question. Don’t use this trick to hide confidential information from the model! With a live session, the additional text is part of the question sent to Copilot.

Why not put 10:00 in the instructions provided when creating or resuming a discussion (the *system message*)? I use these instructions to explain how to handle a preference. For example, a preference never gives permission to [move a meeting](/posts/2026-12-16_athena-004-who-authorized-this-invitation/). The actual value is supplied with each new question.

### Where is my second skill?

Have a look at the two check boxes under **Trusted discovery**. A *skill* is a set of instructions stored in a SKILL.md file. For example, **meeting-prep** asks to start the answer with “Meeting preparation”, list the meetings in chronological order and report overlaps and reminders.

The second set of instructions, **source-check**, is shipped as part of a plugin called **athena-evidence**. In this example, the plugin simply tells Athena where to find another skill. No additional C# method is provided to read my mail.

Check **Meeting preparation skill** and **Evidence plugin**, save and ask the question again. In the offline replay, **FormatReplay** adds the heading and the following line using the identifiers returned by the mail provider:

```text
Source check: W-17, W-23
```

How do I know if the Copilot runtime can find the two SKILL.md files? Certainly not by looking at the string I just built in C#!

For this test, I’m using the native Copilot runtime (version 1.0.128 with version 2.0.15 of the SDK). The test checks that the user is **not** signed in, creates a session and asks the runtime for the list of available skills:

```csharp
await session.Rpc.Skills.EnsureLoadedAsync(token);
var catalog = await session.Rpc.Skills.ListAsync(token);
var names = catalog.Skills.Select(skill => skill.Name).Order().ToArray();
```

The first check returned only **meeting-prep**. In the [Empty mode used by Athena](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/), with automatic configuration discovery disabled, specifying the plugin directory was not enough. The plugin description contains `"skills": "skills"`. The first “skills” is the name of the property and the second one the name of a subfolder of the plugin.

In addition to specifying the plugin directory, I now explicitly add this subfolder to the list of directories containing skills:

```csharp
if (Settings.Plugin)
    roots.Add(_store.Bundles.PluginSkills);
options.Skills = new SessionSkillOptions
{
    Enabled = skills, IncludedBuiltinSkills = [],
    Directories = roots
};
```

Athena checks the files on disk against the copies embedded in the application before using these directories. Here is the check that passed in **DiscoveryTests.cs**:

```csharp
Assert.Equal(["meeting-prep", "source-check"], names);
```

I now know that the runtime found the two skills. I have no idea whether a model would have used either one to answer my question. No question was sent to a model.

### What about my 15 minutes?

Select **Enable SDK memory sample**, save, reopen **Account memory** and click on **Test callback offline**:

```text
Offline test: Leave 15 minutes between meetings.
```

This time I’m testing the C# method registered for the SDK to call when asked to store a piece of information (the **StoreMemory** callback). The button simulates the permission request and calls the method locally. Only the subject “Meeting buffer” and the exact sentence above are accepted for this exercise.

If you open **Work.sample.json**, you won’t even find “15 minutes”! Here is what **KnowledgeStore** saves to acknowledge the call:

```csharp
private sealed record Receipt(DemoAccount Account, string Origin);
```

The dialog box displays the origin of the call followed by the constant **SdkMemory.Fact**. The callback doesn’t change **Work.preference.json**. Here is what the corresponding test checks after exercising the callback:

```csharp
Assert.Equal(MeetingPreference.BeforeNoon, store.Read(account).Preference);
var turn = new MessageOptions { Prompt = "Tomorrow?" };
enabled.ApplyTo(turn);
Assert.DoesNotContain(SdkMemory.Fact, turn.Prompt);
```

In other words, Athena remembers that I prefer meetings before noon. I still haven’t implemented a rule to keep 15 minutes between meetings.

### How come six minus four is equal to three?

As a discussion grows, one way to reduce the amount of text supplied to a model is to replace older messages with a summary. This is called *context compaction*. Does this mean that I’m going to lose part of the [history of my discussion](/posts/2026-12-16_athena-002-where-did-my-discussion-go/)?

Click on **Replay compaction offline**. Here is the result:

```text
OFFLINE FIXTURE · no model or session changes
Context compaction started · working items: 6
Summary ready · not yet applied · working items: 6
Compaction succeeded · removed 4 messages · working items: 3
Fixture journal: 6 messages. No memory write.
```

Have a look at [the three simulated notifications](Compaction.jsonl). **CompactionLab.Run** starts with an array of six strings called `journal` and copies the six references into a separate list:

```csharp
var working = journal.ToList();
```

The second notification (`session.compaction_summarized`) contains both `"success":true` and `"applyPending":true`. The summary is ready but I still have six messages. Only the last notification (`session.compaction_complete`) with **Success** set to true triggers the following code:

```csharp
working.RemoveRange(0, checked((int)complete.Data.MessagesRemoved!.Value));
working.Insert(0, complete.Data.SummaryContent!);
```

The first four strings are replaced by one summary. The last two (“Who can cover?” and “Sam can help”) are kept as is. This explains the three items. The original array still contains six strings. Neither the array nor the list is the journal of the open discussion. The button doesn’t compact a Copilot session or modify a file.

### Please forget what I told you

In the Work discussion, select **Forget this account…** and confirm. The preference file (including the choices for the skill and the plugin) and the callback receipt are deleted. The test in **ReplayTests.cs** checks two apparently contradictory results:

```csharp
Assert.Equal(first, resumed.Transcript.Lines[1].Text);
Assert.DoesNotContain("Scheduling preference", await BriefAsync(resumed));
```

The original answer still tells me that two meetings start too early. The next answer no longer mentions a preference. Forgetting the setting doesn’t rewrite previous answers. If you want to make sure an old answer is not part of the question’s context, start a new discussion.

The same test recreates the application’s discussion list and replay runtime over the same files. Home still has its own “Start before 12:00” preference and the garden club meeting still starts at 14:00. One meeting outside my preference!

You can download the [C# extracts for these experiments](AccountMemory.cs.txt). All 56 offline tests and the separate native skill catalog test passed. The desktop replay also checked the preference in a second Work discussion. Neither a live memory request nor compaction by a model was tested.

<!-- Pending publication: Phase006-Memory and docs/CopilotSDK.html#extensions. -->

### Next step…

So far, my mail and my meetings are still hard-coded in C#. What do I have to change to read my own mail? Should I keep my C# methods or let a separate server do the work?
