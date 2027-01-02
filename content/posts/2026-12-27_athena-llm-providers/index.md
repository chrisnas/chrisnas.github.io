---
title: "Athena interlude 2 — Which LLM should I talk to?"
date: 2026-12-16T16:00:00.000Z
description: "Can I keep my C# calendar, mail and permission callbacks and ask a model running on my PC to prepare me for tomorrow’s meetings?"
tags: ["C#", ".NET", "Microsoft Copilot SDK", "BYOK", "Ollama", "Athena"]
draft: true
---

In [Part 0](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/), I found out who called my C# method to get the starting time of my meeting. In the [first interlude](/posts/2026-12-16_athena-runtime-hosting/), I even found the process answering my ping. But who answered my **question**?

Have another look at [the slide](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/AgentHarness.png). This time, I’m interested in the black rectangle on the left. Here is all the information I gave the Copilot runtime about the Large Language Model (LLM) to use:

```csharp
Model = "auto",
```

Does loading the Copilot runtime in `AthenaConsole.exe` mean that the model is running on my PC? **No.** In my first example I asked GitHub Copilot to pick a model for me, over the network. Can I keep the runtime in my application and have a model running on my PC answer the question instead? **Yes.** Let’s see what I have to change in my C# code.

If you’re happy with GitHub Copilot, you can go straight to [Part 1](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/). If you want to try only the local model, start with the following setup and jump to the Ollama example. You don’t need to build the previous application.

### What am I going to compare?

Download [AthenaProviders.zip](AthenaProviders.zip) or [browse the source](https://github.com/chrisnas/Copilot/tree/b3414209a4c0e520678b3481c55439d6f6a11892/Phase000b-InferenceProviders). Open a Visual Studio Developer PowerShell in the folder containing `Athena.slnx`. I’m using .NET SDK 10.0.403 and Microsoft.Copilot.SDK 2.0.15. The first build needs a network connection to retrieve packages and the native runtime.

```powershell
dotnet restore Athena.slnx --locked-mode
dotnet build Athena.slnx -c Release --no-restore
dotnet test Athena.slnx -c Release --no-build
```

This console still accepts `--runtime`, `--log-rpc` and `--probe`. I’m leaving the runtime **in-process** for all four comparisons. `--probe` would be a particularly bad way to test my new model: it exits without creating a discussion and ignores the provider settings!

Suppose I don’t see the call to `UnreadAsync` in the debugger. Did the model decide that I didn’t need my mail? Did it understand how to call a tool? Or did I simply mistype the name of the model?

I’ll start with a less ambitious question. Here are the two PowerShell functions I’m going to use for each experiment. Define them once in the same window:

```powershell
function Reset-Athena {
    'ATHENA_PROVIDER','ATHENA_MODEL','ATHENA_ENDPOINT','ATHENA_WIRE_API' |
        ForEach-Object { Remove-Item "Env:$_" -ErrorAction SilentlyContinue }
}

function Test-AthenaRoute {
    dotnet run --project AthenaConsole -c Release --no-build -- --experiment model "What is two plus two?"
    if ($LASTEXITCODE -ne 0) { return }
    dotnet run --project AthenaConsole -c Release --no-build -- --experiment skill "Prepare me for tomorrow's meetings."
}
```

I’ll be disappointed if I don’t get 4 :^) But even if I do, I haven’t tried a single tool yet. The second command starts a **new discussion** with the calendar, the mail, the `meeting-prep` skill and the permission handler of Part 0. Tomorrow is still December 17, 2026. I haven’t changed the contents of either mailbox or calendar between runs.

Unlike the tests, these commands send questions to a model. Use fictional information only. Tool results can go to the selected service and the runtime can keep a journal under `%LOCALAPPDATA%\Athena\Phase000b-InferenceProviders`. Check your provider’s billing and data handling before running them.

### Which model did I pick?

For the first two experiments, sign in outside Athena with a GitHub account that has access to Copilot. Start with:

```powershell
Reset-Athena
Test-AthenaRoute
```

Here are the lines to look for at startup if the runtime starts and finds your sign-in (I’ve omitted the timestamps and version information):

```text
Runtime: Ready (in-process)
Requested inference: GitHub Copilot / auto
GitHub: Signed in
```

I picked the word **Requested** on purpose. `PingAsync` tells me that the local runtime answers. `GetAuthStatusAsync` tells me about my identity. And `auto` tells me what I **asked** for, not the name of the model that answered.

How do I find the model names I can specify? In `MeetingBriefing.RunAsync`, look for:

```csharp
var ids = runtime.EnabledModels(await client.ListModelsAsync(deadline.Token)).ToArray();
// ...
foreach (var id in ids)
    Console.WriteLine(id);
```

With the default client options, `ListModelsAsync` gives me the Copilot catalog. `EnabledModels` removes entries explicitly disabled by policy, empty identifiers and duplicates. Pick an explicit ID from your list, not `auto` or a display name:

```powershell
Reset-Athena
dotnet run --project AthenaConsole -c Release --no-build -- --log-rpc --list-models
$env:ATHENA_MODEL = Read-Host "Copilot model ID"
Test-AthenaRoute
```

The `Requested inference` line should now end with your ID. Even if it starts with `gpt`, I haven’t given Athena an OpenAI API key. I’m still using **GitHub Copilot** for inference, the execution of the model.

### Who provides the list of available models?

Look for `models.list` in the [RPC trace](/posts/2026-12-16_athena-runtime-hosting/). That’s the request the SDK sends to the runtime to get the list. Now suppose I install a model on my PC. Why would GitHub know anything about it? Do I need to change the call to `ListModelsAsync`?

Open `Microsoft.Copilot.SDK.dll` in ILSpy. This time, start with **`CopilotClientOptions`**, not `CreateSessionOptions`. Double-click on the type of the **`Models`** property: [ClientModelOptions](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Types.cs#L5684-L5693). Here is the property I’m interested in:

```csharp
public Func<CancellationToken, Task<IList<Model>>>? OnListModels { get; set; }
```

I can give the SDK a C# method that returns a list of `Microsoft.Copilot.Rpc.Model` objects. Here is what I do in `CopilotRuntime.CreateClientOptions` when I want to list the models installed in Ollama:

```csharp
if (catalog is not null)
    options.Models = new ClientModelOptions { OnListModels = catalog.ListAsync };
```

I do this **before** creating `CopilotClient`: its [constructor](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L286) saves the delegate. Now follow [ListModelsAsync](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L2166-L2201). When the cache is empty, the SDK calls my method **instead of** sending `models.list`. It doesn’t append my models to GitHub’s list. In fact, for this particular call I don’t even have to start the Copilot runtime!

Try setting a breakpoint in `OllamaCatalog.ListAsync` and running the `SdkUsesTheCallbackBeforeStartupAndCachesTheCatalog` test. Two calls to `ListModelsAsync`, only one hit. The test supplies a simulated HTTP response, so you don’t need Ollama for this experiment. The SDK caches a successful result for this client. Running the console again gives me a fresh client and a fresh list.

Now suppose I return a list containing a single model called `Athena`. Have I just installed a new LLM? :^) **`OnListModels` supplies the catalog.** I still have to select a model with `CreateSessionOptions.Model` and tell the runtime where to send the question with `CreateSessionOptions.Inference`.

### What if I already have an OpenAI account?

I now want to send the requests directly to OpenAI. This is called *Bring Your Own Key* (BYOK). Changing the model name alone won’t do it.

Open `MeetingBriefing.cs`. In both runs, I create the session as follows:

```csharp
var options = CreateOptions();
runtime.ConfigureInference(options, model);
await using var session = await client.CreateSessionAsync(options);
```

`CreateOptions` still sets up my experiment. Open `CopilotRuntime.Inference.cs` and have a look at the beginning of `ConfigureInference`:

```csharp
options.Model = model.Model ?? throw new AthenaConfigurationException("Select a model before starting a discussion.");
if (!model.IsByok)
    return;
```

That’s all we did for the first two runs! Remember `SessionOptionsBase` in ILSpy? `GitHub` and `Inference` are already initialized. Assigning `null` to them is **not** equivalent to leaving them alone. In version 2.0.15, the client uses these objects while [creating the session](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/dotnet/src/Client.cs#L1268).

Here is the rest of the method, omitting the two `#pragma` directives around the experimental API:

```csharp
options.GitHub.Capi = new CapiSessionOptions { Enabled = false };
options.Inference.DefaultProvider = "byok";
options.Inference.Providers =
[
    new NamedProviderConfig
    {
        Name = "byok",
        Type = model.Provider == "anthropic" ? "anthropic" : "openai",
        ModelProvider = model.Provider == "foundry-local" ? "foundry_local" : model.Provider,
        BaseUrl = model.Endpoint ?? throw new AthenaConfigurationException("Missing BYOK endpoint."),
        WireApi = model.WireApi,
        ApiKey = model.ApiKey
    }
];
```

Why did I type `"byok"` twice? I gave a **name** to a connection and asked the runtime to use that connection when I give it a model ID without a provider prefix. `DefaultProvider` doesn’t choose the model. Athena requires an explicit model ID for BYOK. `Capi.Enabled = false` disables GitHub Copilot inference for this session. It doesn’t unload the runtime or switch off every GitHub service.

`AthenaModelConfiguration` is my class, not an SDK class. It translates the environment variables into choices I can validate before starting. For OpenAI, arrange for `OPENAI_API_KEY` to be supplied through your private environment. Don’t paste the key into the program or a command you’ll share. Pick an ID available to your **API account** that supports Chat Completions.

```powershell
Reset-Athena
$env:ATHENA_PROVIDER = 'openai'
$env:ATHENA_MODEL = Read-Host "OpenAI API model ID"
Test-AthenaRoute
```

Check for `https://api.openai.com/v1`, `completions` and `GitHub: Not required (BYOK)`. The request is billed to the provider account. For a model requiring the Responses API, set `$env:ATHENA_WIRE_API = 'responses'` before calling `Test-AthenaRoute`. This specifies the format of the request, not a different model. Check the provider’s usage records to corroborate the destination.

### Why does my local model have an OpenAI configuration?

Start [Ollama](https://ollama.com/) on your PC and install a local model that supports tool calling. This time, **don’t set `ATHENA_MODEL` yet**. Let’s compare Ollama’s own list with the one returned by the Copilot SDK:

```powershell
Reset-Athena
$env:ATHENA_PROVIDER = 'ollama'
ollama list
dotnet run --project AthenaConsole -c Release --no-build -- --log-rpc --list-models
```

Where did the `models.list` line go? Set a breakpoint in `OllamaCatalog.ListAsync`. Here is the request made by **my** C# code:

```csharp
var url = $"{endpoint.TrimEnd('/')}/models";
var catalog = await _http.GetFromJsonAsync<Catalog>(url, token);
```

With the default settings, this is a `GET` on [Ollama’s OpenAI-compatible `/v1/models` endpoint](https://docs.ollama.com/api/openai-compatibility) at `http://localhost:11434/v1/models`. I copy each usable `data[].id` into the `Id` and `Name` of a `Model`. The SDK’s RPC logger doesn’t trace my HTTP request. No GitHub sign-in, discussion or model inference is involved. If you override `ATHENA_ENDPOINT`, make sure you’re comparing with the same server as `ollama list`.

Pick a complete ID, including the tag. Being listed doesn’t tell me whether the model can call my C# tools. That’s what the second question in `Test-AthenaRoute` is for:

```powershell
$env:ATHENA_MODEL = Read-Host "Installed model tag"
Test-AthenaRoute
```

Set a breakpoint on the call to `CreateSessionAsync`. You should see `Type = "openai"`, `ModelProvider = "ollama"`, `BaseUrl = "http://localhost:11434/v1"` and no API key. So much for bringing my own key!

`openai` describes the API understood by the server. Look at **BaseUrl** to see where the runtime will send the request. This time the server is a separate process on my PC. The Copilot runtime is still in `AthenaConsole.exe`. Check the local server log while submitting the question. Local inference doesn’t prove that every component of an application is offline.

Notice that the new process answering my question doesn’t need the catalog callback. It uses the ID I selected and the named inference connection. I’ve implemented `--list-models` only for GitHub Copilot and Ollama in this example.

### Can I move the runtime without moving the model?

Keep the Ollama settings in the same PowerShell window. Let’s repeat the second question, changing only the hosting mode and turning on the RPC trace:

```powershell
dotnet run --project AthenaConsole -c Release --no-build -- --runtime out-of-process --log-rpc --experiment skill "Prepare me for tomorrow's meetings."
```

Check that `Runtime` now says `out-of-process (stdio)` but `Requested inference` still shows the same Ollama model and URL. I can now point to three different places on my PC: `AthenaConsole.exe` for my calendar and mail callbacks, its child `copilot-runtime.exe` for the agent loop and the Ollama service for inference. If the model requests a read, compare the PID on the `(5) C# callback` line with the first line of the trace. The RPC logger observes the SDK talking to the runtime, not the HTTP request sent to Ollama.

### Did I get the same assistant?

Compare the lines numbered 2, 4, 5 and 6 in `HarnessTrace` before reading the answer:

* Did the runtime **discover** `meeting-prep`? Did you see `SkillInvokedEvent`?
* Did the model request `read_tomorrow` and `read_unread`? Follow each `ToolCallId`. Did my C# methods run? Was either read unavailable?
* Did the answer identify the overlap from 09:45 to 10:00? Did it associate Mina’s revised mock-up with W-17 and Sam’s offer to cover those 15 minutes with W-23?
* Did Athena claim to have moved a meeting? If so, I’d like to know which one of my two **read-only** methods she used!

If a call is missing, try `--experiment mail` without the skill or `--experiment denied` with mail refused. A model might not ask for a tool at all. That’s different from asking for it and getting an error. The order of the calls can vary, even between two runs with the same model.

The tests in the ZIP check the configuration, permission decisions, synthetic events and local skill catalog. They don’t establish how any live model performed. A server can understand the HTTP request and still have trouble with tool calls or structured arguments.

### And the other providers?

For **Anthropic**, select `anthropic`, supply `ANTHROPIC_API_KEY` privately and choose a Claude API model. Leave `ATHENA_WIRE_API` unset. The SDK uses the native Messages API at `https://api.anthropic.com`.

For **Foundry Local**, load a model and run `foundry service status`. Select `foundry-local`, set `ATHENA_MODEL` to the loaded model ID and `ATHENA_ENDPOINT` to the current loopback base URL including `/v1`. The port can change. This is why I reset all four variables before each experiment. Never send a provider key to an endpoint you don’t trust.

**Microsoft Foundry in Azure** is a separate remote deployment. The [SDK’s BYOK guide](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/docs/auth/byok.md) also describes OpenAI-compatible servers. A compatible vLLM or LiteLLM deployment is another possibility. These are not additional presets in this download.

Using Anthropic here changes the service behind the rectangle on the left. It doesn’t change who coordinates the discussion. In [Part 11](/posts/2026-12-17_athena-011-resuming-a-workflow/), I’ll use Microsoft Agent Framework to resume a workflow waiting for my approval. The [SDK warning](https://github.com/microsoft/copilot-sdk/blob/v2.0.15/docs/integrations/microsoft-agent-framework.md) refers to the legacy `Microsoft.Agents.AI.GitHub.Copilot` adapter. A separate test with the `Microsoft.Agents.AI.Copilot` preview round-trips a signed-out session identifier, not a live inference request.

### Next step…

Leave your favorite configuration in this PowerShell window or call `Reset-Athena` to go back to GitHub Copilot. I still have to wait for `SendAndWaitAsync` to return before I can read my answer. Suppose I ask for twenty questions and, after reading the first two, I’ve had enough? Time to [give Athena a window and a Stop button](/posts/2026-12-16_athena-001-wpf-assistant-in-csharp/).
