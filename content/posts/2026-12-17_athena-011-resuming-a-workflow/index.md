---
title: "Athena Part 11 - Is resuming a discussion enough to resume my workflow?"
date: 2026-12-17T00:55:00+01:00
description: "I exit Athena before approving an invitation. How do I get the same request back in another process? And what if the last step gets executed twice?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Microsoft Agent Framework", "Athena"]
draft: true
cover:
  image: "Restart.svg"
  alt: "The desktop test exits with a pending request. A second process restores the request, applies it and replays the last step. The simulated invitation count stays at one."
  relative: true
---

In the [previous post](/posts/2026-12-17_athena-010-measuring-the-cost-of-hosting-copilot/), I was able to retrieve a string saved in a Copilot session after restarting the process hosting the runtime.

Remember the [invitation I wanted to review before sending](/posts/2026-12-16_athena-004-who-authorized-this-invitation/)? Suppose I save the following string:

> Move the Launch check-in to 10:15.

When I get this string back, how do I know whether I still have to ask the user for approval? And, if the user already agreed, did I send the invitation?

I would hate to have to parse the text of a discussion to figure out where to restart my C# code!

### Let’s exit at the wrong time

Start Athena, click on the owl, open **Workflow…** and click on **Compare and propose**. Here is part of the information displayed at the bottom of the window for the fictional Work account:

```text
Work → sam@studio.example   ·   Launch check-in
Propose 2026-12-17 10:15–10:45 (fixture local time)   ·   W-17 / W-23 · conflict 09:45–10:00
```

The date used for this example is December 16, 2026. The meetings and mails are fictional. An invitation is simulated by adding an entry to a local list (the *outbox*). No mail is delivered. However, the 15 minutes allowed to review the proposal are **real** minutes. Don’t take too long to restart the application!

Instead of clicking on **Approve simulation** or **Reject**, close the dialog box and select **Exit Athena**. As explained in the [first post about the Windows Presentation Foundation application](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/), closing the discussion window would simply hide the window.

Start the same executable again with the same settings, click on the owl and open **Workflow…**. Here are the two status lines checked by the desktop test starting with an empty outbox, one in each process:

```text
Pending approval · simulated invitations: 0
Restored pending approval · simulated invitations: 0
```

How do I know that I didn’t simply prepare another invitation for the same meeting? The test kept a copy of the **whole** text displayed for review before exiting. After waiting for the first process to exit and starting a second one with the same test folder, the PowerShell script makes the following comparison:

```powershell
if ((Wait-Control 'Invitation').GetCurrentPattern([ValuePattern]::Pattern).Current.Value -cne $pending) {
    throw 'Restored request changed.'
}
```

In addition to the recipient and the times, the text contains three identifiers. Let’s have a closer look at where they come from.

### Who is waiting for my answer?

The list of steps to execute to prepare and review the invitation is called a *workflow*. I’m using [Microsoft.Agents.AI.Workflows 1.29.0](https://www.nuget.org/packages/Microsoft.Agents.AI.Workflows/1.29.0) to describe how to go from one step to the next.

The first step calls the same two C# functions as the [mail and calendar workers](/posts/2026-12-16_athena-005-do-i-need-several-agents/). **Compare and propose** actually runs the two workers first to get a briefing for comparison. The workflow then makes its **own** two reads. Neither implementation asks a language model which method to call.

The first step checks that the two meetings overlap and that the corresponding mails (`W-17` and `W-23`) are available. The sender of the second mail must be `sam@studio.example`. The second step proposes to start the Launch check-in at the time the original meeting was supposed to end (10:15) and keeps the original duration (30 minutes).

How do I insert a dialog box between the second step and the last one recording the decision? Here is the end of **InvitationWorkflow.Build**:

```csharp
var read = collect.BindAsExecutor("collect");
var prepare = propose.BindAsExecutor("propose");
var review = RequestPort.Create<Invitation, ReviewResponse>("review");
var commit = apply.BindAsExecutor("commit");
return new WorkflowBuilder(read).AddEdge(read, prepare).AddEdge(prepare, review)
    .AddEdge(review, commit).WithOutputFrom(commit).Build();
```

**BindAsExecutor** wraps a C# function into a step that the framework can execute. Each call to **AddEdge** tells the framework where to pass the result of a step. For example, the result of `collect` is passed to `propose`.

Notice that there is no reference to a window in this code. The third step is a *request port*. The framework makes an **Invitation** available to my application and waits for a **ReviewResponse**:

```csharp
internal sealed record ReviewResponse(Invitation Draft, bool Approved);
```

Does this mean that I have to keep a thread waiting until the user clicks on a button? Worse, how do I get this thread back after exiting the application?

### Where did I stop?

Before starting the workflow, Athena generates a unique identifier for the operation (the first identifier in the dialog box). The framework can save the state of the execution at different stages. Each saved state is called a *checkpoint*. Here is how I tell the framework to save the checkpoints in files in a directory specific to this operation:

```csharp
using var store = new FileSystemJsonCheckpointStore(_ledger.Checkpoints(operation));
var manager = CheckpointManager.CreateJson(store);
```

**InProcessExecution.RunAsync** returns when the workflow needs my answer. I check that the status is **PendingRequests** and retrieve the request from the event generated by the framework:

```csharp
var request = run.OutgoingEvents.OfType<RequestInfoEvent>().Single().Request;
```

I now have the two other identifiers: the identifier of the last checkpoint at this particular point in the execution and the identifier of the question waiting for an answer. Athena keeps both along with the proposal in a **ReviewTicket**:

```csharp
var ticket = new ReviewTicket(draft, checkpoint.CheckpointId, request.RequestId, draft.Revision,
    ReviewState.Pending, comparison);
```

The ticket and the outbox are saved by Athena in **invitations.json**. The framework’s files are in a separate **checkpoints** subfolder. If you started Athena without any parameter, look under `%LOCALAPPDATA%\Athena\Phase011-Workflows\Replay\Workflows`. The object returned by **RunAsync** is disposed. No thread to resuscitate :^)

### Why two calls to ResumeAsync?

Follow me in [InvitationWorkflow.ResumeAsync](Resume.cs.txt). When I reopen the dialog box, Athena builds the workflow again. This time, I don’t even pass the tools used to read the calendar and the mailbox to **Build**. If the first step gets executed again, the following line in `collect` will let me know:

```csharp
if (tools == null) throw new InvalidOperationException("A resume must not rerun collection.");
```

The first call to **ResumeAsync** asks the framework to restore the execution at the checkpoint saved in my ticket:

```csharp
await using var run = await InProcessExecution.ResumeAsync(graph, checkpoint, manager, token);
var (request, draft) = await PendingAsync(run, token);
if (draft != shown.Draft || request.RequestId != shown.Request)
    throw new InvalidDataException("The checkpoint does not match the reviewed invitation.");
if (approve == null) return "Restored";
```

Why compare the invitation in addition to the request identifier? One test modifies the account in **invitations.json** from Work to Home without changing the identifier. The invitation retrieved from the checkpoint still refers to Work. Since **Invitation** is a C# `record`, the comparison takes all the fields into account and the test gets the expected exception. Another test simply moves the checkpoint directory out of the way. The ticket is still there but the approval button is disabled.

Note the last line. The `approve` parameter is a nullable Boolean. Opening the window passes `null`. I got my question back but I didn’t answer the question!

Now click on **Approve simulation**. Athena restores the same checkpoint again, repeats the checks and this time `approve` is true. Here is the second call to **ResumeAsync**, on the restored **Run** instance:

```csharp
authorized = new(draft, approve.Value);
await run.ResumeAsync([request.CreateResponse(authorized)], token);
```

This call supplies the answer to the pending request and allows the last step to execute. Clicking on **Reject** would also supply an answer, with **Approved** set to false.

### What if I execute the last step twice?

When the framework calls my C# method for the last step, I check that the response is the one authorized in memory for this call:

```csharp
if (authorized == null || response != authorized) throw new UnauthorizedAccessException();
authorized = null;
token.ThrowIfCancellationRequested();
return _ledger.Commit(shown, response.Approved, replay);
```

The **Commit** method reads **invitations.json** again and checks that the ticket is still the one displayed. If the user agreed, the calendar revision must still match the proposal and the 15 minutes allowed to review the invitation must not have elapsed. Here is how the decision and the invitation are saved together:

```csharp
Save(new(shown with { State = outcome }, outcome == ReviewState.Applied
    ? [.. state.SimulatedOutbox, shown.Draft] : state.SimulatedOutbox));
```

Athena writes a temporary file, flushes the file and replaces **invitations.json**. This time, the simulated invitation survives exiting the application. Even if the process exits just after replacing the file, Athena can read the decision and the corresponding invitation without waiting for the framework to tell me that the last step succeeded.

Click on **Replay completed step**. I deliberately go back to the checkpoint where the workflow was waiting for my answer, not to the most recent checkpoint. Here is the result of the first approval followed by the replay:

```text
Applied · simulated invitations: 1
Already applied · simulated invitations: 1
```

The second execution really does get to **Commit**. In the replay case, the decision must already be **Applied** and the outbox must contain the exact same invitation, including the operation identifier. The code returns “Already applied” without adding anything. Starting a new operation for the same recipient and time would give me a different identifier.

Try **Compare and propose** again and click on **Simulate calendar change** before approving. The proposal is still at version 1 but Athena now has version 2 for the calendar. Here is the last line checked by the desktop test:

```text
Stale · simulated invitations: 1
```

The one invitation belongs to the **previous** operation. No invitation was added for the second one.

There is a good reason why I insist on the word *simulated*. Adding an entry to the file **is** the operation. Suppose I actually sent a mail and my process died before saving the result. How would I know whether to send the mail again? I would need help from the mail service to recognize a repeated request or to check the result of the first one.

### What did the Copilot SDK restore?

In this experiment, nothing! The workflow uses the real Microsoft Agent Framework but doesn’t use a Copilot session to keep track of the steps. [Resuming a discussion](/posts/2026-12-16_athena-002-where-did-my-discussion-go/) with the SDK allows me to retrieve the events kept for that session. A message containing “Approved” is neither a response to the pending framework request nor an entry in Athena’s outbox.

I also wanted to check the adapter allowing the framework to use a Copilot session. In a separate test, I created a real session with version 2.0.15 of the SDK while signed out. Here is what the test does with the session identifier and the [Microsoft.Agents.AI.Copilot preview](https://www.nuget.org/packages/Microsoft.Agents.AI.Copilot/1.29.0-preview.261207.1):

```csharp
var reference = await adapter.CreateSessionAsync(id);
var snapshot = await adapter.SerializeSessionAsync(reference, cancellationToken: Token);
var restored = await adapter.DeserializeSessionAsync(snapshot, cancellationToken: Token);
Assert.Equal(id, Assert.IsType<MicrosoftCopilotAgentSession>(restored).SessionId);
```

I got the same identifier back. The test didn’t sign in or ask a model to generate an answer.

Note: checking the version of the SDK in the NuGet lock file was not enough. The first build of the test project picked up version 1.0.116 of the native runtime via the preview adapter’s build files. After excluding these files from the package reference and rebuilding, the test checks the version reported by the running client:

```csharp
var status = await client.GetStatusAsync(Token);
Assert.Equal("1.0.128", status.Version);
Assert.Equal(4, status.ProtocolVersion);
```

You can download the [C# extracts for resuming the workflow and recording the decision](Resume.cs.txt). All 104 offline tests, five native checks and three desktop scripts passed. No invitation was sent.

<!-- Pending publication: Phase011-Workflows and docs/CopilotSDK.html#agent-framework. -->

### Next step…

I started this series with a very simple question: “Prepare me for tomorrow’s meetings.” After all these experiments, what do I really need to keep in the version of Athena I’m going to install on my machine?
