---
title: "Athena interlude 1 — Where is the Copilot runtime running?"
date: 2026-12-16T15:30:00.000Z
description: "I found copilot_runtime.dll in my .NET process. Why is my C# application still making remote procedure calls? Follow a ping all the way to the native runtime and back."
tags: ["C#", ".NET", "Microsoft Copilot SDK", "Windows", "interop", "Athena"]
draft: true
cover:
  image: "RuntimeHosting.svg"
  alt: "On Windows, AthenaConsole loaded copilot_runtime.dll in PID 67288. On the second run PID 18288 communicated with child PID 29488 via standard input and output."
  relative: true
---

In [Part 0](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/), I told you that I was loading the Copilot runtime in the process of my C# console application. So, what is `copilot-runtime.exe` doing in my output directory?

I could have a look at the list of processes. But if I don’t find `copilot-runtime.exe`, how do I know that it didn’t simply exit before I had a chance to look for it?

Let’s make sure that the runtime is still there. I’m going to ask it a question it can answer without the help of a Large Language Model (LLM): **which version are you?**

### Can I try this without signing in?

Download [AthenaRuntime.zip](AthenaRuntime.zip) or [browse the source](https://github.com/chrisnas/Copilot/tree/3b4b1a109bf4b2eb891ddf0af50360709dc28aaf/Phase000a-RuntimeHosting). This is a complete console application. You don’t need the first download or a WPF application. From an x64 Visual Studio Developer PowerShell in the directory containing `Athena.slnx`, use .NET SDK 10.0.403:

```powershell
dotnet restore Athena.slnx --locked-mode
dotnet build Athena.slnx -c Release --no-restore
dotnet test Athena.slnx -c Release --no-build

$bin = '.\AthenaConsole\bin\Release\net10.0'
$app = "$bin\AthenaConsole.exe"
& $app --runtime in-process --log-rpc --probe
```

The first build needs network access. The `--probe` switch tells Athena to use a temporary directory and set `UseLoggedInUser` to `false`. Here is what I got on Windows x64:

```text
+     85.7 ms  AthenaConsole PID: 67288
+    131.3 ms  SDK: 2.0.15.0
+   1520.8 ms  [rpc #1] connect 869.0 ms Succeeded
+   1560.7 ms  [rpc #2] ping 26.2 ms Succeeded
+   1589.5 ms  [rpc #3] status.get 25.6 ms Succeeded
+   1591.1 ms  Runtime: Ready (in-process)
+   1591.4 ms  Runtime version: 1.0.128 / protocol 4
+   1592.9 ms  Host error reporting: enabled
+   1607.0 ms  [rpc #4] auth.getStatus 9.8 ms Succeeded
+   1608.4 ms  GitHub: Signed out
+   1608.5 ms  No session or inference. Press Enter to dispose the client.
```

Don’t press Enter yet!

Notice the last two lines before the invitation to press Enter. How come the authentication call **succeeded** if I’m signed out? I didn’t ask the runtime to sign me in. I asked it whether I was signed in. It had no problem answering “no” :^)

The first version number comes from `typeof(CopilotClient).Assembly.GetName().Version`. The second one comes from `GetStatusAsync`. The managed SDK, the native runtime and the protocol they use to communicate have three different version numbers.

### What did I install?

Open [Process Explorer](https://learn.microsoft.com/sysinternals/downloads/process-explorer), select `AthenaConsole.exe` using the process identifier (PID) printed on the first line and press **Ctrl+D** to display the DLLs in the lower pane. Look for `copilot_runtime.dll`. Don’t confuse it with `Microsoft.Copilot.SDK.dll`.

<!-- ProcessExplorer-InProcess.png: AthenaConsole PID and copilot_runtime.dll in the lower pane. -->

On my machine, PID 67288 had loaded `copilot_runtime.dll` and had **no** `copilot-runtime.exe` child. Press Enter and look in the build output:

```powershell
$native = "$bin\runtimes\win-x64\native"
Get-Item "$native\copilot_runtime.dll", "$native\copilot-runtime.exe", "$native\runtime.node" |
    Select-Object Name, Length
```

I understand why I have a `Microsoft.Copilot.SDK.dll` assembly. I added a reference to the [NuGet package](https://www.nuget.org/packages/Microsoft.Copilot.SDK/2.0.15). But where did the three **native** files come from? And why do two of them have the same size?

```powershell
(Get-FileHash "$native\copilot_runtime.dll").Hash -eq
    (Get-FileHash "$native\runtime.node").Hash
```

The result for this build is `True`. To figure out why, open the `build` directory of the package under `%USERPROFILE%\.nuget\packages\microsoft.copilot.sdk\2.0.15`. `Microsoft.Copilot.SDK.props` sets `CopilotCliVersion` to `1.0.128`. Here is my second version number!

The [MSBuild targets](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/build/Microsoft.Copilot.SDK.targets#L105-L195) select the archive for the target platform (`win32-x64` in my case), download it during the build and check it against the release checksum. Now look for `_CopilotRuntimeNodePath` in [the copy target](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/build/Microsoft.Copilot.SDK.targets#L199-L260). The build keeps `runtime.node` next to the executable and also copies the same binary under a name more familiar to a Windows developer: `copilot_runtime.dll`. Don’t delete one of them to save space just yet.

### What if I start the executable instead?

In the same PowerShell window, run:

```powershell
& $app --runtime out-of-process --log-rpc --probe
```

Here are the corresponding lines from my second run:

```text
+     77.8 ms  AthenaConsole PID: 18288
+    121.2 ms  SDK: 2.0.15.0
+   1546.8 ms  [rpc #1] connect 824.3 ms Succeeded
+   1598.5 ms  [rpc #2] ping 40.4 ms Succeeded
+   1645.1 ms  [rpc #3] status.get 33.2 ms Succeeded
+   1647.0 ms  Runtime: Ready (out-of-process (stdio))
+   1647.4 ms  Runtime version: 1.0.128 / protocol 4
+   1650.4 ms  Host error reporting: enabled
+   1675.7 ms  [rpc #4] auth.getStatus 12.2 ms Succeeded
+   1680.5 ms  GitHub: Signed out
+   1680.6 ms  No session or inference. Press Enter to dispose the client.
```

<!-- ProcessExplorer-OutOfProcess.png: parent, child and runtime.node in the child. -->

This time I couldn’t find `copilot_runtime.dll` in PID 18288. However, this process had a `copilot-runtime.exe` child (PID 29488). Guess which module I found in **its** lower pane? `runtime.node`.

Here is how to check the parent/child relationship in a **second** PowerShell window. Enter your PID, not mine:

```powershell
$athenaId = [int](Read-Host 'AthenaConsole PID')
(Get-Process -Id $athenaId).Modules | Where-Object ModuleName -eq 'copilot_runtime.dll'
$child = Get-CimInstance Win32_Process -Filter "ParentProcessId=$athenaId AND Name='copilot-runtime.exe'"
if ($child) {
    $child | Select-Object Name, ProcessId, ParentProcessId
    (Get-Process -Id $child.ProcessId).Modules | Where-Object ModuleName -eq 'runtime.node'
}
```

Go back to the window running Athena and press Enter. `ProbeAsync` exits its `await using` scope. The SDK disposes the client and shuts down the runtime it started. In the second run I also checked that the child exited. Neither run created a discussion or sent a message to a model.

### How does the SDK know which one to start?

Have a look at `RuntimeHost.CreateClientOptions` in the solution. The value of `experiment.InProcess` comes from the command line and defaults to `true`:

```csharp
RuntimeConnection runtime = experiment.InProcess
    ? RuntimeConnection.ForInProcess(baseDirectory: home)
    : RuntimeConnection.ForSpawnedStdio(baseDirectory: home);
```

<!-- ILSpy-RuntimeConnection.png: factories and derived connection types. -->

Open `Microsoft.Copilot.SDK.dll` from `$bin` in [ILSpy](https://github.com/icsharpcode/ILSpy). Expand [RuntimeConnection](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Types.cs#L199-L355) and look at the return types of these two static methods. `InProcessRuntimeConnection` and `SpawnedStdioRuntimeConnection` both describe a runtime owned by the client. The second one derives from `ChildProcessRuntimeConnection`. At this point, **neither method has started anything**.

You’ll find two other interesting methods. `ForSpawnedTcp` starts with the same ownership arrangement but uses a TCP connection to the child. `ForTcp` describes a connection to a server somebody else has already started. Disposing my client doesn’t make me the owner of that server. I don’t need either TCP option for this experiment.

<!-- ILSpy-CopilotClientOptions.png: Runtime, Mode, GitHub and Observability. -->

Double-click on the type of `CopilotClientOptions.Runtime`. This is where I pass the object I just created. Athena uses the connection type to print the description after “Runtime: Ready”. It hasn’t enumerated a single process! That’s why I wanted to check the modules myself.

### Follow the call to StartAsync

Start with [Client.cs in version 2.0.15](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L352-L465). If you have the SDK repository on your machine, look at the `v2.0.15` tag rather than assuming that the line numbers in `main` still match. Follow the connection test to these two paths:

* **In-process:** find the native library, call `FfiRuntimeHost.Create` and wait for `ffiHost.StartAsync`. FFI stands for *Foreign Function Interface*. We’re about to cross the boundary between managed and native code, not a process boundary.
* **Out-of-process:** step into [StartCliServerAsync](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L3057-L3206). Look for `ProcessStartInfo`, the redirection of the standard streams and the call to start the process. Here is my child!

Both branches call **ConnectToServerAsync**. Wait a minute. Which server am I connecting to in the first case?

### Why do I need a Remote Procedure Call in my own process?

In [ConnectToServerAsync](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L3515-L3575), skip the first branch for a moment and look at the two assignments for *stdio*:

```csharp
inputStream = cliProcess.StandardOutput.BaseStream;
outputStream = cliProcess.StandardInput.BaseStream;
```

No, I didn’t mix up `Input` and `Output`. I write to the child’s standard **input** and read what it writes to its standard **output**. The SDK uses these two pipes to exchange messages with the runtime. They are not the console in which you typed your question.

Now go back to the first branch:

```csharp
inputStream = ffiHost.ReceiveStream;
outputStream = ffiHost.SendStream;
```

And a few lines further down, in **both** cases:

```csharp
rpc = new JsonRpc(
    outputStream,
    inputStream,
    SerializerOptionsForMessageFormatter,
    _logger);
```

We have changed the implementation of two `Stream` objects! The rest of the managed code still uses JSON-RPC (Remote Procedure Call). The [message format](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/JsonRpc.cs#L20-L35) might look familiar if you’ve worked with the Language Server Protocol: `Content-Length: N\r\n\r\n` followed by **N bytes** of JSON. Not N C# characters.

### Where did the bytes go?

In `RuntimeHost.StartAsync`, I call `client.PingAsync("readiness", deadline.Token)`. Follow [PingAsync](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L2115-L2152) and you’ll find the string `"ping"`. A little further down, the strings `"status.get"` and `"auth.getStatus"` should also ring a bell.

But if you open a Developer PowerShell with the Visual C++ tools installed and ask `dumpbin` for the exports of the DLL, where is `ping`?

```powershell
dumpbin /nologo /exports "$native\copilot_runtime.dll" |
    Select-String 'copilot_runtime_(host|connection)_'
```

I found `copilot_runtime_host_start`, `copilot_runtime_connection_open`, `copilot_runtime_connection_write`, `copilot_runtime_connection_close` and `copilot_runtime_host_shutdown`, among others. There is no entry point per question I can ask the runtime. The method name is **inside the message**.

<!-- ILSpy-FfiRuntimeHost.png: stream properties and native entry points in the internal class. -->

In ILSpy, make sure internal types are visible and search for `FfiRuntimeHost`. I prefer the [original source](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/FfiRuntimeHost.cs#L424-L535) for this part because I can see the `[LibraryImport]` declarations before the .NET source generator does its work. Look for `NativeLibrary.SetDllImportResolver` and `NativeLibrary.Load` to see how the SDK resolves the library name to the selected file.

On the way **out**, the SDK’s `CallbackSendStream` passes a frame to `SendFrame`. Follow the call to [NativeConnectionWrite](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/FfiRuntimeHost.cs#L247-L262) to find `copilot_runtime_connection_write`.

On the way **back**, how does native code know which managed object should receive the answer? Look at [NativeOpenConnection](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/FfiRuntimeHost.cs#L460-L474). Here are the three expressions I was looking for:

```csharp
_selfHandle = GCHandle.Alloc(this);
// First three arguments of ConnectionOpen:
// serverId, &OnOutboundStatic, GCHandle.ToIntPtr(_selfHandle)
```

The SDK passes the address of a static method and an opaque value identifying the instance. `GCHandle.Alloc(this)` keeps the object alive. It **doesn’t pin it**. If the garbage collector moves the object, the native code still has a handle, not a stale address of a managed object.

The callback is marked `[UnmanagedCallersOnly]`. Look at the end of [OnOutboundStatic](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/FfiRuntimeHost.cs#L496-L507):

```csharp
if (GCHandle.FromIntPtr(userData).Target is FfiRuntimeHost self)
{
    self.FeedInbound(bytesPtr, bytesLen);
}
```

Outbound or inbound? The answer is going **out** of the native runtime and coming **into** the managed SDK. [FeedInbound](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/FfiRuntimeHost.cs#L283-L313) copies the bytes with `Marshal.Copy` and passes an `ArraySegment<byte>` to the receive stream. Look inside [CallbackReceiveStream](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/FfiRuntimeHost.cs#L774-L863) and you’ll find a `Channel<ArraySegment<byte>>`. The JSON-RPC reader can consume the bytes after the native callback returns.

So much for my assumption that running in the same process would get rid of serialization and copying!

### Who printed the four RPC lines?

I didn’t have to intercept a pipe or modify the SDK. Go back to `CopilotClientOptions` in ILSpy and double-click on the type of the `Observability` property. Here are the three public properties of [ClientObservabilityOptions](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Types.cs#L5599-L5621), without the attributes:

<!-- ILSpy-ClientObservabilityOptions.png: show LogLevel, Logger and Telemetry with their types. -->

```csharp
public CopilotLogLevel? LogLevel { get; set; }
public ILogger? Logger { get; set; }
public TelemetryConfig? Telemetry { get; set; }
```

Which property would you set to get rid of my four `[rpc #…]` lines? I would have tried `LogLevel` first. Have a look at `RuntimeHost.CreateClientOptions` in the download:

```csharp
Observability = new ClientObservabilityOptions
{
    Logger = experiment.LogRpc ? new RpcLogger(trace) : null
}
```

I only set **`Logger`**. Follow [the constructor of CopilotClient](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L282-L286). If I omit `--log-rpc`, the SDK uses `NullLogger.Instance`. Otherwise, it passes my `RpcLogger` to the `JsonRpc` constructor we saw earlier. Remember the last parameter, `_logger`?

Set a breakpoint in `RpcLogger.IsEnabled`. Its parameter is a `Microsoft.Extensions.Logging.LogLevel`. In [JsonRpc.cs](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/JsonRpc.cs#L215-L230), the **managed SDK** uses `Debug` for a successful or cancelled request and `Warning` for a failed one. That’s why I accept these two levels. If I accepted only `Warning`, I’d miss all four successful calls, including the one telling me I wasn’t signed in!

Look at [LogInvokeTiming](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/JsonRpc.cs#L325-L346). In this version of the SDK, I can retrieve `Method`, `RequestId`, `Elapsed` and `Status` from the structured log state. My `RpcLogger` ignores unrelated messages, arguments, responses and exception text. These field names are implementation details, not an API I would rely on across versions without a test.

Take another look at this line:

```text
+   1560.7 ms  [rpc #2] ping 26.2 ms Succeeded
```

The first number comes from the `Stopwatch` shared by the RPC and harness traces. The second is the duration reported by the SDK for request #2. The line appears when the request **finishes**, not when it starts. And request #1? [The SDK negotiates the protocol](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L2918-L2977) during `StartAsync`. I never explicitly called `connect`.

These four lines don’t show every message going in both directions. In particular, don’t expect my logger to describe the content of an incoming event or an HTTP request to an inference provider.

#### What if I turn logging off?

Double-click on [CopilotLogLevel](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Types.cs#L147-L174) in ILSpy. This isn’t the `LogLevel` enumeration passed to `IsEnabled`. It’s a **readonly struct** with a string `Value`. Add the following line just before `Logger = …` in the initializer above:

```csharp
LogLevel = CopilotLogLevel.None,
```

Rebuild and run the same probe twice. Press Enter after each run:

```powershell
dotnet build Athena.slnx -c Release --no-restore
& $app --runtime in-process --probe --log-rpc
& $app --runtime in-process --probe
```

The first run still printed all four startup RPCs. Only the second one made them disappear. And in both cases I could still read the runtime version: **Athena** prints it explicitly after `GetStatusAsync` returns.

Did you count **five** RPCs? I did too, once I pressed Enter! Here is the last line of my first run:

```text
+   1228.8 ms  [rpc #5] runtime.shutdown 3.4 ms Succeeded
```

That’s the [shutdown request](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Generated/Rpc.cs#L93695-L93698) sent when disposing the client. I repeated the experiment with `--runtime out-of-process` and got the same four calls before Enter and the fifth one afterwards. In that case, [the SDK still has to close the child’s standard input and wait for it to exit](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L809-L815). The duration of the RPC isn’t the time it takes to shut down the process.

So where did `None` go? Search for `--log-level` in `Client.cs`. The SDK passes the string `"none"` as a startup argument to the **native runtime**, both [when starting the child](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L3093-L3096) and [when loading the DLL](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L3312-L3319). Leave the property unset to keep the runtime’s default. Neither choice sets the filter in my C# logger.

#### What does OpenTelemetry tell me that my logger doesn’t?

Suppose I want to correlate operations **inside the runtime** instead of printing one line per completed RPC. `Telemetry` lets me enable the runtime’s [OpenTelemetry instrumentation](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Types.cs#L617-L666). A *span* describes an operation, including when it started and how long it took. Related spans can be grouped into a trace.

For example, here is the configuration I use later in Athena’s runtime lab when I select file export:

```csharp
Telemetry = new TelemetryConfig
{
    ExporterType = "file", FilePath = Path.Combine(Home, "otel.jsonl"),
    SourceName = "athena.runtime", CaptureContent = false
}
```

`Home` is the lab’s working directory. I don’t need a collector to inspect a local file. Alternatively, `OtlpEndpoint` specifies where to send the data using the OpenTelemetry Protocol (OTLP). I’ve explicitly asked not to capture message content. I’d still inspect the metadata before sharing a trace.

One more detail worth looking at in [ApplyTelemetryEnvironment](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L3003-L3025): even an empty `new TelemetryConfig()` sets `COPILOT_OTEL_ENABLED` to `"true"`. The console download leaves `Telemetry` unset. `--log-rpc` doesn’t turn on OpenTelemetry.

Remember `ForTcp`? If I attach to an **existing** runtime, I can still supply my own `Logger`, but [the client rejects `LogLevel` and `Telemetry`](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L262-L276). How could I change the startup arguments of a process that somebody else has already started?

As for deciding which hosting mode is faster, I wouldn’t draw a conclusion from my two ping times. I’ll come back to [measuring startup, CPU, memory and recovery in Part 10](/posts/2026-12-17_athena-010-measuring-the-cost-of-hosting-copilot/).

### In which process should I set my breakpoint?

Here is an experiment for which you **do** need GitHub Copilot access. Unlike the signed-out probes above, the following commands send a question and can incur usage. I’ve kept the meetings and mail fictional.

```powershell
$question = "Prepare me for tomorrow's meetings."
& $app --runtime in-process --log-rpc --experiment skill $question
& $app --runtime out-of-process --log-rpc --experiment skill $question
```

<!-- Console-RpcTrace.png: optional live run with the startup PID and a real tool callback. -->

In the second case, should I attach Visual Studio to `copilot-runtime.exe` to break in `FictionalProviders.TomorrowAsync`? No. If the model requests the calendar and the read is authorized, compare the PID printed on the `(5) C# callback` line with the first line of the trace. The [managed SDK invokes my delegate](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Session.cs#L1615) in **AthenaConsole.exe**. The child doesn’t load my C# application to call my calendar. The identifier in square brackets after the tool name is a tool-call ID, not the number of an RPC.

One last trap. I expected to see a very short `session.send` followed by a long wait for the answer. That’s the RPC used by [SendAsync](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Session.cs#L413-L434), which returns a message identifier. But which method did I call in Part 0?

[SendAndWaitAsync](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Session.cs#L499-L544) calls `SendWithCompletionAsync`. In SDK 2.0.15 it first tries **`session.sendAndWait`**. Look at [the code following the request](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Session.cs#L553-L644): it can even wait for the corresponding completion event to be dispatched before returning. A “method not found” response selects the older implementation. The duration of a single completion RPC can include several model requests and calls to my own code. It’s not the time spent generating text.

The two startup traces are from real runs. I also ran the 21 tests in the download, including both native probes. I haven’t sent a live meeting question for this comparison. Whether the model asks for my calendar is still up to the model.

### Next step…

I can now tell you exactly which process answered my ping. I still can’t tell you where the language model runs by looking at the list of DLLs. Let’s [change the model without changing the harness](/posts/2026-12-27_athena-llm-providers/), or go straight to [the WPF application](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/).
