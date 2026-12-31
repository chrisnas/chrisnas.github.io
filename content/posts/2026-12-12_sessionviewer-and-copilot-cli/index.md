---
title: "SessionViewer and Copilot CLI: decoding events.jsonl, turns, usage and plans"
date: 2026-12-12
tags: ["AI", "GitHub Copilot", "Copilot CLI", "C#", ".NET", "agents", "sessions", "transcripts", "plans", "usage"]
description: "How SessionViewer combines Copilot CLI's events.jsonl, workspace.yaml and plan.md to reconstruct interactions, tool calls, usage and plans."
summary: "Copilot CLI stores more than chat messages. This post shows how SessionViewer separates user interactions from model cycles, joins tool and permission records, and recovers session metadata when the event log is gone."
draft: false
cover:
  image: "SkillSequence.png"
  alt: "Copilot CLI events linking a skill tool call to activation and context delivery"
  relative: true
  hiddenInSingle: true
---

In the [Cursor](/posts/2026-11-15_sessionviewer-and-cursor/) and [Claude Code](/posts/2026-11-22_sessionviewer-and-claude-code/) posts, I used SessionViewer, the desktop application in HarnessSpy that reconstructs past conversations from local files. With GitHub Copilot CLI, I ran into a surprise: two different prompts in the same conversation could both have `turnId` set to `0`.

Copilot CLI records a session in `events.jsonl`. The file uses JSON Lines, a text format with one JSON object per line. Messages appear alongside tool requests, permission decisions, usage figures and events such as `session.resume`.

This is the eighth post in the HarnessSpy series:
1. [Spying on Cursor: agent hooks, payloads and a simple observer](/posts/2026-08-23_spying-on-cursor-hooks/)
2. [Rebuilding the Agent conversation: sessions, turns, thoughts, tools, MCP, skills and summaries](/posts/2026-09-14_rebuilding-cursor-conversation/)
3. [Spying on Claude Code: more lifecycle events, different blind spots](/posts/2026-09-20_spying-on-claude-code-hooks/)
4. [Spying on GitHub Copilot twice: CLI hooks versus VS Code](/posts/2026-09-27_spying-on-github-copilot-twice/)
5. [Beyond hooks: enriching live sessions with undocumented transcript logs](/posts/2026-10-09_beyond-hooks-transcript-logs/)
6. [SessionViewer and Cursor: reconstructing history from JSONL, SQLite and plans](/posts/2026-11-15_sessionviewer-and-cursor/)
7. [SessionViewer and Claude Code: transcripts, subagents, usage and plans](/posts/2026-11-22_sessionviewer-and-claude-code/)
8. **SessionViewer and Copilot CLI: decoding events.jsonl, turns, usage and plans** (this post)
9. [Building Cursor Session Explorer: how to jump from one Cursor instance to another](/posts/2026-12-31_cursor-session-explorer/)

This article covers **Copilot CLI local history**. [Part 4](/posts/2026-09-27_spying-on-github-copilot-twice/) covered hooks (callbacks triggered while the agent runs) in both Copilot CLI and VS Code. SessionViewer does not need those hooks and does not read VS Code Copilot Chat history. The records described here come from Copilot CLI 1.0.86 to 1.0.119: later versions may differ.

## Current and legacy layouts

The default Copilot CLI root is `%USERPROFILE%\.copilot`. The `COPILOT_HOME` environment variable can override that root. In either case, Copilot CLI stores local session history in the `session-state` subdirectory. With the latest Copilot version, a session keeps its files in `session-state\<session-id>\`; older Copilot versions may have only a flat `session-state\<session-id>.jsonl` log.

![Copilot CLI current session directory and legacy event stream](copilot-session-sources.svg)

If both layouts exist for the same ID, SessionViewer prefers the directory's `events.jsonl`. If that file is missing, SessionViewer can combine the older log with the directory's `workspace.yaml` and `plan.md`.

What if neither log survives? A name or summary in `workspace.yaml` is enough to keep a session in the catalog (the tree of sessions and turns that SessionViewer displays). A session ID and working directory alone are not. A directory containing only `plan.md` also gets an entry so you can still find the plan.

Copilot CLI can store a title, working directory, Git root, repository, branch, client name and timestamps in `workspace.yaml`. The file can also contain a session ID:

```yaml
id: 06958e8a-9425-4880-8692-94e9a4c48c66
```

In this example, the same ID appears in the resume command printed when Copilot CLI exits:

![Copilot CLI exit summary showing the resume command and session ID](SessionToResume.png)

### What happens on refresh?

As in [Part 6](/posts/2026-11-15_sessionviewer-and-cursor/), SessionViewer scans the enabled providers at startup. **Refresh** checks file paths, sizes and modification times. If nothing has changed since the last complete scan, SessionViewer can reuse the result. **Force full refresh** reads the sources again. SessionViewer does not watch the folder or poll running Copilot processes.

## Anatomy of `events.jsonl`

Each line describes one event. The `type` tells you what happened, and `data` contains the details. Here is a shortened user-message event with example IDs, formatted across several lines for readability:

```json
{
    "type": "user.message",
    "data": {
        "content": "Look for memory leaks based on the files available in current folder",
        "transformedContent": "<current_datetime>2026-10-11T17:47:12.708+02:00</current_datetime>\n\nLook for memory leaks based on the files available in current folder",
        "messageId": "00000000-0000-4000-8000-000000000001",
        "interactionId": "00000000-0000-4000-8000-000000000002",
        "turnId": "0"
    },
    "id": "00000000-0000-4000-8000-000000000003",
    "timestamp": "2026-10-11T15:47:13.700Z",
    "parentId": "00000000-0000-4000-8000-000000000004"
}
```

The `id` identifies this event, `data.messageId` identifies the message, and `data.interactionId` connects the prompt to related work. The session ID is a separate value: `session.start` can carry the same ID in `data.sessionId` that `workspace.yaml` stores in `id`.

The log can also contain `hook.start` and `hook.end` records that mirror the live hooks! `hook.start` carries the payload sent to the hook in `data.input` (except for `preToolUse`, where one record lists the requests of an assistant step in a `toolCalls` array instead of one payload per tool), and `hook.end` the result (`success` and, when the hook returns one, `output`). The `data.hookType` field identifies corresponding events such as `userPromptSubmitted`, `preToolUse` and `postToolUse`. [Part 5](/posts/2026-10-09_beyond-hooks-transcript-logs/#three-undocumented-dialects) shows some of these records.

## Different user interactions can reuse the same `turnId`

Throughout this series, a **turn** covers one user prompt and the work leading to the final response. In `events.jsonl`, records such as `assistant.turn_start`, `tool.execution_complete` and `assistant.turn_end` can carry `data.turnId`, but this field identifies a **model cycle** instead: one pass in which the model can request tools or produce text. One prompt can require several cycles, and the next prompt can start again at `turnId=0`. Consider two user prompts in the same log:

```text
  user.message interaction A · "inspect the project"
  ... (tool and model events with turnId 0 and 1)
  user.message interaction B · "now run the tests"
  ... (tool and model events with turnId 0 and 1)
```

Those events belong to two separate interactions:

```text
interaction A · "inspect the project"
├── model cycle turnId=0
│   └── calls tools
└── model cycle turnId=1
    └── produces an answer

interaction B · "now run the tests"
├── model cycle turnId=0
│   └── calls a tool
└── model cycle turnId=1
    └── produces an answer
```

Grouping by `turnId` alone would merge the two `0` cycles and the two `1` cycles across different user prompts. When `data.interactionId` is present, SessionViewer normally builds the ID of the **catalog turn** (the node that groups one user interaction in this tree) from that value. For the two prompts above, the IDs would be:

```text
interaction:A
interaction:B
```

Not every related record repeats `interactionId`. For example, if interaction A requested a tool with `toolCallId` equal to `call-1`, SessionViewer can attach the result for `call-1` to A even after B has started.


## Messages and system prompts

The `user.message` records provide the user prompts. SessionViewer attaches ordinary assistant messages to the corresponding catalog turn. A `system.message` whose `data.role` is `system` is different. SessionViewer turns its content into a session-level **system-prompt snapshot**, a copy of the instructions visible at that point in the event stream. The UI groups these snapshots before the catalog turns, as in the [Claude Code post](/posts/2026-11-22_sessionviewer-and-claude-code/#system-prompts-belong-to-the-session).

I also found a system message inside a `model.messages_snapshot` record. Each entry in `data.messages[]` carries its own `role`. In this shortened example, the model was asked to generate a title. SessionViewer does not treat that nested instruction as the system prompt for the whole session:

```json
{
    "type": "model.messages_snapshot",
    "data": {
        "kind": "messages_snapshot",
        "messages": [
            {
                "role": "system",
                "content": "Generate a short title for a coding session based on the user's message. [...]"
            },
            {
                "role": "user",
                "content": "Generate a session title for this message:\n\n<user_message>\nLook for memory leaks based on the files available in current folder\n</user_message>"
            },
            {
                "content": "<session-title>Identify Memory Leaks</session-title>",
                "role": "assistant"
            }
        ]
    },
    "timestamp": "2026-10-19T10:10:18.224Z"
}
```

Copilot CLI can expose reasoning in two forms:

- readable `content`, `text` or `reasoningText` inside an `assistant.reasoning` record, or `reasoningText` inside an `assistant.message`;
- opaque data in `reasoningOpaque` or `encryptedContent` (the record indicates reasoning but does not supply readable text).

When readable and opaque representations coexist for one assistant message, SessionViewer displays the readable thought once. If only the opaque value exists, SessionViewer labels the record `Opaque`. 

## Expanding tools and rebuilding execution

One `assistant.message` can contain several entries in `data.toolRequests[]`. SessionViewer creates one tool-request event for each entry and calls the originating message an **assistant step**. If the message contains two requests, SessionViewer groups both under one ID: Copilot's `messageId` when present, the event's `id` otherwise, or a fallback based on the line number. The shared ID tells the UI that the requests came from the same assistant step. It does not prove that the tools ran at the same time.

Here are the request, permission and result records for one PowerShell tool call:

![Copilot CLI event records for a PowerShell tool request, permission decision and result](ToolCallSequence.png)

I highlighted the shared tool call ID in green, the tool name and arguments in yellow, the permission details in purple, and the execution result in red. SessionViewer uses the related records to show the call as one tree node:

![SessionViewer tree nesting the PowerShell start, permission request, approval and result under one call](ToolCallSequenceInSessionViewer.png)

How does SessionViewer decide whether the call succeeded? A `tool.execution_complete` record counts as a failure if `success` is `false`, `error` is not null, or the reported status contains `denied`, `reject`, `fail` or `error`. Otherwise SessionViewer classifies the completion as successful, even if Copilot omitted `success`. Cancellation is a separate flag. For example, `cancelled:true` alone does not make the completion a failure. If Copilot omits the duration, SessionViewer can subtract the start timestamp from the completion timestamp.

The Model Context Protocol (MCP) lets an agent call tools supplied by an external server. Unlike the hooks-only Copilot view from Post 4, the event records can contain structured fields such as `mcpServerName`, `mcpToolName` and `toolCallId`. SessionViewer uses this evidence to identify and group MCP calls. SessionViewer never splits an arbitrary hyphenated tool name such as `dotnet-dstrings-get_duplicated_strings` to guess the server.

## Logical file activity

SessionViewer looks for paths in tool arguments, including fields such as `path`, `filePath`, `targetPath`, `dumpPath` and `cwd` (the working directory). SessionViewer looks up to eight levels deep in the JSON and keeps at most 256 distinct paths. The `apply_patch` tool needs a special rule because the filenames appear in the patch headers:

```text
*** Update File: src/App.cs
*** Add File: tests/AppTests.cs
```

Select a session or turn and open the **Summary** tab. The file lists answer “which files?” rather than “how many calls?” SessionViewer groups records by `toolCallId` when available, then lists each distinct path once per operation (read, write or delete). Two `view` calls for `src/App.cs` produce one entry in the read list.

A successful call keeps the paths from the request even if the result omits them. A request with no recorded outcome also stays in the list because the log may be incomplete. A call with only a failure outcome does not qualify. A listed path therefore does not prove that a file changed.

## Subagents and skills

A child agent started by the main agent is called a **subagent**. For example, the main agent might ask a subagent to review the changes to `src/App.cs`. SessionViewer reads `subagent.started` and `subagent.completed` records to identify when the review begins and ends. When available, SessionViewer preserves the agent ID, name or type, task, model, duration and usage. Once SessionViewer associates the agent ID with a catalog turn, later events from that subagent can join the same turn.

A **skill** is a reusable bundle of instructions. Copilot CLI can record skill activation explicitly. In the example below:

1. An `assistant.message` requests the built-in `skill` tool with a skill name.
2. `tool.execution_start` and `tool.execution_complete` describe that tool call.
3. `skill.invoked` identifies the activated skill; its fields can include the name, `SKILL.md` path, content, source and trigger.
4. `skill.context_delivered_ref` records a reference to the skill context supplied to the model.

![Copilot CLI records linking the skill tool call to activation and context delivery](SkillSequence.png)

Here is how SessionViewer displays the tool call and the skill activation. The last record in the log above has a `source` but no `name` or `skillName`. SessionViewer needs a skill name and a matching turn to display a skill event, so the context reference does not add a second activation:

![SessionViewer showing the skill tool call, its result and the Skill.invoked event](SkillInSessionViewer.png)

## Which usage figures should I add?

A **token** is a unit of content processed or generated by the model. Suppose two requests report 20 and 30 output tokens. Those counts are **deltas** (amounts for individual operations), so I can add them. What if a later `session.usage_checkpoint` reports 90 output tokens?

The checkpoint is a **snapshot** (a running total for the session). In the session's **Summary** tab, SessionViewer uses 90, not 140. If `session.shutdown` supplies a final total of 95, that total takes precedence. Selecting one turn excludes the session totals. For a given token count, SessionViewer prefers measurements for the turn, such as usage reported by a subagent, over individual request counts when both are present.

Copilot can also repeat the same token counts in a breakdown by model (`modelMetrics`) and a breakdown by agent and model (`agentMetrics`). SessionViewer prefers a direct session total. When only the breakdowns are available, SessionViewer avoids counting the same model's tokens twice.

Not every number is a token count. Copilot reports durations, premium requests and `totalNanoAiu`, the session's AI-credit cost in nano-AI units. As [Part 5 explains](/posts/2026-10-09_beyond-hooks-transcript-logs/#what-the-token-and-billing-counters-mean), one billion nano-AI units equal one AI credit. SessionViewer keeps Copilot's units and does not convert credits into money.

### What happens when I resume a session?

One event log can cover more than one run:

```text
session.start
...
session.shutdown       final snapshot A
session.resume         stop using snapshot A as the current total
...
session.shutdown       final snapshot B
```

Both `session.start` and `session.resume` clear the latest and final totals that SessionViewer uses for the current run. Earlier turns and numbered checkpoints remain available. Until Copilot supplies a new total, the session summary can use measurements from all retained turns, including those before the resume. The result is not a counter for just the second run.

## One `plan.md` per session directory

The current Copilot CLI layout gives SessionViewer a direct way to find the plan: `plan.md` sits next to `events.jsonl` and `workspace.yaml`. SessionViewer uses the containing directory to associate the plan with the session.

SessionViewer needs a readable `plan.md` before it can show the plan and its activity. If the file is gone, the event log alone does not provide enough information to recreate the plan content.

In one log I saw a `session.plan_changed` record with a `create` operation, followed by several `update` operations. When SessionViewer finds any such records, only those records supply plan activity for that session. For example, an `apply_patch` request followed by `session.plan_changed` does not count as two updates.

If the log contains no `session.plan_changed` records, SessionViewer looks for `plan` or `update_plan` tool requests and requests targeting the exact path of the session's `plan.md`. A request shows what the agent asked to do, not necessarily what succeeded. SessionViewer reads the current Markdown from the file and does not turn each change record or request into a separate copy of the plan.

## Open, closed and resumed sessions

SessionViewer looks for the last `session.start`, `session.resume` or `session.shutdown` in the log. A start or resume means `Open`; a shutdown means `Closed`. In the example above, the session is `Open` after the resume and `Closed` after the second shutdown.

`Open` and `Closed` are SessionViewer states, not fields written by Copilot CLI. SessionViewer does not inspect running processes or their command lines. An `Open` session does not prove that a terminal is still running.

When an event log contains records but no `session.start`, `session.resume` or `session.shutdown` ones, SessionViewer currently defaults to `Open` with `Derived` evidence (SessionViewer infers the state because Copilot CLI did not record it). An empty event log also defaults to `Open`, but with unavailable evidence (there is no record to infer it from). In contrast, a workspace-only or plan-only session recovered without an event log is explicitly `Closed`. An old or partial log can therefore appear open long after its process ended.

For an ordinary CLI session, choosing **Open Session** runs this command in a terminal:

```powershell
copilot --resume="<session-id>"
```

There is an exception. When `workspace.yaml` contains `client_name: github/autopilot`, SessionViewer opens `ghapp://sessions/<id>` instead. SessionViewer uses `mc_session_id` if available, otherwise the session ID written by Copilot CLI. 

## What is still outside the view

The Copilot catalog has clear boundaries:

- VS Code and cloud chat history are not scanned;
- SessionViewer does not reconstruct conversations from `session-store.db` or the `checkpoints` and `files` directories, even though **Refresh** can check file sizes and modification times under those directories;
- workspace and plan metadata can keep a session in the list without its conversation events;
- opaque reasoning remains opaque;
- exact plan-update bodies are often unavailable;
- provider accounting is not a verified bill.

## Conclusion

Copilot CLI history looks like a conversation only after SessionViewer connects related records across the log. Two user interactions can reuse the same `turnId`, and a later permission or result record can belong to a tool call requested much earlier. The IDs and the order of the records tell us what can be joined.

Across the first eight posts, I kept running into the same question: what does this source actually prove? Hooks show what happened while the agent was running. Transcript rows, databases, workspace metadata and plan files show what survived. HarnessSpy keeps the source visible so you can tell the difference.

Once I found an old conversation in SessionViewer, I wanted to continue it. In the [final post](/posts/2026-12-31_cursor-session-explorer/), I go back to Cursor and build an extension to answer a practical question: which window has that conversation open?

## References

- [HarnessSpy source code](https://github.com/chrisnas/HarnessSpy)
- [Copilot CLI session reader and reconstruction code](https://github.com/chrisnas/HarnessSpy/tree/main/src/Shared/HarnessSpy.Core/Sessions/Copilot)
- [SessionViewer scan limits in the version I checked](https://github.com/chrisnas/HarnessSpy/blob/dcb71e827c2832d49b32223d8c49f802797b2063/src/Shared/HarnessSpy.Wpf/SessionViewerApplicationHost.cs#L115-L137)
- [Copilot CLI session format (September snapshot)](https://github.com/chrisnas/HarnessSpy/blob/main/docs/session_copilot.md)
- [Copilot transcript extraction contract](https://github.com/chrisnas/HarnessSpy/blob/main/docs/Transcripts_Copilot.md)
- [Part 1: Spying on Cursor](/posts/2026-08-23_spying-on-cursor-hooks/)
- [Part 2: Rebuilding the Agent conversation](/posts/2026-09-14_rebuilding-cursor-conversation/)
- [Part 3: Spying on Claude Code](/posts/2026-09-20_spying-on-claude-code-hooks/)
- [Part 4: Spying on GitHub Copilot twice](/posts/2026-09-27_spying-on-github-copilot-twice/)
- [Part 5: Beyond hooks](/posts/2026-10-09_beyond-hooks-transcript-logs/)
- [Part 6: SessionViewer and Cursor](/posts/2026-11-15_sessionviewer-and-cursor/)
- [Part 7: SessionViewer and Claude Code](/posts/2026-11-22_sessionviewer-and-claude-code/)
- [Part 9: Cursor Session Explorer](/posts/2026-12-31_cursor-session-explorer/)
