---
title: "Athena Part 7 - Reading my mail from C# or through MCP?"
date: 2026-12-16T22:30:00.000Z
description: "If I set a breakpoint in the C# method looking for unread mail, why do I need to debug a second instance of Athena to catch the second call?"
tags: ["C#", ".NET", "WPF", "Microsoft Copilot SDK", "Athena", "MCP"]
draft: true
cover:
  image: "Search.svg"
  alt: "The two local searches return W-17, W-23 and H-04 with an empty filter. Only W-17 matches Orchid."
  relative: true
---

In the [previous post](/posts/2026-12-16_athena-006-meeting-preferences/), I made sure that my meeting preferences for the Work account were not taken into account for my Home discussions. However, when looking for a mail, I don’t necessarily remember which address I gave to the sender. I would like to look in both mailboxes.

Should I write a C# method to do the search or should I use a server implementing the Model Context Protocol (MCP)? This protocol allows an application to ask a server which functions (called tools) are available and to call one of these functions by name.

As a matter of fact, I’m going to use the **same C# method** in both cases. Follow me in the [extracts from FixtureSearch.cs](Search.cs.txt) and have a closer look at the process in which the method is called.

### How many unread mails do I have?

Click on **Providers + MCP** in the discussion window. Leave the subject empty and click on **Search + compare**. Here is part of the output of the offline example:

```text
Native IDs: W-17, W-23, H-04
MCP IDs: W-17, W-23, H-04
```

Remember the [mail about the change of starting time of the Launch check-in](/posts/2026-12-16_athena-003-who-is-calling-my-csharp-methods/)? This is `W-23`. Here are the subjects corresponding to the three identifiers:

```text
W-17   Orchid review material
W-23   Launch check-in moved
H-04   Garden club
```

The first two come from the fictional Work account and the last one from Home. The two searches are made for comparison purposes. Only the results of the first one are added to the list displayed in chronological order. I have three unread mails, not six!

Now type `Orchid` and click on **Search + compare** again. Only `W-17` is returned by both calls. Why is my garden club meeting still displayed at 14:00? The filter applies to the subject of the unread mails. Tomorrow’s three meetings are retrieved separately in C#.

### What do I mean by native?

In this example, *native* simply means that the tool is called in the process of my application (no C++ code to write). Here is the interesting part of **SearchAsync**:

```csharp
foreach (var account in new[] { DemoAccount.Work, DemoAccount.Home })
{
    var provider = new FictionalProviders(new(ToolProfile.Mail, account, day, DemoScenario.Normal));
    var messages = await provider.UnreadAsync(account, token);
    results.AddRange(messages.Where(m => m.Subject.Contains(subject, StringComparison.OrdinalIgnoreCase)));
}
```

The only parameter provided by the user is the string to look for in the subject. Neither the list of accounts nor the date is passed as a parameter of the tool. Athena uses the local date of the machine for this window (independently of the demo date selected in the discussion).

As in the [first post](/posts/2026-12-16_athena-000-copilot-sdk-in-csharp/), I’m using **CopilotTool.DefineTool** to wrap my method. However, I don’t need Copilot to figure out which method to call when I click on a button:

```csharp
var native = CopilotTool.DefineTool(SearchAsync, factoryOptions: new AIFunctionFactoryOptions { Name = Name });
var value = await native.InvokeAsync(new AIFunctionArguments { ["subject"] = subject }, token);
```

If you set a breakpoint in **SearchAsync** and start Athena under the Visual Studio debugger, you should have no problem catching this first call.

### Where is my MCP server?

The MCP client uses the standard input and output of the server process to exchange messages. This explains the name of the class wrapping the communication between the two processes: **StdioClientTransport**. Here are the first two properties I initialize to tell the client how to start the server:

```csharp
Command = Path.Combine(AppContext.BaseDirectory, "Athena.exe"),
Arguments = ["--fixture-mcp", day.DayNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)],
```

Yes, I’m starting another instance of Athena! Why don’t I get a second owl on my desktop?

Here are the first few lines of **OnStartup** in App.xaml.cs:

```csharp
base.OnStartup(e);
if (e.Args is ["--fixture-mcp", var number])
{
    _ = ServeAsync(number);
    return;
}
```

This test is made before creating a window or even checking whether another instance of Athena is already running. **ServeAsync** converts the number back to a date with **DateOnly.FromDayNumber** and calls the following method of **FixtureSearch**:

```csharp
public async Task ServeAsync()
{
    var tool = McpServerTool.Create(JsonAsync, new() { Name = Name, ReadOnly = true });
    var options = new McpServerOptions
    {
        ServerInfo = new() { Name = "athena-fixtures", Version = "1.0" },
        ToolCollection = [tool]
    };
    await using var server = McpServer.Create(new StdioServerTransport(options), options);
    await server.RunAsync();
}
```

Notice the corresponding **StdioServerTransport** passed to **McpServer.Create**. No port number and no web server to configure.

The server exposes a single tool called `search_unread`. What happened to **SearchAsync**? Here is the complete implementation of **JsonAsync**:

```csharp
private async Task<string> JsonAsync(string subject, CancellationToken token)
    => JsonSerializer.Serialize(await SearchAsync(subject, token));
```

To catch the second call to **SearchAsync**, the debugger would have to debug the child process too. The mailboxes are fictional but the second process and the MCP calls are very real.

### Did I get back the same mails?

Back in the parent process, after initializing the client, I ask the server for the list of tools (`tools/list`) and call the only one I expect to find (`tools/call`):

```csharp
var tools = await client.ListToolsAsync(cancellationToken: deadline.Token);
if (tools is not [{ Name: Name }])
    throw new InvalidDataException();
var reply = await client.CallToolAsync(Name, new Dictionary<string, object?> { ["subject"] = subject },
    cancellationToken: deadline.Token);
```

Note the two occurrences of `Name` in `{ Name: Name }`. The first one is the property of the tool returned by the server. The second one is my constant set to `"search_unread"`. The test also fails if the server returns more than one tool.

The client expects a single block of text containing the array of mails converted to JSON. After converting the text back to an array of **MailThread**, I close the client and wait for the child process to exit. Here is the test used to display “Native = MCP”:

```csharp
public bool Matches => Error is null && ExitCode == 0 && Direct.SequenceEqual(Remote);
```

Why not simply compare the two lists of identifiers? Have a look at the declaration of **MailThread**:

```csharp
internal sealed record MailThread(string Id, string Subject, string Sender, DateTime Received, string Preview);
```

Since **MailThread** is a C# `record`, **SequenceEqual** checks the values of all five properties, in the order the records were returned. Even if the two arrays are empty, I still want to know whether the server failed. One test looks for `missing` and checks that the child process exited with a return code of 0.

### One second to read three mails?

Here are the elapsed times measured during **one** run of the desktop application with an empty filter:

```text
Work + Home · native search_unread: 21.5 ms
MCP initialize → tools/list → tools/call → close: 1000.4 ms · exit 0
```

Before subtracting the two values to figure out the cost of an MCP call, have a look at the [code starting and restarting the stopwatch](Search.cs.txt). The first measurement starts before **DefineTool** and ends when I have the array of mails. The second measurement includes starting another .NET process, initializing the connection, enumerating the tools, calling the method, converting the results to and from JSON, closing the client and waiting for the process to exit.

Each comparison starts a new server. Subtracting 21.5 from 1000.4 doesn’t tell me how long a second call to an already running server would take. Neither value includes reading a real mailbox, retrieving tomorrow’s meetings or waiting for a language model to answer my question. The MCP client in this example is Athena, not a Copilot session.

### What about my own mail?

**Connect** is disabled in the demo. Starting Athena with `--providers` enables a separate read-only experiment. I have to authorize the application and explicitly select the accounts to query. The two calls to `search_unread` still use Work and Home. The results for the selected accounts go to the window, not to the child process or to a language model. The code reading these accounts was tested with simulated HTTP responses, not with anybody’s mailbox.

I only need a few properties of a message (the *metadata*), not the body. For example, with the **Mail.ReadBasic** permission, the [Microsoft Graph request](https://learn.microsoft.com/en-us/graph/api/user-list-messages?view=graph-rest-1.0) asks for `id`, `subject` and `receivedDateTime` for messages where `isRead` is false.

The story is a little bit different with Gmail. The [documentation of messages.list](https://developers.google.com/workspace/gmail/api/reference/rest/v1/users.messages/list) provides two interesting pieces of information:

* Each message in the list contains only `id` and `threadId`. Where is my subject?
* The `q` parameter used to specify a search expression is not available with the `gmail.metadata` permission.

I first ask for messages with the `UNREAD` label. For each message identifier, **GoogleMessageAsync** builds another request to get the **Subject** header and the date:

```csharp
var url = new Uri($"{Gmail}/{Uri.EscapeDataString(id)}?format=metadata&metadataHeaders=Subject&fields=id,internalDate,payload(headers)");
```

In **ProviderTests.cs**, the first page contains the identifier `m1` and the second one `m2`. The two additional requests return “Orchid” and “Garden” respectively. Four requests to find one mail! The test even checks that `orchid` doesn’t appear in the query string of **any** of the requests.

For both providers, the comparison with the subject is made in C# on the messages retrieved. Athena requests at most three pages of 20 messages each. If there is another page, the result is marked as incomplete. In other words, “no match” doesn’t necessarily mean that I don’t have such a mail.

### What if I can’t read the second page?

Another test returns a message with the subject “Orchid” on the first page of the Microsoft Graph response. The next request fails with HTTP status 429 (too many requests). Here is what the test checks:

```csharp
Assert.Contains("Rate limited", result.Warning);
var hit = Assert.Single(result.Hits);
Assert.Equal($"Microsoft/{_id:N}/Unread/one%2Ftwo", hit.Id);
Assert.Equal(8, hit.Start.Hour);
```

The first message is still there. Note that Microsoft didn’t return this long identifier. The message identifier in the test response is `one/two`. Athena replaces the slash with `%2F` and prefixes the result with the provider, the local identifier of the connection and the kind of data retrieved. As for the last line, the time returned in `receivedDateTime` was `03:00` with a five-hour offset behind UTC. This explains the 8.

### How long is tomorrow?

Mail and calendar access are checked separately. For example, if the calendar read succeeds but the mail request returns “Access denied”, Athena can still display the meetings.

For Microsoft Graph, Athena asks for the calendar entries between two dates with **calendarView**. For Google, Athena asks for the events of the primary calendar. How do I compute the end date? Add 24 hours to the starting time?

Have a look at the dates checked by the Microsoft Graph test for March 8, 2026 in New York:

```csharp
Assert.Contains("startDateTime=2026-03-08T05:00", url);
Assert.Contains("endDateTime=2026-03-09T04:00", url);
```

Only 23 hours! Daylight saving time starts that day. This explains why **SearchDay** converts each local midnight to UTC separately. The Google Calendar test uses the same day for an all-day event and checks that the duration is 23 hours.

And what about Yahoo? [Yahoo requires prior commercial approval](https://senders.yahooinc.com/developer/developer-access/) for the interfaces used to read mail (IMAP) and calendar entries (CalDAV). Approval for one doesn’t imply approval for the other. Neither is available in Athena.

You can download the [C# extracts for the two searches](Search.cs.txt). The 71 offline tests, the separate native skill catalog test and both desktop checks passed. No live mailbox, calendar or model was queried.

<!-- Pending publication: Phase007-Integration and docs/CopilotSDK.html#extensions. -->

### Next step…

I still have to click on a button to get my briefing. I would rather have Athena prepare the list for me at 8:00 AM. What happens if I open my laptop at 9:00?
