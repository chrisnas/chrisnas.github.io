---
title: "Building Cursor Session Explorer: how to jump from one Cursor instance to another"
date: 2026-12-31
tags: ["AI", "Cursor", "TypeScript", "sessions", "transcripts", "plans", "SQLite", "Windows"]
description: "How I built Cursor Session Explorer to find a conversation across Cursor windows, switch to its workspace and ask Cursor to resume it."
summary: "SessionViewer showed me what happened in an old conversation. But which Cursor window should I switch to? In the final HarnessSpy post, I follow a session from its local files to a shared tree and explain why opening the right workspace is only half the job."
draft: false
cover:
  image: "SessionExplorer.png"
  alt: "Cursor Session Explorer showing the Atlas workspace under Live Workspaces and Harbor under Other Workspaces"
  relative: true
  hiddenInSingle: true
---

Let's say I want to go back to a conversation in Cursor about the patch that fixed a failing test. I can find it in SessionViewer. I can read the question and the agent's answer. Now I want to ask a follow-up question. Which of my Cursor windows should I switch to? And why should I even leave my current Cursor instance to open SessionViewer?

Suppose the conversation is called **Fix the parser** and the project is `C:\dev\Atlas`. Opening `Atlas` is easy. But what if I already have two windows open on that folder? And what if the conversation I want is no longer selected in either window?

That is why I built [Cursor Session Explorer](/posts/2026-11-15_sessionviewer-and-cursor/#three-tools-for-three-questions), the third tool I mentioned in Part 6. Cursor Session Explorer is a Cursor extension for Windows only (more on this later). Cursor calls an agent conversation in the editor a **Composer**. Each Composer has an ID. I wanted to go from that ID to the window containing the conversation, or reopen it if necessary.

This is the ninth and final post in the HarnessSpy series:

1. [Spying on Cursor: agent hooks, payloads and a simple observer](/posts/2026-08-23_spying-on-cursor-hooks/)
2. [Rebuilding the Agent conversation: sessions, turns, thoughts, tools, MCP, skills and summaries](/posts/2026-09-14_rebuilding-cursor-conversation/)
3. [Spying on Claude Code: more lifecycle events, different blind spots](/posts/2026-09-20_spying-on-claude-code-hooks/)
4. [Spying on GitHub Copilot twice: CLI hooks versus VS Code](/posts/2026-09-27_spying-on-github-copilot-twice/)
5. [Beyond hooks: enriching live sessions with undocumented transcript logs](/posts/2026-10-09_beyond-hooks-transcript-logs/)
6. [SessionViewer and Cursor: reconstructing history from JSONL, SQLite and plans](/posts/2026-11-15_sessionviewer-and-cursor/)
7. [SessionViewer and Claude Code: transcripts, subagents, usage and plans](/posts/2026-11-22_sessionviewer-and-claude-code/)
8. [SessionViewer and Copilot CLI: decoding events.jsonl, turns, usage and plans](/posts/2026-12-12_sessionviewer-and-copilot-cli/)
9. **Building Cursor Session Explorer: how to jump from one Cursor instance to another** (this post)

I used [version 0.1.15](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/package.json) for this post. Cursor has no public extension command to select an arbitrary local Composer by ID. The internal commands and file formats I describe can change with the next Cursor update.

## A navigator, not a smaller SessionViewer

SessionViewer reconstructs past conversations across Cursor, Claude Code and Copilot CLI. For [Cursor](/posts/2026-11-15_sessionviewer-and-cursor/), SessionViewer combines the transcript with messages stored by the desktop application and reconciles duplicate tool calls.

Cursor Session Explorer supports only Cursor and deliberately reads less:

- transcript summaries instead of complete turn histories;
- selected fields from the Composer records stored by Cursor Desktop (the editor application) instead of building a conversation timeline;
- plan ownership evidence instead of plan revision histories;
- enough per-window state to navigate, focus and resume.

For example, the extension reads a first user prompt to obtain a fallback title, but does not display every assistant response below that prompt.

The extension does not require HarnessSpy. I vibe coded a TypeScript port of the Cursor-specific discovery rules. The result is a **catalog**: a snapshot of sessions, plans and warnings. The catalog is the extension's own format, not a file written by Cursor.

Select **Cursor Sessions** in the Activity Bar (the vertical icon strip in Cursor) to display two panes in the sidebar:

![Illustration of the two panes: Fix the parser is live in Atlas, while Review the logs in Harbor has only a saved selection hint.](SessionExplorer.png)

Here is the same example in text, with the status of each conversation:

```text
Live Workspaces
└── C:\dev\Atlas
    ├── Fix the parser      (live)
    ├── Read the tests      (closed)
    └── Parser cleanup      (plan)

Other Workspaces
└── C:\dev\Harbor
    └── Review the logs     (selected, unconfirmed)
```

`Live Workspaces` means that at least one tracked Cursor window (a window where the extension is running) reports the workspace as open. **Read the tests** can be closed even though `Atlas` is open.

## Two cooperating parts in every Cursor window

Cursor runs extension code inside an **extension host**, which is a separate process associated with one Cursor window. The extension activates after startup in every window and creates two TypeScript objects:

1. `InstanceRegistry` describes that specific window to the other windows;
2. `MachineCatalogSynchronizer` reads the shared catalog in every window but scans Cursor's files in only one elected window.

A **heartbeat** is a small JSON file that each window updates periodically to indicate that its extension instance is still running. The instances use these files to elect a **leader**. If I open twelve windows, I don't want twelve copies of the extension scanning the same databases and transcripts.

```text
Transcripts ─┐
Databases ───┼─> leader ─> shared catalog file ─> tree in each window
Plans ───────┘

Each window ─> heartbeat ─> open workspaces and leader election
```

The extension's [`package.json`](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/package.json) declares `"extensionKind": ["ui"]`. Cursor can open a folder located on another machine (for example over SSH or inside WSL). In that case, most extensions run on that other machine. The `ui` value keeps Cursor Session Explorer on my Windows machine, where Cursor stores the transcripts, databases and plans that the extension reads.

## Building the catalog from transcripts, databases and plans

The leader starts the transcript, SQLite and plan readers in parallel. These three readers contribute different facts.

### Transcripts provide prompts, child IDs and plan activity

Cursor stores agent transcripts as JSON Lines (JSONL), a text format containing one JSON object per line:

```text
%USERPROFILE%\.cursor\projects\<project-key>\agent-transcripts\<session-id>.jsonl

%USERPROFILE%\.cursor\projects\<project-key>\agent-transcripts\<session-id>\
├── <session-id>.jsonl
└── subagents\
    └── <child-id>.jsonl
```

When both the flat and nested main files exist for one project and session, the nested file wins.

The transcript parser in [`src/transcripts.ts`](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/transcripts.ts) extracts only navigation metadata:

- the first usable user query, cleaned up and limited to 160 characters, as a fallback title;
- workspace roots;
- creation and activity timestamps when rows expose them;
- the latest recognized model and mode in each file;
- `CreatePlan` and `UpdatePlan` inputs;
- reads, writes and patches that mention a `*.plan.md` path;
- child transcript IDs below `subagents`.

The [transcript-enrichment post](/posts/2026-10-09_beyond-hooks-transcript-logs/) explains why Cursor transcript rows need cautious interpretation. The extension applies the same caution. A Cursor transcript has no guaranteed stable schema, and many rows omit IDs or timestamps.

I don't want to parse a 40 MiB transcript again every time Cursor appends a tool call. The reader remembers the file size, modification time, summary of complete lines and any bytes after the last newline. A valid last row without a newline is visible immediately, but the reader parses that row again when more bytes arrive. A partial JSON object can therefore become a valid row on the next scan.

What if Cursor replaced the file with a larger one? Before treating growth as an append, the reader compares up to 64 bytes immediately before the old end of the file with the bytes it saved. A mismatch, a shorter file or a change in modification time at the same size starts the read from scratch. Matching those few bytes cannot rule out changes earlier in the file.

For a huge transcript, the reader reads only the beginning and the end of the file: that is enough to recover both the original question and the latest activity.

Cursor encodes a project path into the `<project-key>` directory name. When transcript rows contain no workspace, the extension tries to decode that name by walking real directories. The decoder accepts a candidate segment only when the directory exists. This avoids turning every hyphen into a guessed path separator.

### SQLite provides Desktop Composer records

SQLite is the embedded database used by Cursor Desktop. The extension opens the same databases as SessionViewer (see [Part 6](/posts/2026-11-15_sessionviewer-and-cursor/#cursor-writes-more-than-one-history)):

```text
%APPDATA%\Cursor\User\globalStorage\state.vscdb
%APPDATA%\Cursor\User\workspaceStorage\<workspace-id>\state.vscdb
```

The reader first indexes the `workspace.json` file stored in each `workspaceStorage\<workspace-id>` folder. This **manifest** can identify one folder or a `.code-workspace` file containing several folders (a **multi-root** workspace), even if the adjacent database is missing. A Composer in the global database can refer to that manifest by workspace ID.

Explicit roots in the Composer take priority over a workspace ID, which in turn takes priority over the database's own manifest. A working directory can fill a remaining gap. Cursor's `empty-window` ID means that there was no workspace, which is different from not knowing which workspace was open.

Cursor's SQLite schema is private and has changed between versions. The reader in [`src/sqliteCatalog.ts`](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/sqliteCatalog.ts) therefore performs a **capability probe**. A capability probe inspects available storage shapes before selecting a query.

The reader first probes table names. The current implementation recognizes:

- `cursorDiskKV` values whose keys start with `composerData:`;
- `ItemTable` aggregate values (a single JSON value listing many Composers) named `composer.composerHeaders` or `composer.composerData`;
- a `composerHeaders` table.

Node's SQLite API is synchronous. To avoid blocking the extension host, `readDesktopCatalog()` runs the queries on a separate JavaScript thread (a worker). The worker opens each database with `readOnly: true`. The 1.5-second SQLite timeout limits how long a query waits for a lock, not how long discovery can take.

### Where should I display a session I cannot reopen?

Sometimes neither the transcript nor SQLite says which workspace a session belongs to. One of the [workspace tests](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/test/workspaceInference.test.ts) illustrates the problem. The transcript's project key is `c--DEV-ref-chain`. The extension knows about `C:\dev\ref_chain` and `C:\dev\main`, and a tool edited `C:\dev\main\src\file.cpp`. Which project should contain the session?

When the workspace is unknown, the extension scores possible single-folder workspaces. The unique normalized project key scores 90 for `ref_chain`. The tool path scores 75 for `main`. The winner needs at least 60 points and a lead of at least 15. Here `ref_chain` wins by exactly 15. Repeating the same path does not add points.

The tree marks the placement as inferred. The session's own workspace is still unknown, so **Resume Session in New Cursor Window** refuses to open a folder on that evidence alone. An inferred placement does not become evidence for placing another session either.

There is a similar problem with child conversations. A file under `subagents` can belong to a grandchild. When available, `subagentInfo.parentComposerId` from SQLite takes precedence over the directory layout. The extension breaks cycles and warns about unresolved parents. A side chat (a conversation that Cursor starts from another one, with a copy of its first turns, and labels `side-chat`) stays a separate main session. If Cursor copied the first turn from the original conversation, the copy does not give the side chat ownership of a plan created in that turn.

### Plans need ownership evidence

Cursor plan files live outside the session:

```text
%USERPROFILE%\.cursor\plans\*.plan.md
```

A plan can start with YAML front matter, which is the metadata block between `---` delimiters:

```yaml
---
name: Add session navigation
overview: List and reopen local Cursor sessions
todos:
  - id: catalog
    content: Build the shared catalog
    status: completed
---
```

The scanner in [`src/plans.ts`](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/plans.ts) computes this structured key:

```text
name:Add session navigation
overview:List and reopen local Cursor sessions
todo:catalog=Build the shared catalog
```

Todo status is intentionally absent. Cursor can change `status` after the `CreatePlan` request, while the name, overview and todo identity still describe the same plan.

Suppose session A submitted `CreatePlan` with these values. Session B later edited the file. Does B now own the plan?

The extension combines two sets of candidates:

- **By path:** a direct write or edit, or the target of an add, update or move in a patch. Reading or deleting the file does not establish ownership. Neither does mentioning its path in the text of a patch.
- **By content:** a `CreatePlan` or `UpdatePlan` request with the same structured key, provided that the key identifies just one plan file.

In this example A and B both qualify, so the extension reports `ambiguous`. The explicit edit does not override a different creator. If the same session created and edited the plan, there is one owner. The extension calls a binding by path `observed` and a binding by content alone `corroborated`. These labels describe the evidence in the transcript.

Even without an owner, the plan can appear under a workspace. For example, a link to `C:\dev\main\src\file.cpp` in the plan and a prompt attaching the plan in `main` both point to the same workspace. If the clues disagree and no workspace can be assigned, the plan appears under **Unassigned Plans**.

## Sharing the catalog without scanning once per window

Each window's `InstanceRegistry` writes a heartbeat below the extension's global storage:

```text
instances\<instance-id>.json
```

The extension-generated record includes:

- extension instance and process IDs;
- extension and catalog-schema versions;
- normalized workspace roots;
- current and last focus state;
- current Composer evidence when available;
- the focus pipe name and a per-start token;
- start and update timestamps.

The registry writes every four seconds, scans all heartbeat files every two seconds and removes records older than fifteen seconds.

**Leader election** is how the windows agree on a single **leader**: the only window that scans Cursor's files and publishes the catalog. The other windows are **followers**: they only read what the leader published. The windows never exchange messages to vote. Each window reads the same heartbeat files, sorts the instances the same way (newest extension version first, then oldest start time) and picks the first one. If that instance is itself, it acts as the leader.

Only the elected leader creates filesystem watchers and runs scans. The watchers look for changes to transcripts, plans, `state.vscdb`, its write-ahead log (the `-wal` file where SQLite appends recent changes) and its shared-memory index (`-shm`), and `workspace.json`. A single save can trigger several notifications. The extension groups them into one refresh (a technique called **debouncing**). It waits 400 ms, with a two-second maximum so constant writes cannot postpone the refresh forever. A recovery scan runs every 60 seconds by default. Even during recovery, the transcript and plan readers can reuse cached results when file size and modification time have not changed.

After a scan, the leader computes a SHA-256 hash over the sessions, plans and first 200 warnings. The extension calls that hash the catalog **revision**. Two scans with identical content produce the same revision even when their generation times differ. When a follower reloads a catalog with the same revision as the one it already displays, it does not refresh its tree. The leader writes the new catalog to a temporary file, then renames it over the shared catalog file, so followers never read half a JSON document. Followers reload the shared catalog every two seconds.

The Refresh action also follows the one-leader rule. A follower writes a small request file; the leader consumes the request and schedules the scan.

## Is the conversation still open?

A recently modified transcript does not prove that its Composer is still open. The extension separates two questions:

- **Workspace location:** current window, another tracked window or no tracked window.
- **Session lifecycle:** live, closed or unknown.

Workspace location comes directly from heartbeats. Session lifecycle needs the current Composer from each window.

### Detecting the current Composer

`CurrentSessionDetector` combines three signals:

1. a known Composer from a resume request claimed by the new window;
2. Cursor's internal `composer.getOrderedSelectedComposerIds` command;
3. a small generated Cursor hook for `sessionStart`, `beforeSubmitPrompt` and `sessionEnd`.

The internal command is not a public extension contract. The detector checks that the command exists before invoking it. When the command is absent or throws, the poll returns without a new reading.

The current detector does not clear an earlier Composer ID or `detectionAvailable` value after that failure. A command that disappears during one extension-host lifetime can therefore leave stale availability evidence until another signal changes the state.

The hook runs alongside the internal command. The extension creates a local Cursor plugin with a PowerShell command under its own global storage and registers the plugin when Cursor exposes the required API.

The generated hook stores only an extension-generated observation:

```json
{
  "schemaVersion": 1,
  "eventId": "generated-event-id",
  "eventName": "beforeSubmitPrompt",
  "conversationId": "native-composer-id",
  "workspaceRoots": ["C:\\dev\\repo"],
  "isBackgroundAgent": false,
  "observedAt": 1790841600000
}
```

The observation does not copy the prompt. The script catches every error, writes `{}` to standard output and exits with code `0`. That behavior follows the passive safety contract from [the first Cursor hooks post](/posts/2026-08-23_spying-on-cursor-hooks/): monitoring must not block or modify the agent.

The detector checks for hook observations every two seconds, even when the window is not focused. It ignores background agents, observations older than a minute and mismatched workspaces. A `sessionEnd` for the current ID clears that ID. A current-Composer ID observation remains live for 30 seconds. A focused window polls the internal command every three seconds, so successful detection renews the observation.

### Selected does not mean live

Some recognized SQLite payloads contain a selected Composer ID. Cursor persisted that value, but a stale database selection cannot prove that a window still displays the Composer.

The tree therefore shows a selected-only session as:

- lifecycle `unknown`;
- location `selected`;
- an amber outlined circle (or an amber robot for a subagent);
- evidence text `Cursor SQLite selected-composer hint`.

`selected (unconfirmed)` is an extension label, not a Cursor status.

### Closed requires negative evidence

One more problem remains: a Cursor window can be open without the extension running.

The extension ships a small Windows program, `cursor-session-window-focus.exe` (the **helper**). The helper enumerates visible top-level windows owned by `Cursor.exe` whose titles end in ` - Cursor`. The leader publishes the resulting count as machine status.

By default the leader asks the helper to `list` the windows every 30 seconds. If the helper is unavailable, the window count is reported as `unavailable`. The leader does not run `cursor --status` as a fallback.

The extension calls a session closed only when all of these conditions hold:

- the native window count is available and no older than 90 seconds;
- the native count is not greater than the number of live heartbeat records;
- every tracked window for that workspace reports that Composer detection is available;
- no fresh Composer observation identifies the session as current;
- SQLite has no selection hint for that session.

Suppose the helper finds five windows and I have four heartbeats. The missing window might contain the session I am looking for. Without a current observation or a selection hint, the dot stays gray (`unknown`).

Equal counts do not prove a one-to-one match either. And the detection flag can outlive the 30-second observation. An orange dot (`closed`) means that the checks above passed, not that Cursor reported closing the conversation.

## Focusing one Cursor window

VS Code does not provide a public, machine-wide “focus this exact window” API. Several Cursor windows can also share one process, so a process ID alone cannot identify one window. My initial idea was to use Spy++ to figure out if the window title would contain the workspace name and... it works!

![Spy++ showing a Cursor top-level window titled "chrisnas.github.io - Cursor" in the CURSOR process](spy++.png)

The extension splits the job in two: route the request to the extension instance running in the target window, then ask Windows to bring that window to the front. Windows activation is also one reason why Cursor Session Explorer runs only on Windows: the `%APPDATA%` and `%USERPROFILE%` paths, the PowerShell hook, the named pipes and the C# helper calling Win32 functions all assume Windows.

### Route the request to one extension instance

If I opened the same workspace twice, **Switch to Open Cursor Window** first asks me to choose a window. How does the extension send the request to that particular instance?

Each instance tries to start a local **named pipe** (a Windows communication channel addressed by a name). An instance that cannot start its pipe still activates but cannot receive requests through that pipe. A successful instance publishes:

- the pipe name;
- a token generated for that extension start.

A source window sends a newline-terminated JSON request to the selected instance. The request names both instances, carries the token (the target rejects a request with the wrong one) and expires after five seconds. The timeout for the whole exchange is longer (12 seconds). The pipe performs one action: ask the target extension host to focus its own Cursor window.

### Convert the target instance into a Windows handle

An **HWND** is the numeric handle that Windows assigns to one window.

The target first checks for Cursor's internal `workbench.action.focusWindow` command. When that command is unavailable or fails, the extension uses the helper (`cursor-session-window-focus.exe`).

The helper finds the HWND in two ways:

1. When the window has focus, the helper uses `GetForegroundWindow`, follows the owner chain to the top-level owner and checks that `Cursor.exe` owns the window. The extension caches that handle for later requests.
2. If there is no cached handle, the helper can enumerate visible Cursor windows. The TypeScript code searches each title for the workspace label or root folder.

The second method proceeds only when exactly one title matches. The match is still heuristic because the current comparison accepts a workspace name anywhere in the title body. One substring match can be a false positive. If two titles match, the extension refuses to choose between them.

For a valid handle, the C# helper:

- restores a minimized window;
- temporarily connects the helper thread to the foreground and target threads with `AttachThreadInput`;
- calls `BringWindowToTop`, `SetActiveWindow` and `SetForegroundWindow`;
- retries a denied activation twice;
- returns a message and any available Win32 error details when activation fails.

If the pipe route fails, the requesting window makes one direct native attempt when the title search returns a single heuristic match. The final fallback offers Cursor's standard window picker or opens a new window.

The named pipe identifies an extension instance. Finding its HWND is a separate operation. Even a handle found by title can be cached, so a successful pipe exchange alone cannot prove that Windows activated the intended window.

## Resuming a Composer needs a cross-window handoff

Opening a workspace is supported:

```ts
vscode.commands.executeCommand(
  'vscode.openFolder',
  workspaceUri,
  { forceNewWindow: true }
);
```

Selecting a local IDE Composer by ID is not supported by a public API. Cursor Session Explorer uses the private `composer.openComposer` command when `cursorSessions.experimentalIdeResume` is enabled (the default).

The challenge is timing. The source window opens a new Cursor window, but only the new window can run `composer.openComposer` in the correct workspace.

`LaunchIntentCoordinator` implements this handoff:

1. The source acquires a lock for the workspace.
2. The source writes a 90-second **launch intent**, which is a JSON request containing the workspace and native Composer ID.
3. The source calls `vscode.openFolder` with `forceNewWindow`.
4. The extension activates in the new window.
5. An activating instance other than the source finds an intent with the same workspace.
6. The first eligible instance to create an exclusive claim file wins. If two windows open for the same workspace, the winner need not be the one the source opened.
7. The winner calls `composer.openComposer` and writes a result for the source.

The source waits for the result. The target checks the selected Composer up to six times, waiting 250 ms before each check. A matching ID confirms success. If the final check can read the selection but the ID still doesn't match, the target reports failure.

## Conclusion

Back to **Fix the parser**. If the conversation is current in one of my `Atlas` windows, I can switch to that workspace. If two windows have `Atlas` open, I get to choose between them. Switching windows does not change the selected conversation. If neither window has the conversation selected, I can ask Cursor to resume it in a new window.

I started this series by [logging the events Cursor sent to a hook](/posts/2026-08-23_spying-on-cursor-hooks/). The hooks told me what the agent was doing while I was watching. The transcripts and databases let SessionViewer reconstruct what happened when I wasn't watching. Building the extension brought me back to the hooks for a question the files alone couldn't answer: **which conversation am I looking at now?**

## References

- [Cursor Session Explorer source code](https://github.com/chrisnas/CursorSessionExtension)
- [Extension activation and commands](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/extension.ts)
- [Catalog merge](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/catalog.ts)
- [Transcript reader](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/transcripts.ts)
- [SQLite reader](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/sqliteCatalog.ts)
- [Presence and leader election](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/presence.ts)
- [Workspace inference](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/workspaceInference.ts)
- [Plan ownership](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/plans.ts)
- [Native window helper](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/native/WindowFocus.cs)
- [Cross-window resume](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/launchIntent.ts)
- [Composer selection and verification](https://github.com/chrisnas/CursorSessionExtension/blob/bddc2b4d0e761a061b2a09faca789adfaebbf62c/src/cursorCompatibility.ts)
- [Part 1: Spying on Cursor](/posts/2026-08-23_spying-on-cursor-hooks/)
- [Part 2: Rebuilding the Agent conversation](/posts/2026-09-14_rebuilding-cursor-conversation/)
- [Part 3: Spying on Claude Code](/posts/2026-09-20_spying-on-claude-code-hooks/)
- [Part 4: Spying on GitHub Copilot twice](/posts/2026-09-27_spying-on-github-copilot-twice/)
- [Part 5: Beyond hooks](/posts/2026-10-09_beyond-hooks-transcript-logs/)
- [Part 6: SessionViewer and Cursor](/posts/2026-11-15_sessionviewer-and-cursor/)
- [Part 7: SessionViewer and Claude Code](/posts/2026-11-22_sessionviewer-and-claude-code/)
- [Part 8: SessionViewer and Copilot CLI](/posts/2026-12-12_sessionviewer-and-copilot-cli/)
