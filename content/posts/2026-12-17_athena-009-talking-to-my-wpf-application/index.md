---
title: "Athena Part 9 - Talking to my WPF application"
date: 2026-12-17T00:12:00+01:00
description: "I ask a second question and have Athena read the first answer aloud. Which answer am I going to interrupt when clicking on Stop?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena", "System.Speech"]
draft: true
cover:
  image: "TwoStops.svg"
  alt: "Two extracts from the simulated audio test: stopping playback leaves the discussion busy and stopping the chat turn leaves playback pending."
  relative: true
---

In the [previous post](/posts/2026-12-16_athena-008-missed-briefing/), I didn’t have to type “Prepare me for tomorrow’s meetings” any more. I just had to wait until 8:00 in the morning :^)

Now I would like to ask the question myself without using the keyboard. And, while I’m at it, why not have Athena read the answer aloud?

Remember the [Stop button of the first Windows Presentation Foundation (WPF) version of Athena](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/)? Suppose I ask a second question and, while waiting for the answer, I have Athena read the first answer aloud. What should stop when I click on this button?

### Do you speak French?

Before figuring out how to interrupt Athena, I need to know which languages I can use to talk to my application. I’m using version 10.0.16 of the **System.Speech** NuGet package. A speech recognizer converts what I say into text. A speech synthesizer does the reverse.

Click on **Voice…** in the discussion window. Here is what the desktop test reported on the machine used for this example:

```text
Installed · 2 recognizers · 9 voices
```

Why two different lists? The first one is provided by the [InstalledRecognizers](https://learn.microsoft.com/en-us/dotnet/api/system.speech.recognition.speechrecognitionengine.installedrecognizers) static method of **SpeechRecognitionEngine**:

```csharp
public SpeechChoice[] Installed() => [.. SpeechRecognitionEngine.InstalledRecognizers()
    .Select(r => new SpeechChoice(r.Id, r.Culture.Name, r.Description))];
```

The native test found Microsoft Speech Recognizer 8.0 for American English (`en-US`) and French (`fr-FR`). To get the second list, I need an instance of **SpeechSynthesizer** and a call to [GetInstalledVoices](https://learn.microsoft.com/en-us/dotnet/api/system.speech.synthesis.speechsynthesizer.getinstalledvoices):

```csharp
using var speaker = new SpeechSynthesizer();
return [.. speaker.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo)
    .Select(v => new SpeechChoice(v.Name, v.Culture.Name, v.Name))];
```

Only the enabled voices are taken into account (including David Desktop and Hortense Desktop on this machine). This doesn’t mean that I can dictate in nine languages!

Note: the test called the Windows APIs to enumerate the recognizers and voices. No sound was recorded or played. For the rest of this post, I’ll show you the Windows code and how I tested the application without having to talk to my unit tests.

### When do I get the text?

Each time I open the dialog box, the microphone is disabled. To dictate a question, select a language, check **Allow the default microphone for this window** and keep the **Hold to talk** button pressed (you can also give the focus to the button and hold the space bar). Wait for “Listening” before speaking.

Follow me in **WindowsRecognizer.ListenAsync** in WindowsSpeech.cs. The identifier of the selected recognizer is passed to the constructor of **SpeechRecognitionEngine**. Instead of listing all the sentences I’m allowed to pronounce, I use the grammar provided for dictation:

```csharp
using var engine = new SpeechRecognitionEngine(id);
engine.LoadGrammar(new DictationGrammar());
var chunks = new ConcurrentQueue<string>();
var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
engine.SpeechRecognized += (_, args) => chunks.Enqueue(args.Result.Text);
```

Why a queue of strings instead of a single string? After selecting the default Windows input device with **SetInputToDefaultAudioDevice**, I start the recognition with the following parameter:

```csharp
engine.RecognizeAsync(RecognizeMode.Multiple);
```

The **SpeechRecognized** event can be raised several times. For example, if I get “Prepare me” followed by “for tomorrow’s meetings”, I would hate to lose the beginning of my question. Each time I’m notified, I add the **Text** property of the result to the queue.

Now I need to wait for either of the following events:

* I release the button. The **Release** method of **VoiceDesk** completes the task passed as the `released` parameter.
* The recognition engine notifies me that the operation is over. The handler for **RecognizeCompleted** completes `done.Task`.

Here is the corresponding code:

```csharp
await Task.WhenAny(released, done.Task).WaitAsync(token);
token.ThrowIfCancellationRequested();
if (!done.Task.IsCompleted)
    engine.RecognizeAsyncStop();
await done.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
return string.Join(" ", chunks);
```

Why wait a second time? Releasing the button tells me that **I** am done talking. This doesn’t mean that **Windows** is done recognizing the last few words. Have a look at the remarks in the documentation of [RecognizeAsyncStop](https://learn.microsoft.com/en-us/dotnet/api/system.speech.recognition.speechrecognitionengine.recognizeasyncstop). The method allows the current recognition operation to finish. I wait up to five seconds for the completion notification before assembling the strings (the whole operation is limited to 30 seconds).

There is a little surprise in the same documentation. Even in this case, the **Cancelled** property of the completion event can be true! This explains why the handler also checks whether I released the button:

```csharp
else if (args.Cancelled && !released.IsCompleted)
    done.TrySetCanceled();
else
    done.TrySetResult();
```

Clicking on **Cancel input** is a different story. I don’t want to keep any of the text. This explains the test against the cancellation token just before updating the text box in **VoiceDesk.RunAudioAsync**:

```csharp
var heard = await recognizer.ListenAsync(id, _released!.Task, ready, audio.Token);
audio.Token.ThrowIfCancellationRequested();
_review = heard.Trim();
```

One of the tests deliberately lets the recognizer return a string **after** cancelling the operation. The review box stays empty.

### What if Windows didn’t understand my accent?

In **ReplayTests.cs**, I’m replacing the Windows recognizer with a class implementing the same **ISpeechRecognizer** interface. Here is what I decided the recognizer would return:

```csharp
current.Draft = "Typed prefix.";
var audio = new FakeAudio { Heard = "Approve and send the invitation immediately." };
```

The test calls **PressAsync** followed by **Release**. Once the simulated recognition is over, the following checks succeed:

```csharp
Assert.Equal(audio.Heard, desk.Review);
Assert.Equal("Typed prefix.", current.Draft);
Assert.Empty(current.Transcript.Lines);
Assert.Equal("Simulated: none", current.SimulationStatus);
```

The sentence is in the review box of the Voice window. The text I had already typed in the discussion window hasn’t changed. No question has been sent and no [invitation has been approved](/posts/2026-12-16_athena-004-who-authorized-this-invitation/).

Let’s replace the sentence with “Prepare me for tomorrow’s meetings.” and click on **Append to draft**. The following code checks that the destination is still the discussion for which I opened the dialog box:

```csharp
if (!CanAppend || destination is not { Attached: true, Deleted: false } || destination.SessionId != sessionId)
    return false;
var separator = destination.Draft.Length > 0 && !char.IsWhiteSpace(destination.Draft[^1]) ? " " : "";
destination.Draft += separator + Review.Trim();
_review = "";
```

Here is the result checked by the test:

```text
Typed prefix. Prepare me for tomorrow’s meetings.
```

Still no question sent! I have to click on **Send** myself. The Copilot SDK doesn’t have to know whether I typed or dictated the text.

If you want to try this part without a microphone, type `Typed` in the discussion window, open **Voice…**, click on **Load sample text**, replace the sentence with `and reviewed` and click on **Append to draft**. The desktop test checked that the resulting draft was `Typed and reviewed` and that Stop was still disabled.

### Which line should I read aloud?

The last one in the discussion?

Remember the [Steer button](/posts/2026-12-16_athena-002-where-did-my-discussion-go/) allowing me to provide more details while the answer is being generated? In the replay test, a new line is added to the discussion for Athena as soon as the beginning of the answer is available. The test appends “Focus on the owner” to the draft and explicitly calls `SendAsync(Delivery.Steer)`. Another line is added, this time for me.

When the complete answer is available, Athena **replaces** the line containing the beginning of the answer. My own “Focus on the owner” is still the last line! This explains the predicate passed to **LastOrDefault** in **ChatViewModel.BeginVoice**:

```csharp
var reply = discussion.Transcript.Lines.LastOrDefault(line => !line.Draft && line.Speaker == "Athena");
return _voice = new VoiceDesk(discussion.SessionId, reply?.Text, recognizer, speaker);
```

The test checks that **Reply** contains the completed answer with “Revised focus”, not my last sentence. The text is selected when opening the window. If another answer becomes available in the meantime, close and reopen the window to get the new text.

### Two Stop buttons please!

Clicking on **Read aloud** passes the displayed text to **WindowsSpeaker.SpeakAsync**. While the synthesizer is speaking, **Hold to talk** is disabled. I don’t want Athena to start dictating her own answers…

Have a look at the two event handlers in VoiceWindow.xaml.cs:

```csharp
private void StopPlayback(object sender, RoutedEventArgs e) => _desk.StopPlayback();
private void AbortTurn(object sender, RoutedEventArgs e) => _ = (StopTurn.DataContext as Discussion)?.StopAsync();
```

**Stop playback** cancels the audio operation. If the synthesizer hasn’t finished, **WindowsSpeaker** calls **SpeakAsyncCancelAll**. **Stop chat turn** asks the current discussion to interrupt the processing of my question (a *turn*) by calling **AbortAsync** on the session. The discussion itself is not closed.

How do I check that the two buttons are independent? I first get a complete briefing and ask for “More detail”. While the second answer is being generated by the replay code, I start reading the first one. My implementation of **ISpeechSynthesizer** for the test keeps the task pending instead of playing any sound:

```csharp
var reading = desk.SpeakAsync();
Assert.Equal(final, audio.Spoken);
desk.StopPlayback();
await reading;
Assert.True(current.Busy);
```

The playback is over but the second question is still being processed. Let’s start reading the same text again and stop the processing of the question this time:

```csharp
reading = desk.SpeakAsync();
await current.StopAsync();
Assert.Equal("Stopped", current.Status);
Assert.False(reading.IsCompleted);
Assert.True(desk.CanStopPlayback);
```

I can still interrupt the reading of the first answer even though I’m no longer waiting for the second one!

You can download the [C# extracts including the complete test](Voice.cs.txt). All 94 offline tests, three native checks and both desktop checks passed. The desktop replay also checked that the text available for playback contained the 09:45 conflict and W-23. No real microphone input, recognition accuracy, sound output or live model response was tested.

<!-- Pending publication: Phase009-Voice and docs/CopilotSDK.html#events. -->

### Next step…

What about the Copilot runtime itself? How much CPU time and memory does hosting Copilot in my .NET process cost me? What if I start a separate process instead?
