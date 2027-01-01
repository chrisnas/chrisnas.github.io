---
title: "Athena Part 10 - Measuring the cost of hosting Copilot in my .NET process"
date: 2026-12-17T00:35:00+01:00
description: "The working set of my .NET process went down from 153.34 to 109.75 MiB. Did I really save 43.59 MiB by starting another process?"
tags: ["C#", ".NET", "Microsoft Copilot SDK", "Athena", "performance", "diagnostics", "memory"]
draft: true
cover:
  image: "Startup.svg"
  alt: "Signed-out startup through the first ping. In-process took less time in the desktop run and more time in the native test. In-process ran first both times."
  relative: true
---

At the end of the [previous post](/posts/2026-12-17_athena-009-talking-to-my-wpf-application/), I was wondering how much CPU time and memory I had to pay for hosting the Copilot runtime in my .NET application.

Here is one of the results. The working set of my process (the memory pages currently in physical memory for this process) went down from 153.34 to 109.75 MiB when I asked the Copilot SDK to start the runtime in a separate process.

Did I really save 43.59 MiB just by changing one line of C# code?

It might be a good idea to have a look at the other process too :^)

### Which process am I measuring?

If you want to follow along in Athena, click on **Runtime lab…**, keep **SignedOut** selected, leave the key empty and click on **Compare both**. Even if you are using the [replay of a discussion](/posts/2026-12-16_athena-002-where-did-my-discussion-go/), the lab starts the actual Copilot runtime in both cases. No question is sent to a language model.

Have a look at the initialization of the **Runtime** property of **CopilotClientOptions** in LabOptions.cs:

```csharp
Runtime = Host == Hosting.InProcess
    ? RuntimeConnection.ForInProcess(baseDirectory: Home)
    : RuntimeConnection.ForSpawnedStdio(baseDirectory: Home),
```

Remember [the two pings in the console application](/posts/2026-12-16_athena-runtime-hosting/)? In the first case, the SDK loads a native library in the process creating the **CopilotClient**. In the second case, the SDK starts another process and communicates with it via its standard input and output (hence the *stdio* suffix). Both use JSON-RPC. The duration of an individual `ping` in that trace didn’t include starting the runtime. This time I want to include it and account for **both** processes.

Suppose I make the two calls one after the other in the process displaying my windows. How do I know how much memory is still used by the first experiment when I start the second one?

The trick is to start a new instance of Athena for each experiment. As in the [post about the MCP server](/posts/2026-12-16_athena-007-reading-mail-through-mcp/), the same executable is used with a different command line. Here is the beginning of **LabWorker.Launch**:

```csharp
var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Athena.exe"), "--runtime-worker")
```

I’ll call this second instance the *worker*. The worker creates the **CopilotClient** and does the measurements. In the stdio case, the Copilot runtime is a child of the worker. The process displaying the owl is not included in either measurement.

### How long does it take to start Copilot?

Before starting the stopwatch, I prepare the options, create the objects providing the fictional calendar and mail and register the two [C# methods used to retrieve the data](/posts/2026-12-16_athena-003-who-is-calling-my-csharp-methods/). Here is the beginning of the measurement in [RuntimeProbe.MeasureAsync](RuntimeProbe.cs.txt):

```csharp
var cpu = host.TotalProcessorTime;
var timer = Stopwatch.StartNew();
await using var client = new CopilotClient(config);
await client.StartAsync(token);
await client.PingAsync("ready", token);
var startup = timer.Elapsed.TotalMilliseconds;
```

I want to know when the runtime is able to answer a request. This explains the call to **PingAsync**. Note that the time taken to start the .NET worker is **not** included. On the other hand, the time taken by the SDK to start the child process is included in the stdio case.

Here are the results obtained when running the published desktop application on Windows x64 in Release mode (.NET 10.0.16, Microsoft.Copilot.SDK 2.0.15, Copilot runtime 1.0.128, protocol 4). I left the optional tracing disabled.

```text
InProcess      startup 660.21 ms
SpawnedStdio   startup 1830.72 ms
```

So, loading the library is faster than starting another process?

Here are the results of the `IndependentSignedOutProcessesRepeatAndRecover` test starting the workers from the test output directory:

```text
InProcess      startup 541.78 ms
SpawnedStdio   startup 400.67 ms
```

Oops! Did I change the order of the calls? No. In both cases, **InProcess** was executed first. What changed is which one took less time.

These are two individual observations, not averages. The directories are different and only one comparison was driven through the desktop application. I didn’t control which files were already in the Windows cache, which methods had to be compiled by the .NET just-in-time compiler or what else was running on the machine. I can’t tell you which of these factors explains the difference. To compare startup times, I would repeat the experiment from the same directory, alternate the order and keep the first run separate.

### What happened to the missing second?

Have a closer look at the rest of the trace for the in-process case in the desktop application:

```text
startup 660.21 ms · local passes 179.21 / 65.07 / 47.62 ms · total 2031.81 ms
```

Adding the four durations gives me 952.11 ms. Where did I spend the other 1079.70 ms?

Notice that I didn’t stop **timer** after the first ping. I still have to retrieve the version of the runtime, check that I’m not signed in and create a session (the object corresponding to a discussion). Only then do I use a second stopwatch, **work**, to measure the following code three times in the same session:

```csharp
work.Restart();
await client.PingAsync("begin", token);
await session.GetEventsAsync(token);
answer = await new DemoBriefing(tools).PrepareAsync(token);
await client.PingAsync("end", token);
work.Stop();
```

In addition to the two pings, I ask the SDK for the history of the session. **PrepareAsync** calls the mail and calendar functions locally and builds the briefing for December 17 using December 16, 2026 as the demo day. This is how I get the following line in the trace:

```text
C# tool entries 6 · 09:45 + W-23 markers: yes
```

Three calls to each of the two functions. Not six requests from Copilot! After stopping **work**, I check that the answer contains both the starting time of the Launch check-in and the identifier of Sam’s mail. These two strings are the markers mentioned in the trace. The checks and the formatting of the three durations are included in the total too. I don’t have a separate measurement for each of the intervening calls. Attributing the missing second to **CreateSessionAsync** alone would be a wild guess.

For comparison, here is the corresponding line for stdio in the same desktop run:

```text
startup 1830.72 ms · local passes 91.93 / 7.68 / 3.33 ms · total 3249.56 ms
```

Neither the last 3.33 ms nor the first 91.93 ms tells me how long a call across the process boundary takes. I’m also timing my own C# code.

### Where did my 43.59 MiB go?

Here is the code executed after the three passes:

```csharp
timer.Stop();
host.Refresh();
var hostCpu = host.TotalProcessorTime - cpu;
var hostBytes = host.WorkingSet64;
using var child = options.Host == Hosting.SpawnedStdio ? job.Runtime() : null;
```

In an [older post about CPU profiling](/posts/2020-12-08_build-your-own-net/), I needed the call stacks of the running threads. Here, I’m only interested in the CPU time consumed by all the threads of the worker. Subtracting the two values of [TotalProcessorTime](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.totalprocessortime?view=net-10.0) gives me the time spent executing in user mode and in the kernel during approximately the interval measured by **timer**.

What about the memory? I’m reading [WorkingSet64](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.workingset64?view=net-10.0) **only once**, after calling **Refresh**. I divide the number of bytes by 1024 x 1024 to get the working set (WS) in MiB. This is neither the maximum value reached during the experiment nor the amount of memory allocated by my managed code.

Here is the result for the first worker in the desktop run:

```text
host CPU Δ 1828.12 ms · WS 153.34 MiB
```

And for the second worker:

```text
host CPU Δ 2187.50 ms · WS 109.75 MiB
child copilot-runtime lifetime CPU 359.38 ms · WS 54.13 MiB
```

In the first case, the worker figures include the native library. In the second case, Windows accounts for the CPU time and memory of **copilot-runtime.exe** separately. Since the child was created after I started the stopwatch, I’m reading the CPU time accumulated since the creation of the child. The two processes are sampled one after the other, not at exactly the same time.

How do I know that I’m looking at the right process? I’m using a Windows *job object* to group the worker and its descendants. **WorkerJob.Runtime** asks Windows for the list of process identifiers in this job and checks the executable location. In the desktop run, **conhost.exe** was also in the job. Its CPU time and working set are not included in either line. If I can’t identify a single bundled runtime, the child measurements are reported as unknown.

Should I simply add 54.13 to 109.75 and compare the result with 153.34? A page of a DLL mapped into both processes can be counted in both working sets. Adding the two values as if all the pages were private would count this page twice. And even the 153.34 MiB includes the .NET runtime and my application. I didn’t measure a worker doing the same work without Copilot to subtract as a reference.

### More CPU time than elapsed time?

In the native test, the in-process worker used 1500.00 ms of CPU time for 1373.28 ms of elapsed time. No bug in **Stopwatch**! Two threads executing simultaneously on two cores during 100 ms can account for 200 ms of CPU time. The value returned by **TotalProcessorTime** is a duration, not a percentage.

Here are the corresponding figures for the stdio case in the same test:

```text
startup 400.67 ms · local passes 34.10 / 2.47 / 1.02 ms · total 917.56 ms
host CPU Δ 921.88 ms · WS 107.27 MiB
child copilot-runtime lifetime CPU 171.88 ms · WS 54.46 MiB
```

If I’m interested in the CPU time used by these two processes, I can add the two durations (921.88 + 171.88 = 1093.76 ms). This is still not the elapsed time and certainly not the CPU time spent in the Copilot runtime alone.

### What did I get back after restarting?

Once the measurements are over, I write a string identifying the experiment and the hosting mode in a document associated with the session. I read the string back before stopping the runtime. For **InProcess**, I call **ForceStopAsync** (I didn’t simulate a crash of a native library). For **SpawnedStdio**, the lab terminates the identified runtime child and waits for the process to exit.

A fresh worker opens the [same session](/posts/2026-12-16_athena-002-where-did-my-discussion-go/), reads the document, compares the string with the expected value and deletes the session. Both comparisons produced the following line for each hosting mode:

```text
Restart verified · marker recovered · session deleted
```

This tells me that I could retrieve the string. It doesn’t tell me what would happen to a question being processed at the time of a crash. There was no question in the first place! The lab recorded no model usage notifications. As in the [comparison of several agents](/posts/2026-12-16_athena-005-do-i-need-several-agents/), an absent count is not a measurement of zero. The time to get the first few words of an answer, the number of tokens and the cost of a model call are unknown.

You can download the [C# extracts used to measure the two processes](RuntimeProbe.cs.txt). The 98 offline tests, four native checks and both desktop checks passed. Neither startup comparison establishes a winner.

<!-- Pending publication: Phase010-Runtime and docs/CopilotSDK.html#transport. -->

### Next step…

Remember the [invitation I wanted to review before sending](/posts/2026-12-16_athena-004-who-authorized-this-invitation/)? Suppose I exit Athena while the application is waiting for my approval. Is reopening the discussion enough to resume the work where I left off?
