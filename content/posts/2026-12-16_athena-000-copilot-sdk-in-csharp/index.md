---
title: "Athena Part 0 - What does the Microsoft Copilot SDK do for my C# application?"
date: 2026-12-16T15:00:00.000Z
description: "How can Copilot tell me about my 9:30 meeting if I mention neither the time nor the subject in my question? Follow me into the C# code."
tags: ["C#", ".NET", "Microsoft Copilot SDK", "Athena"]
draft: true
cover:
  image: "MeetingBriefing.svg"
  alt: "The meeting returned by the C# function and the question passed to SendAndWaitAsync in Program.cs"
  relative: true
---

I would like to double-click on a small icon on my Windows desktop and ask:

> Prepare me for tomorrow’s meetings.

If the only information I get back is the list of meetings with their starting times, I might as well double-click on the Outlook icon! What I’m interested in is, for example, the mail sent by one of the attendees asking me to have a look at the latest version of a document before the meeting.

I would like to write this application (let’s call her Athena) in C#. I know how to call a method to get the list of meetings. I could also build a string with the result of the call, append my question and send the whole thing to Copilot.

But what if I send **only the question**? Who is going to call my C# method?

Let’s dig into the C# code of the Microsoft Copilot Software Development Kit (SDK) to figure this out. For this first post of the series, a console application will do (sorry, no icon yet).

### Where is my meeting?

If you want to follow along, create a .NET 10 console application in an empty folder and add the [Microsoft.Copilot.SDK NuGet package](https://www.nuget.org/packages/Microsoft.Copilot.SDK/2.0.15):

```text
dotnet new console --framework net10.0
dotnet add package Microsoft.Copilot.SDK --version 2.0.15
```

Replace the generated Program.cs with [this one](Program.cs). Open the file in Visual Studio and start at the **end** of the `RunAsync` method. The SDK calls a discussion with Copilot a *session*. Here is how I send my question to the session and wait for the answer:

```csharp
var reply = await session.SendAndWaitAsync(
    "Prepare me for tomorrow’s meetings. Use tomorrow_meetings. " +
    "If unavailable, say so instead of inventing a meeting.");
Console.WriteLine(reply?.Data.Content ?? "No final message.");
```

If **SendAndWaitAsync** returns a message, `reply.Data.Content` contains the text of the answer.

Note that I gave a hint to Copilot (`tomorrow_meetings`) but neither the time nor the subject of any meeting. Now look for “09:30” in Program.cs:

```csharp
var meetings = CopilotTool.DefineTool(
    () => new[] { new { Time = "09:30", Subject = "Orchid design review" } },
    toolOptions: new CopilotToolOptions { SkipPermission = false },
    factoryOptions: new AIFunctionFactoryOptions
    {
        Name = ToolName, Description = "Read tomorrow's fictional meetings."
    });
```

As you can see, my calendar implementation is pretty complicated :^)

The first parameter of **DefineTool** is a C# function taking no argument and returning an array of one element. As far as this function is concerned, every day I have the same design review at 9:30!

The SDK calls such a function a *tool*. The name (`ToolName` is a constant set to `"tomorrow_meetings"`) and the description tell the language model (the part of Copilot generating the answer) which function to ask for and what the function is supposed to return. The call to **DefineTool** does not execute the function.

### An empty Copilot?

Let’s go back to the beginning of `RunAsync`. The Copilot *runtime* takes care of sending the question to the model and asking my application to call a function if needed. I’m using a **CopilotClient** to load this native library directly in the process of my console application:

```csharp
var home = Path.Combine(Environment.GetFolderPath(
    Environment.SpecialFolder.LocalApplicationData), "Athena", "Guide");
Directory.CreateDirectory(home);
await using var client = new CopilotClient(new CopilotClientOptions
{
    Mode = CopilotClientMode.Empty,
    Runtime = RuntimeConnection.ForInProcess(baseDirectory: home)
});
await client.StartAsync();
```

I don’t need a tool to modify a source file to figure out which meetings I have tomorrow. With **Empty**, I have to explicitly list the tools I want to use. I also have to tell the runtime where to store the discussions (in this case under `%LOCALAPPDATA%\Athena\Guide`).

Note that loading the runtime in my process does not mean that the model is running on my machine. You need network access to download the package and the native runtime and to get an answer from Copilot. You also need an [account with access to Copilot](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/docs/auth/authenticate.md) and to the model.

How do I know if I’m signed in? Certainly not because the call to **StartAsync** succeeded! Since I specified my own folder, the runtime might not find my usual sign-in information. This explains the next few lines:

```csharp
if (!(await client.GetAuthStatusAsync()).IsAuthenticated)
{
    Console.Error.WriteLine("Sign in to Copilot for this runtime first.");
    return;
}
```

### Why do I need to specify my tool twice?

Here is how the discussion is created after the call to **DefineTool**:

```csharp
await using var session = await client.CreateSessionAsync(new CreateSessionOptions
{
    Model = "auto",
    Tools = new SessionToolOptions
    {
        Definitions = [meetings],
        AvailableTools = [$"custom:{ToolName}"]
    },
    Permissions = new SessionPermissionOptions { OnRequest = DecideAsync }
});
```

Instead of specifying the name of a given model, I let Copilot pick one (`"auto"`). The interesting part is the initialization of the two collections:

* **Definitions** associates the name `tomorrow_meetings` with the C# function to call.
* **AvailableTools** lists the tools made available for this discussion. The `custom:` prefix specifies that `tomorrow_meetings` is provided by my application.

Suppose you want to have a discussion without giving access to your calendar. Simply comment out the `AvailableTools` line?

Have a look at [ResolveToolFilterOptions in Client.cs](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L1065-L1080). In **Empty** mode, if `AvailableTools` is null, the SDK throws an `ArgumentException`. You need to explicitly pass an empty collection (`AvailableTools = []`). You can leave the definition of the function as is.

There is one more question to answer. When Copilot asks to call my function, do I agree? Remember the `SkipPermission = false` passed to **DefineTool**. I supplied the **DecideAsync** method for the SDK to call back with the permission request:

```csharp
if (invocation.ManagedSettingsEnabled || request.ManagedApprovalRequired is true)
    return Task.FromResult(PermissionDecision.UserNotAvailable());

return Task.FromResult(request is PermissionRequestCustomTool { ToolName: ToolName }
    ? PermissionDecision.ApproveOnce()
    : PermissionDecision.Reject("Only the demo calendar is available."));
```

Suppose my company requires somebody to approve the call. My console application does not even ask the user! If the organization manages the session settings or the request requires such an approval, **UserNotAvailable** denies the request.

Have a closer look at `{ ToolName: ToolName }`. The first `ToolName` is a property of the request. The second one is my constant. If the request is for a custom tool and the two names match, **ApproveOnce** gives the go ahead for this call only. **Reject** takes care of all other requests.

Note: the SDK class used to return this decision is still experimental in version 2.0.15. This explains the two `#pragma` directives around **DecideAsync** in Program.cs.

### Where would you set a breakpoint?

Just before sending the question, I ask the SDK to notify me when the execution of a tool starts:

```csharp
using var trace = session.On<ToolExecutionStartEvent>(e =>
    Console.WriteLine($"Requested: {e.Data.ToolName}"));
```

If the SDK reports `tomorrow_meetings`, here is what **my** `Console.WriteLine` will display:

```text
Requested: tomorrow_meetings
```

Does this line tell me that my function returned a meeting? No. Set a breakpoint on the `new[]` expression instead and start the application under the Visual Studio debugger. If the breakpoint is hit, you know that the SDK called your function.

If, like me, you are interested in figuring out who calls your code, take a look at [ExecuteToolAndRespondAsync in Session.cs](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Session.cs#L1525-L1656). Here is the line I was looking for:

```csharp
result = await tool.InvokeAsync(aiFunctionArgs, cancellationSource.Token);
```

The .NET part of the SDK calls the function I registered. A few lines below, the SDK converts the result of the call and sends the result back to the runtime along with the identifier of the request. The runtime can now give the model the time and the subject of the meeting to prepare the answer. I don’t have to call **SendAndWaitAsync** a second time.

Try changing “09:30” to “14:00” and run the application again without changing a single character in the question. Compare the time returned by the function with the time in the answer. Now repeat the experiment with `AvailableTools = []`. The breakpoint should no longer be hit. There is quite a difference between “I don’t have any meetings tomorrow” and “I could not access my calendar”…

I compiled [the complete example](Program.cs) with .NET 10 and version 2.0.15 of the SDK. I haven’t run the example against the live Copilot service. The model decides whether to ask for the function and how to word the answer.

<!-- Pending publication: link to docs/CopilotSDK.html#empty-desktop once the guide is public. -->

### Where does Copilot get its intelligence?

There is one more distinction worth making before building the desktop application. **Athena and the Copilot runtime can run on my Windows machine without the language model running there.** The runtime is the agent loop: it receives the prompt, decides whether to call a tool, processes the result and produces the answer. In the default configuration, inference is provided by GitHub Copilot over the network.

The SDK also supports *bring your own key* (BYOK). I can keep the same Copilot runtime and session API while routing inference to an OpenAI-compatible endpoint, Anthropic, Ollama or Microsoft Foundry Local. In that case the provider may be remote (and billed by that provider) or local (for example, an Ollama server on my PC). The runtime location and the model location are two independent choices.

This is not a new `ILLMProvider` abstraction in Athena. Version 2.0.15 of the SDK already exposes named inference providers at session creation. There are a few important differences: `Model = "auto"` belongs to the Copilot model-selection path; BYOK needs an explicit model ID. BYOK also disables Copilot model inference for that session with `GitHub.Capi.Enabled = false`. GitHub identity and model inference are separate concerns.

I’ll keep this first program focused on tool calling. The provider experiment, including the C# configuration and the local-versus-remote choices, has its own [interlude: Which LLM should Athena talk to?](/posts/2026-12-27_athena-llm-providers/).

### Next step…

I still don’t have my icon! In the next post, let’s build a Windows desktop application with Windows Presentation Foundation (WPF). How do I start displaying the answer as Copilot generates the text and, more important, how do I stop Copilot if I’m no longer interested in the answer?
