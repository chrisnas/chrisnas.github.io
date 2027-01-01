---
title: "Athena Part 2 - Where did my discussion go?"
date: 2026-12-16T17:05:00.000Z
description: "I got my questions and the corresponding answers back. Where are all the other events I received while the answers were being generated?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena"]
draft: true
cover:
  image: "OrchidHistory.svg"
  alt: "The five history entries reconstructed from the Orchid replay test: two user messages, an answer, a queued message and its answer."
  relative: true
---

In the [previous post](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/), I didn’t have to write a single line of code to save my discussion when closing the window. I was cheating a little bit since the window was simply hidden :^)

Now I would like to select **Exit Athena**, start the application again, click on the owl and get my discussion back. Do I have to save the text of each question and the corresponding answer in a file? And if I do, how am I going to tell Copilot which discussion I’m referring to when I ask “Who owns the follow-up?”

If you tried [changing the model](/posts/2026-12-27_athena-llm-providers/), you might have another question: can I continue the same discussion with a different model? A discussion identifier tells the runtime **which history** I want. A model identifier tells it **which model** I want to answer. Neither is a credential. This version of Athena uses GitHub Copilot or an offline replay. It doesn’t carry over the interlude’s provider settings. To try another provider after restarting, I would have to supply the connection and credentials again and check whether the new model can use that history.

There is another piece of information I would like to get back. Remember the notifications (called events by the Copilot SDK) used to display the answer a few words at a time? Can I get the list of these events too?

### Let’s have two discussions

To make sure I’m getting back the right discussion, I need at least two of them. In addition, I would like to know exactly which events to expect. Rather difficult if I ask Copilot the same question twice and get two different answers…

Have a look at [Orchid.jsonl](Orchid.jsonl) in a text editor. Each line of this file describes one event in JSON. I’m using this file as a script to simulate the notifications in the Windows Presentation Foundation (WPF) application. This explains the **OFFLINE REPLAY** indication at the top of the window. Nobody recorded a discussion with Copilot. As a matter of fact, the **ReplayRuntime** class doesn’t even create a **CopilotClient**.

Follow me in the `TwoSessionsSteerQueueRestartAndDeleteWithoutDuplicates` test (I should have picked a shorter name). I’m naming the first discussion *Orchid* and sending the following question:

> Prepare me for tomorrow’s meetings

While waiting for the answer, the test starts another discussion and sends “Second discussion”. Both discussions are now busy. Let’s go back to the first one:

```csharp
chat.Current = a;
a.Draft = "Focus on the owner";
Assert.True(a.CanSteer);
await a.SendAsync(Delivery.Steer);
a.Draft = "Then a follow-up";
await a.SendAsync(Delivery.Queue);
```

Why two additional buttons to send a message?

* **Steer** allows me to give more details about the question being answered. In my example, I’m interested in figuring out who will be in charge of the follow-up.
* **Queue** allows me to ask another question without waiting for the end of the current answer.

Open Orchid.jsonl again and look for `"type":"assistant.message"`. There are **two** possible endings in the file. The replay code picks the second one if I click on Steer in time:

```text
Orchid · 09:30
Revised focus: ask who owns the follow-up and agree on a deadline.
```

You could replace “Focus on the owner” with “What is the weather like in Toulouse?” and get exactly the same answer! The replay code checks how I sent the message, not what I typed. With the SDK, Athena asks for immediate delivery for Steer and for delivery after the current answer for Queue. A late correction can end up in the queue too.

### Are we done?

Here are the two successive status strings checked in the desktop application during the replay of a single question:

```text
Message complete · waiting for idle
Idle
```

Why wait if the message is complete? Have a look at the last three lines of Orchid.jsonl. Even after getting the complete answer, I’m still going to receive two notifications about the question just answered (`assistant.usage` and `assistant.turn_end`). The last notification, `session.idle`, tells me that there is no more work pending for the whole discussion.

In the case of my first discussion, there is another question in the queue! The replay code starts processing “Then a follow-up” before reporting `session.idle`. The second discussion is already idle while the first one is still busy.

If you expand **Event inspector**, you get the last 150 entries for the selected discussion. For example, here is how Athena formats the `assistant.usage` line of the script:

```text
REPLAY  event  root  assistant.usage  tokens in 42 / out 18
```

A token is a piece of text counted by the model (a word can be split into several tokens). The two values are supposed to tell me how many tokens were passed to the model and how many tokens the model generated for **one call**. In this example, 42 and 18 come straight from the file. Athena didn’t count anything and no model was called.

`REPLAY` tells me that Athena is running the script. `event` means that the notification has just been received (as opposed to `history` when read back from disk). Athena adds `root` when the notification doesn’t specify an assistant identifier. Notice that neither the question nor the answer appears in this line.

### What did I save?

The SDK calls a discussion a *session*. To find the session corresponding to “Orchid”, Athena saves a small file per discussion. Here is the C# class describing the content of such a file:

```csharp
internal sealed record DiscussionInfo(Guid Id, string Name, string Model)
{
    // Never accept a free-form runtime session ID from a file or a text box.
    [JsonIgnore]
    public string SessionId => $"athena002-{Id:N}";
}
```

Each time I create a discussion, Athena generates a unique identifier (a `Guid`). To get the identifier of the corresponding Copilot session, I simply prefix the 32 hexadecimal digits of the `Guid` with `athena002-`. No need to save the same information twice (this explains the **JsonIgnore** attribute). Renaming the discussion to “Orchid” changes **Name** but not **Id**. **Model** contains the selection for this discussion (`recorded` in this example).

Neither the questions nor the answers are saved in these files. Where is the text?

For the offline example, have a look at the **Emit** method in ReplayRuntime.cs:

```csharp
private void Emit(SessionEvent evt)
{
    evt.Id = Guid.NewGuid();
    if (evt is UserMessageEvent or AssistantMessageEvent)
        File.AppendAllText(file, evt.ToJson() + Environment.NewLine);
    receive(evt);
}
```

Each discussion has its own file under `%LOCALAPPDATA%\Athena\Phase002-Sessions\Replay\Recordings` when you start Athena with `--replay`. This file is the *journal* of the discussion. Don’t confuse this file with Orchid.jsonl! The latter is the script embedded in the application. The journal contains my actual questions and the answers selected by the replay code.

Note the position of `receive(evt)` with respect to the `if` statement. My application gets notified for **all** the events but only the user messages and the complete answers are written to disk.

### Why only five events?

Before shutting down, the test keeps a copy of the text displayed in the first discussion:

```csharp
var original = a.Transcript.Lines.Select(line => line.Text).ToArray();
await chat.ShutdownAsync();
```

The test creates another **ChatViewModel** (the object managing the list of discussions) and another **ReplayRuntime** using the same temporary folder, in the same test process. Once the discussion has been retrieved by its session identifier, here are the interesting checks:

```csharp
Assert.Equal("Orchid", restored.Name);
Assert.Equal(original, restored.Transcript.Lines.Select(line => line.Text));
Assert.Equal(5, restored.Transcript.Inspector.Count);
Assert.All(restored.Transcript.Inspector, row => Assert.Contains("history", row));
```

The first two entries correspond to my original question and “Focus on the owner”. I have only one answer for these two messages. Next come “Then a follow-up” and the corresponding answer. This explains the five lines at the beginning of this post. The other discussion has only two lines. Switching back to Orchid a second time gives me the same text without any duplicate.

Where are the bits and pieces of the answer, the 42 input tokens and the notification that the session is idle? None of these notifications passed the test in **Emit**. I can read the whole discussion but I can’t tell how many notifications were needed to display the first answer.

### What about the Copilot SDK?

In the case of a real Copilot session, the runtime takes care of the journal. I don’t save a second copy of the discussion. Here is how **CopilotRuntime.OpenAsync** uses the session identifier:

```csharp
var session = options is ResumeSessionOptions existing
    ? await _client!.ResumeSessionAsync(info.SessionId, existing, token)
    : await _client!.CreateSessionAsync((CreateSessionOptions)options, token);
```

One detail is worth mentioning. Suppose I saved the address of the C# method to call when a new message is available. What would I do with this address in another process? I have to register the method again. The following line is executed **before** either call:

```csharp
options.Events = new SessionEventOptions { Streaming = true, OnEvent = receive };
```

Once the session is open, **GetEventsAsync** retrieves the events kept by the runtime. Does the SDK use the same `if` statement as my replay code? Don’t count on the five events! Have a look at the [Ephemeral property of SessionEvent in version 2.0.15](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Generated/SessionEvents.cs#L212-L219). When this property is true, the runtime delivers the notification but doesn’t write the event to the journal. For example, if a notification with the number of tokens is marked as *ephemeral*, I can display the two counts when I receive the notification but I can’t retrieve them later from this event on disk.

Now look for `ephemeral` in Orchid.jsonl. You won’t find a single occurrence! My replay code selects two types of events without even looking at this property. The missing counts in the test tell me what **I** saved, not what Copilot saves.

### Am I going to display the same message twice?

What happens if the SDK calls my method while I’m still retrieving the history? And what if the event I just received is also in the history?

In **Discussion.AttachAsync**, I keep the notifications received while loading the discussion in a temporary list. I first display the history and then process the list. Here are the first two lines of **Transcript.Apply** called in both cases:

```csharp
if (evt.Id != Guid.Empty && !_events.Add(evt.Id))
    return false;
```

The trick is to use a **HashSet** of event identifiers. **Add** returns false if the identifier is already in the collection. In **SessionTests.cs**, the same event containing “Retained” is provided twice (once by calling my method and once as the result of the call to retrieve the history). Only one “Retained” is displayed.

Note that I’m using the **event** identifier, not the **message** identifier. The three notifications used to build the temporary answer have three different event identifiers but the same message identifier. If I used the message identifier in my **HashSet**, I would stop displaying the answer after “Orchid · 09:30”!

You can download the [C# extracts for saving and reopening a discussion](Restart.cs.txt) and compare the checks in the test with the [script](Orchid.jsonl). All eight tests passed. The separate desktop check with the real Copilot runtime went as far as “Runtime: Ready” and “Copilot: Signed out”. Recovering a discussion with a signed-in account is still to be tested.

<!-- Pending publication: Phase002-Sessions and docs/CopilotSDK.html#sessions. -->

### Next step…

There is still something bothering me. In the [console application](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/), two C# methods supplied my meetings and mail. Here, the answer is already in a file! In the [next post](/posts/2026-12-16_athena-003-who-is-calling-my-csharp-methods/), let’s put these methods back into Athena and find out who calls them during a replay.
