---
title: "Athena interlude — Which LLM should I talk to?"
date: 2026-12-27T14:00:00.000Z
description: "Keep the Copilot runtime and choose where inference happens: GitHub Copilot, OpenAI, Anthropic, Ollama or Foundry Local."
tags: ["C#", ".NET", "Microsoft Copilot SDK", "BYOK", "Ollama", "Athena"]
draft: true
---

In the first two posts, Athena used the default Copilot model. The runtime was loaded in the WPF process, and the session selected `Model = "auto"`. That left two questions unanswered:

- Does loading the Copilot runtime locally mean that the language model is local too?
- Can I keep the same Copilot SDK application and choose another model provider?

The answer to both is yes: the runtime and inference endpoint are separate choices. This short interlude adds a provider switch to Athena without introducing a second agent framework or a home-grown `ILLMProvider` abstraction.

## First, separate the three locations

There are three different things to keep in mind:

1. **Athena**, the WPF application, runs on my Windows desktop.
2. **The Copilot runtime**, which manages the agent loop, sessions, tool calls and events, can run in-process or in a separate process.
3. **Inference**, the model request that generates or reasons about text, can be sent to a remote service or to a local model server.

With `RuntimeConnection.ForInProcess`, the runtime is loaded into Athena. It does not follow that the model is loaded into Athena, or even that it runs on the same machine.

<figure>
  <pre>
┌──────────────────── Windows desktop ────────────────────┐
│  Athena (WPF)                                            │
│       │                                                  │
│       ▼                                                  │
│  Copilot SDK ─── Copilot runtime (in-process)             │
│       │                                                  │
└───────┼──────────────────────────────────────────────────┘
        │ inference request
        ├──────────────► GitHub Copilot (remote)
        ├──────────────► OpenAI / Anthropic (remote BYOK)
        └──────────────► Ollama / Foundry Local (local HTTP)
  </pre>
  <figcaption>The runtime orchestrates the session. The provider handles inference. The arrows are not alternative SDKs.</figcaption>
</figure>

## Four configurations to compare

| Configuration | Session model | Inference destination | GitHub Copilot inference |
|---|---|---|---|
| Copilot automatic | `auto` | Copilot-selected model | Enabled |
| Copilot explicit | e.g. a model ID available to the account | Copilot | Enabled |
| Remote BYOK | Explicit provider model ID | OpenAI or Anthropic endpoint | Disabled for this session |
| Local BYOK | Explicit local model ID | Ollama or Foundry Local endpoint | Disabled for this session |

The first two use the regular Copilot inference path. The last two use the SDK's named provider configuration. Do not use `auto` for BYOK: the provider model must be explicit.

## The SDK already has the provider abstraction

In Microsoft Copilot SDK 2.0.15, BYOK is configured on `CreateSessionOptions`, not on `CopilotClientOptions`. The client still owns the runtime connection; the session owns its inference selection.

The relevant C# types are:

- `SessionInferenceOptions`: session-level inference configuration.
- `NamedProviderConfig`: a named connection, with provider type, endpoint and credentials.
- `ProviderModelConfig`: optional explicit model registration and metadata.
- `CreateSessionOptions.Model`: the model selected for this session.

For the simple case in this article, the session's `Model` is the explicit model ID and `DefaultProvider = "byok"` routes that unqualified ID through the named connection. The default provider is a routing choice; it does not select a model for me.

The API is marked experimental in SDK 2.0.15. The example therefore suppresses `MCPSDK001` narrowly around the BYOK configuration. I would not hide this warning project-wide.

## Keep the application configuration small

I do not want the UI to know about HTTP headers, SDK wire formats or provider-specific RPC details. It only needs to know which inference choice the user made. The following record is an **Athena application type**, not a type supplied by the SDK:

```csharp
internal sealed record AthenaModelConfiguration
{
    public string Provider { get; init; } = "github";
    public string Model { get; init; } = "auto";
    public string? Endpoint { get; init; }
    public string? WireApi { get; init; } // completions or responses for OpenAI-compatible endpoints
}
```

The runtime translates this choice into SDK options when it creates a session. Provider credentials come from the environment or a credential broker, never from the source code or a committed settings file.

For the first experiment, I use environment variables:

| Variable | Meaning | Example |
|---|---|---|
| `ATHENA_PROVIDER` | `github`, `openai`, `anthropic`, `ollama` or `foundry-local` | `ollama` |
| `ATHENA_MODEL` | Model ID understood by the selected provider | `llama3.1` |
| `ATHENA_ENDPOINT` | Optional endpoint override | `http://localhost:11434/v1` |
| `ATHENA_WIRE_API` | OpenAI-compatible protocol: `completions` or `responses` | `responses` when supported by the selected endpoint |
| `OPENAI_API_KEY` | OpenAI credential, when selected | supplied outside the process |
| `ANTHROPIC_API_KEY` | Anthropic credential, when selected | supplied outside the process |

With no `ATHENA_PROVIDER`, Athena keeps the existing Copilot behavior. `ATHENA_MODEL` can select an explicit Copilot model instead of `auto`. For BYOK, the model must be specified.

## One session, different inference backends

Here is the core of the session creation code. The provider configuration is supplied only for BYOK. The existing `Tools`, `Events` and `Permissions` settings remain session settings, independent of the inference endpoint.

```csharp
var options = new CreateSessionOptions
{
    Model = configuration.Model,
    GitHub = configuration.Provider == "github"
        ? null
        : new SessionGitHubOptions
        {
            Capi = new CapiSessionOptions { Enabled = false }
        },
    Inference = CreateInferenceOptions(configuration),
    Tools = new SessionToolOptions { AvailableTools = [] },
    Events = new SessionEventOptions { Streaming = true }
};

await using var session = await client.CreateSessionAsync(options);
```

The important line is `Capi.Enabled = false`. It disables Copilot model inference for this session. It does not mean that the Copilot runtime disappears, nor does it mean that GitHub identity and every GitHub-related capability are globally disabled. Authentication for a provider is a separate concern.

The following factory shows the basic mapping. It deliberately keeps the endpoint and key outside the code:

```csharp
#pragma warning disable MCPSDK001 // BYOK provider configuration is experimental.
static SessionInferenceOptions? CreateInferenceOptions(
    AthenaModelConfiguration configuration)
{
    if (configuration.Provider == "github")
        return null;

    var type = configuration.Provider == "anthropic"
        ? "anthropic"
        : "openai";

    return new SessionInferenceOptions
    {
        DefaultProvider = "byok",
        Providers =
        [
            new NamedProviderConfig
            {
                Name = "byok",
                Type = type,
                BaseUrl = configuration.Endpoint!,
                WireApi = configuration.Provider == "anthropic" ? null : configuration.WireApi,
                ApiKey = configuration.ApiKey
            }
        ]
    };
}
#pragma warning restore MCPSDK001
```

For an OpenAI-compatible provider, `Type = "openai"`. `WireApi` selects `completions` (the SDK default) or `responses` when supported by that endpoint. Anthropic uses `Type = "anthropic"` and its own Messages API, so the OpenAI `WireApi` setting does not apply. Ollama and Foundry Local expose OpenAI-compatible endpoints, so they use the OpenAI provider type even though their model inference is local.

## Remote BYOK: OpenAI or Anthropic

For OpenAI, a typical endpoint is `https://api.openai.com/v1`. Set `ATHENA_PROVIDER=openai`, choose an actual model ID in `ATHENA_MODEL`, and provide `OPENAI_API_KEY` through a secure environment or credential manager. If the deployment expects the Responses API, set `ATHENA_WIRE_API=responses`; otherwise the SDK defaults to Chat Completions.

For Anthropic, use `ATHENA_PROVIDER=anthropic`, an explicit Claude model ID and `ANTHROPIC_API_KEY`. The endpoint is normally `https://api.anthropic.com`. The SDK chooses the Anthropic wire protocol from the provider type; this is not an OpenAI-compatible request.

The model ID must be understood by the provider. A model available through Copilot is not automatically available through an OpenAI or Anthropic API key. Billing, quotas, rate limits and data handling are those of the selected provider, not the GitHub Copilot premium-request allowance.

## Local BYOK: Ollama or Foundry Local

Ollama's OpenAI-compatible endpoint is commonly `http://localhost:11434/v1`. No API key is normally needed for a local Ollama instance. Set `ATHENA_PROVIDER=ollama`, `ATHENA_MODEL` to a model actually installed in Ollama, and optionally override `ATHENA_ENDPOINT`.

Foundry Local also exposes an OpenAI-compatible API, but its service port is dynamic. Start a model and inspect `foundry service status`; do not hard-code a port copied from another machine or session. Set `ATHENA_PROVIDER=foundry-local`, `ATHENA_MODEL` to the installed model identifier and `ATHENA_ENDPOINT` to the active local endpoint.

Local inference removes the remote model request from the path; it does not remove the Copilot runtime. It also does not guarantee that the model supports every capability used by an agent. Tool calling, structured output, context limits, vision and streaming can vary by model and provider. Test the exact model and runtime combination.

## What changes in Athena's diagnostics?

The existing UI displays two separate states:

- **Runtime**: did the local Copilot runtime start and answer its readiness ping?
- **Copilot sign-in**: is the GitHub identity available when using Copilot inference?

I would add a third line: **Inference: provider / model / endpoint**. For BYOK, GitHub sign-in is not the gate for model inference, so the UI should say “Not required (BYOK)” rather than “Signed out”. The endpoint is useful diagnostic information, but never display the API key or bearer token.

A runtime ping is still not a model health check. The first actual turn is what proves that the configured endpoint, credential, model ID and wire protocol work together.

## Copilot SDK plus Anthropic is not MAF plus Anthropic

These are two different architectural choices:

- **Copilot SDK + Anthropic BYOK** keeps the Copilot runtime, session lifecycle, tool execution, events and permission hooks. Only the inference connection changes.
- **Microsoft Agent Framework + Anthropic** uses MAF's agent abstractions and orchestration. That is a different integration layer, not a provider switch inside the Copilot SDK.

There is an important version caveat. The Microsoft Copilot SDK 2.0.15 integration documentation says that the .NET and Python MAF adapters are not yet compatible with SDK V2; the .NET adapter depends on the legacy `GitHub.Copilot.SDK` package. Do not install that adapter alongside `Microsoft.Copilot.SDK 2.0.15`. The comparison is architectural for now; this post does not pretend to provide a working V2 MAF adapter.

## What I am not changing

I am not changing the meaning of `IChatRuntime.SendAsync`, the WPF streaming path or the Stop/Abort lifecycle. Nor am I introducing a generic provider interface that duplicates the SDK's `SessionInferenceOptions`. Athena's small configuration record translates user intent into the SDK's native configuration.

This first implementation keeps `Mode = Empty` and `AvailableTools = []`. That is intentional: it isolates model selection from tool permissions and external side effects. Later lessons can reuse the same provider selection when tools are enabled.

The runtime and inference endpoint can now be changed independently. Next, I can return to the session, tools and permission story without confusing “where the agent loop runs” with “which model answers it”.
