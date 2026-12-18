using Microsoft.Copilot;
using PermissionDecision = Microsoft.Copilot.Rpc.PermissionDecision;
using Microsoft.Extensions.AI;

await new MeetingBriefing().RunAsync();

public sealed class MeetingBriefing
{
    private const string ToolName = "tomorrow_meetings";

    public async Task RunAsync()
    {
        var home = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "Athena", "Guide");
        Directory.CreateDirectory(home);
        await using var client = new CopilotClient(new CopilotClientOptions
        {
            Mode = CopilotClientMode.Empty,
            Runtime = RuntimeConnection.ForInProcess(baseDirectory: home)
        });
        await client.StartAsync();
        if (!(await client.GetAuthStatusAsync()).IsAuthenticated)
        {
            Console.Error.WriteLine("Sign in to Copilot for this runtime first.");
            return;
        }

        var meetings = CopilotTool.DefineTool(
            () => new[] { new { Time = "09:30", Subject = "Orchid design review" } },
            toolOptions: new CopilotToolOptions { SkipPermission = false },
            factoryOptions: new AIFunctionFactoryOptions
            {
                Name = ToolName, Description = "Read tomorrow's fictional meetings."
            });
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
        using var trace = session.On<ToolExecutionStartEvent>(e =>
            Console.WriteLine($"Requested: {e.Data.ToolName}"));
        var reply = await session.SendAndWaitAsync(
            "Prepare me for tomorrow’s meetings. Use tomorrow_meetings. " +
            "If unavailable, say so instead of inventing a meeting.");
        Console.WriteLine(reply?.Data.Content ?? "No final message.");
    }

#pragma warning disable MCPSDK001 // The typed RPC decision is experimental.
    private Task<PermissionDecision> DecideAsync(
        PermissionRequest request, PermissionInvocation invocation)
    {
        if (invocation.ManagedSettingsEnabled || request.ManagedApprovalRequired is true)
            return Task.FromResult(PermissionDecision.UserNotAvailable());

        return Task.FromResult(request is PermissionRequestCustomTool { ToolName: ToolName }
            ? PermissionDecision.ApproveOnce()
            : PermissionDecision.Reject("Only the demo calendar is available."));
    }
#pragma warning restore MCPSDK001
}
