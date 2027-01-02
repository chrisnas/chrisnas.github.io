---
title: "Athena Part 1 - Build your own WPF assistant in C#"
date: 2026-12-16T16:25:00.000Z
description: "How do I display the beginning of a Copilot answer while waiting for the end? And when can I ask another question after clicking on Stop?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena"]
draft: true
cover:
  image: "HelloAthena.svg"
  alt: "Athena’s owl with the runtime ready, GitHub signed out and GitHub Copilot auto requested."
  relative: true
---

At the end of [Part 0](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/), I was still missing my icon to start a discussion with Copilot. I now have my owl (one click is enough after all).

Now suppose I ask Athena to suggest twenty questions for my design review. After reading the first two, I already know which one I’m going to ask. With the console application of the previous post, by the time I can read the first question, Copilot is done generating the twenty questions. Not much point in adding a Stop button!

I would like to start reading the answer as soon as the first few words are available, interrupt Copilot and ask another question. Follow me into the C# code of a Windows Presentation Foundation (WPF) application to see how to implement this scenario.

### Ready but signed out?

Download the [Visual Studio solution](HelloAthena.zip) or [browse the source](https://github.com/chrisnas/Copilot/tree/e4e3f6868fbc37f516158593cbe35c9d19c7d879/Phase001-HelloAthena). Open an x64 Visual Studio Developer Command Prompt in the folder where you unzipped Athena.slnx. You need the .NET desktop development workload, version 10.0.403 of the .NET SDK and network access for the first build (including the download of the native Copilot library).

```bat
dotnet restore Athena.slnx --locked-mode
dotnet build Athena.slnx -c Release --no-restore
dotnet publish Athena\Athena.csproj -c Release --no-build -o Athena\bin\Isolated
Athena\bin\Isolated\Athena.exe --signed-out
```

Click on the owl. Here are the three strings displayed at the top of the discussion window during the desktop test:

```text
Runtime: Ready
GitHub: Signed out
Requested inference: GitHub Copilot / auto
```

How can I have a model selected and a runtime ready while signed out?

For this WPF application, I chose the in-process configuration. If you tried [the two hosting modes in the console](/posts/2026-12-16_athena-runtime-hosting/), you’ll know where to look for `copilot_runtime.dll` in `Athena.exe`. The `--runtime` and `--log-rpc` switches belong to those console experiments. Here are the last two lines of **CopilotRuntime.StartAsync**:

```csharp
await _client.StartAsync(token);
await _client.PingAsync("readiness", token);
```

The runtime answered the call to **PingAsync**. The string “readiness” is simply sent to the local runtime. I didn’t ask a language model to generate an answer to “readiness”. Athena can display “Ready”.

The `--signed-out` switch selects GitHub Copilot with `auto`, ignores any provider overrides, uses a separate folder and sets `UseLoggedInUser` to false when creating the Copilot client. The next call, **GetAuthStatusAsync**, tells me whether the user is signed in. In this case, the answer was no. The last line describes what I **requested**. Athena didn’t even create a Copilot session (the object representing a discussion).

Have a look at **SignedOutSmoke.ps1** in the Athena.Tests project. I even gave the child process settings for Ollama to check that `--signed-out` wins! The test entered “Unsent draft” in the edit box and checked that both Send and Stop were disabled. The test closed the window, clicked on the owl again and checked that “Unsent draft” was still there. How much code did I have to write to save and restore the text?

```csharp
private void HideChat(object? sender, CancelEventArgs e)
{
    e.Cancel = true;
    Hide();
}
```

None :^) The **Closing** event of the discussion window is cancelled and the window is simply hidden. Here is the corresponding code in **AvatarWindow.OpenChat**:

```csharp
_chat ??= new ChatWindow(_model, Close);
_chat.Show();
```

Use **Exit Athena** to really exit the application.

### Where is my calendar?

Restart Athena without `--signed-out`. With no overrides you need network access and a GitHub account with Copilot and model access. Sign in outside Athena. If you tried the [optional console interlude](/posts/2026-12-27_athena-llm-providers/), launch `.\Athena\bin\Isolated\Athena.exe` from the PowerShell window where you selected your provider. The WPF application uses the same settings. With BYOK, look for `GitHub: Not required (BYOK)`. For the rest of this post, I’m using the tests provided with the solution to generate the notifications and the replies.

Here is the question I would like to ask:

> Prepare me for tomorrow’s meetings. I have a fictional Orchid design review at 09:30. Give me twenty detailed questions for the team.

Why do I need to give the time and the subject of my meeting? Remember the breakpoints in `TomorrowAsync` and `UnreadAsync` in the console? Have a look at **CopilotRuntime.CreateChatOptions**:

```csharp
Tools = new SessionToolOptions { AvailableTools = [] },
Skills = new SessionSkillOptions { Enabled = false },
Events = new SessionEventOptions { Streaming = true },
```

I’ve temporarily removed the tools and the preparation skill. I don’t want to wait for a calendar callback to test my Stop button. Remember step 8 on [the slide](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/AgentHarness.png)? The console displayed the answer only after `SendAndWaitAsync` returned. The third line asks the SDK to notify me as pieces of text become available. This is called *streaming*.

### Still waiting for the end of the answer?

The **ChatViewModel** class exposes the properties used by the window. For example, the text you type is stored in **Draft** and **CanSend** tells WPF whether to enable the Send button. When you click on Send, **ChatViewModel.SendAsync** creates a **ChatTurn** instance to keep the question and the corresponding answer together:

```csharp
var turn = new ChatTurn(Draft.Trim(), dispatcher);
```

Let’s forget about the second parameter for the time being. Follow the call to **RunTurnAsync** and step into **CopilotRuntime.SendAsync**. Here is the complete implementation:

```csharp
public async Task<string?> SendAsync(string prompt, Action<SessionEvent> onEvent, CancellationToken token)
{
    using var subscription = Session.On<SessionEvent>(onEvent);
    var reply = await Session.SendAndWaitAsync(prompt, TimeSpan.FromMinutes(3), token);
    return reply?.Data.Content;
}
```

Yes, I’m still calling **SendAndWaitAsync**! The trick is to register the **OnEvent** method of my **ChatTurn** instance *before* sending the question. While **SendAndWaitAsync** is waiting for the complete answer, the SDK can call **OnEvent** several times. The `using` statement takes care of unregistering the method when **SendAsync** exits.

Each additional piece of text is called a *delta*. For example, the first test in **ChatTurnTests.cs** simulates the following three notifications:

```csharp
turn.OnEvent(Delta("Good "));
turn.OnEvent(Delta("hidden", agent: "other"));
turn.OnEvent(Delta("morning"));
```

Why three notifications to display “Good morning”? The second one is attributed to another assistant (the **AgentId** property of the event is set to “other”). **OnEvent** ignores events with a nonempty **AgentId**. Here is how the two remaining strings get concatenated:

```csharp
case AssistantMessageDeltaEvent delta:
    if (_messageId != delta.Data.MessageId)
    {
        _messageId = delta.Data.MessageId;
        _preview.Clear();
    }
    _preview.Append(delta.Data.DeltaContent);
    break;
```

The SDK provides the text to append in **DeltaContent** and the identifier of the message in **MessageId**. If the identifier changes, I don’t want the beginning of a new message appended to the end of the previous one. This explains the call to **Clear** on my **StringBuilder**. I also empty the buffer when the SDK reports a retry.

### On which thread?

The SDK can call **OnEvent** from a background thread. Remember the second parameter passed to the **ChatTurn** constructor? The WPF *dispatcher* allows me to ask the thread managing the window to execute a method (in this case **ShowPreview**):

```csharp
if (!_queued)
{
    _queued = true;
    dispatcher.InvokeAsync(ShowPreview, DispatcherPriority.Background);
}
```

What happens if “morning” is received before WPF gets a chance to display “Good ”? Since `_queued` is already true, there is no need to ask WPF to call **ShowPreview** a second time. When **ShowPreview** gets called, the buffer already contains “Good morning”. **OnEvent** and **ShowPreview** use the same `lock` around the buffer and the flag.

How does the text get displayed? **ShowPreview** copies the content of the buffer into the **Reply** property and notifies WPF that the value of this property has changed. In **ChatWindow.xaml**, the only information I need to give the read-only text box is where to get the text (`Text="{Binding Reply, Mode=OneWay}"`).

The other interesting case is when **SendAndWaitAsync** returns before WPF gets a chance to display the last few words. Have a look at the end of the first test in **ChatTurnTests.cs**:

```csharp
turn.OnEvent(Delta(" pending", message: "2"));
turn.Finish("Final");
turn.OnEvent(Delta("late"));
await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
Assert.Equal("Final", turn.Reply);
```

**Finish** replaces the temporary text with the complete answer and sets `_finished` to true. Both **OnEvent** and **ShowPreview** check this flag. Even after giving WPF a chance to execute the pending call to **ShowPreview**, the text is still “Final”.

### When can I enable the Send button again?

Clicking on Stop (or pressing Esc) completes a .NET `Task` that I’m using to signal that the user is no longer interested in the answer. I now have two tasks to wait for: the one returned by **CopilotRuntime.SendAsync** and the one completed by Stop. **Task.WhenAny** tells me which one completed first.

If Stop wins and the send is still pending, **TryAbortAsync** calls **CopilotSession.AbortAsync** to ask the runtime to interrupt the current answer. This request to the runtime is called a remote procedure call (RPC in the comment below) even though the runtime is loaded in my own process. Here is the corresponding code in **ChatViewModel.RunTurnAsync**:

```csharp
var send = runtime.SendAsync(turn.Prompt, turn.OnEvent, wait.Token);
if (await Task.WhenAny(send, stop) == stop && !send.IsCompleted)
{
    stopping = true;
    aborted = await TryAbortAsync();
    // Give the original send time to settle even if the abort RPC failed.
    wait.CancelAfter(TimeSpan.FromSeconds(5));
}

var final = await send;
turn.Finish(final);
```

Why not simply call `wait.Cancel()`? The cancellation token (`wait.Token`) passed to **SendAndWaitAsync** allows me to stop *waiting* for the answer. Stopping the wait does not guarantee that the runtime stopped *generating* the answer. This explains why I first call **TryAbortAsync** and then give the original send another five seconds to complete.

Note the `await send` **after** the `if` statement. If the answer is already available, I want to display the answer. If the runtime reports that the discussion was interrupted, which exception would you catch? `OperationCanceledException`?

Have a look at the [implementation of SendAndWaitAsync in version 2.0.15 of the SDK](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Session.cs#L533-L537). This explains the following `catch`:

```csharp
catch (InvalidOperationException) when (aborted)
{
    // SDK 2.0.15 reports an aborted SendAndWaitAsync this way.
    turn.Finish(null, "Stopped");
    SetStatus("Stopped. You can ask another question.");
}
```

In this case, **Finish** keeps the text already received and adds “Stopped” below the answer. If both the request to abort and the send fail, Athena asks me to restart the application instead of letting me send another question on the same session.

### How do I test this scenario?

I would hate to have to click on Stop at just the right time to reproduce the problem. In **ChatLifecycleTests.cs**, I replaced **CopilotRuntime** with a class implementing the same **IChatRuntime** interface. This way, the test decides when each of the two calls completes. Try the following command:

```bat
dotnet test Athena.slnx -c Release --no-build --filter FullyQualifiedName~StopWaitsForBoth
```

The test asks “Prepare me for tomorrow’s meetings”, types “What should I ask?” and tries to send this second question while the first one is still being processed. The test calls **Stop** twice and waits until **AbortAsync** has been called. Now comes the interesting part:

```csharp
runtime.Reply.SetException(new InvalidOperationException());
Assert.False(first.IsCompleted);
runtime.Aborted.SetResult();
await first;
Assert.Equal("Stopped", Assert.Single(chat.Turns).Notice);
Assert.True(chat.CanSend);
```

The first line completes the simulated send with an exception. However, the task returned by **ChatViewModel.SendAsync** is still not completed! The test has to let **AbortAsync** return before Athena enables Send again. Have a closer look at the **CanSend** property:

```csharp
public bool CanSend => _ready && !_closing && _stop is null && !string.IsNullOrWhiteSpace(Draft);
```

`_stop` is the object used to signal Stop. Clicking on Stop completes the corresponding task but **does not set `_stop` to null**. Only the `finally` block of **RunTurnAsync** does. Since the second question is still in **Draft**, I can now send the question. Here is the list of calls recorded by the test and checked before returning:

```text
start, auth, open, send, abort, send, dispose
```

One discussion, two questions and only one call to abort in spite of the two calls to **Stop**.

All 58 tests in the [associated solution](HelloAthena.zip) passed. Two tests went further than the signed-out UI: they created real sessions directly, with `auto` and with an explicit model ID. The separate desktop test used the real runtime too. No question was sent to a live model, so I haven’t verified streaming or interruption against the service.

<!-- Pending publication: Phase001-HelloAthena and docs/CopilotSDK.html#events. -->

### Next step…

Closing the discussion window and clicking on the owl brings back my text. Now select **Exit Athena**, restart the application and click on the owl. [Where did my discussion go?](/posts/2026-12-16_athena-002-where-did-my-discussion-go/) Did I lose the discussion or did I simply forget to ask the SDK for it?
