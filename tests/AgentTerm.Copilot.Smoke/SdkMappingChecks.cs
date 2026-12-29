using System.Text.Json;
using AgentTerm.Agents;
using AgentTerm.Copilot;
using GitHub.Copilot;
using GitHub.Copilot.Rpc;
using static FakeNative;
#pragma warning disable GHCP001

static class SdkMappingChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value);

    public static async Task RunAsync()
    {
        await SessionSetupAsync();
        await PermissionsAsync();
        await QuestionsAsync();
        await ToolEventsAsync();
        await TerminalResultsAsync();
        await PendingRequestsAsync();
        await InterruptionFailureAsync();
        await FailedSubmissionAsync();
        await DisposalAsync();
        Console.WriteLine("Copilot SDK permission, question, tool, prompt and failure mapping checks passed.");
    }

    private static async Task<T> Next<T>(IAsyncEnumerator<AgentEvent> events, string message) where T : AgentEvent
    {
        bool any;
        try { any = await Within(events.MoveNextAsync().AsTask(), message + " No event arrived."); }
        catch (IOException ex) { throw new Exception(message + " The stream failed: " + ex.Message); }
        Check(any && events.Current is T, message + (any ? $" Got {events.Current}." : " The stream ended."));
        return (T)events.Current;
    }

    private static async Task SessionSetupAsync()
    {
        var native = new FakeNative();
        await using var session = await OpenAsync(native);
        var turn = Guid.NewGuid();
        await session.SubmitAsync(new(turn, "list the 界 files\nplease"));
        Check(native.Sent.SequenceEqual(["list the 界 files\nplease"]), "The submitted prompt text must be sent once, unchanged.");
        Check(native.Config.WorkingDirectory == Path.GetTempPath() && native.Config.Model == "fixture-model", "The session must open in the requested directory with the requested model.");
        Check(native.Config.AvailableTools!.Order().SequenceEqual(["ask_user", "run_in_terminal"]), "The agent must not get a tool that bypasses the user's pane.");
    }

    private static async Task PermissionsAsync()
    {
        var native = new FakeNative();
        await using var session = await OpenAsync(native);
        var events = session.Events().GetAsyncEnumerator();
        var turn = Guid.NewGuid();
        await session.SubmitAsync(new(turn, "permissions"));
        (PermissionRequest Request, string[] Shown, string? CallId)[] cases =
        [
            (new PermissionRequestShell { FullCommandText = "Remove-Item a.txt", Intention = "", Commands = [], PossiblePaths = [], PossibleUrls = [], CanOfferSessionApproval = false, HasWriteFileRedirection = false, ToolCallId = "shell" }, ["Remove-Item a.txt"], "shell"),
            (new PermissionRequestWrite { FileName = "notes.md", Diff = "+added line", Intention = "", CanOfferSessionApproval = false, ToolCallId = "write" }, ["notes.md", "+added line"], "write"),
            (new PermissionRequestRead { Path = "C:/secrets.txt", Intention = "", ToolCallId = "read" }, ["C:/secrets.txt"], "read"),
            (new PermissionRequestUrl { Url = "https://example.invalid/x", Intention = "", ToolCallId = "url" }, ["https://example.invalid/x"], "url"),
            (new PermissionRequestMcp { ServerName = "server-id", ServerDisplayName = "Tickets", ToolName = "close_ticket", ToolTitle = "", ReadOnly = false, Args = Element(new { id = 42 }), ToolCallId = "mcp" }, ["Tickets", "close_ticket", "42"], "mcp"),
            (new PermissionRequestMcp { ServerName = "server-id", ToolName = "close_ticket", ToolTitle = "", ReadOnly = false, ToolCallId = "mcp-unnamed" }, ["server-id", "close_ticket"], "mcp-unnamed"),
            (new PermissionRequestCustomTool { ToolName = "deploy", ToolDescription = "Ships it", Args = Element(new { target = "prod" }), ToolCallId = "custom" }, ["deploy", "Ships it", "prod"], "custom"),
            (new PermissionRequest { Kind = "future-kind" }, ["future-kind"], null),
        ];
        foreach (var (request, shown, callId) in cases)
            foreach (var approve in new[] { true, false })
            {
                var decision = native.AskPermission(request);
                var asked = await Next<ApprovalRequest>(events, $"A {request.Kind} permission must ask the user.");
                Check(!decision.IsCompleted, $"A {request.Kind} permission must wait for the user.");
                Check(asked.Turn == turn && asked.CallId == callId && shown.All(asked.Description.Contains), $"A {request.Kind} permission must show what it allows and name its call. Got {asked}.");
                await session.RespondAsync(new(asked.Request, approve));
                var answer = await Within(decision, $"The {request.Kind} decision must reach the SDK.");
                Check(approve ? answer is PermissionDecisionApproveOnce : answer is PermissionDecisionReject,
                    $"{(approve ? "Approving" : "Declining")} a {request.Kind} permission must {(approve ? "allow it once" : "reject it")}. The SDK got {answer.GetType().Name}.");
            }

        var first = native.AskPermission("first", "one");
        var second = native.AskPermission("second", "two");
        var firstAsked = await Next<ApprovalRequest>(events, "The first of two permissions must ask.");
        var secondAsked = await Next<ApprovalRequest>(events, "The second of two permissions must ask.");
        await session.RespondAsync(new(secondAsked.Request, true));
        Check(await Within(second, "The second answer must arrive.") is PermissionDecisionApproveOnce && !first.IsCompleted, "An answer must settle only its own permission.");
        await session.RespondAsync(new(firstAsked.Request, false));
        Check(await Within(first, "The first answer must arrive.") is PermissionDecisionReject, "Answering out of order must keep each decision with its request.");
    }

    private static async Task QuestionsAsync()
    {
        var native = new FakeNative();
        await using var session = await OpenAsync(native);
        var events = session.Events().GetAsyncEnumerator();
        await session.SubmitAsync(new(Guid.NewGuid(), "questions"));
        foreach (var (choices, allow, reply, freeform) in new (string[]?, bool?, string, bool)[]
        {
            (["one", "two"], false, "two", false),
            (["one", "two"], true, "something else", true),
            (null, null, "typed answer", true),
        })
        {
            var answer = native.AskQuestion("Which?", choices, allow);
            var asked = await Next<QuestionRequest>(events, "A question must reach the user.");
            Check(asked.Question == "Which?" && asked.Choices.SequenceEqual(choices ?? []) && asked.AllowFreeform == (allow ?? true), $"A question must keep its text, choices and free-form rule. Got {asked}.");
            await session.RespondAsync(new(asked.Request, Answer: reply));
            var response = await Within(answer, "The answer must reach the SDK.");
            Check(response.Answer == reply && response.WasFreeform == freeform, $"The SDK must get '{reply}' with free-form {freeform}. Got '{response.Answer}' with {response.WasFreeform}.");
        }
    }

    private static ToolExecutionStartEvent Started(string callId, string tool, object? arguments) =>
        new() { Data = new() { ToolCallId = callId, ToolName = tool, Arguments = arguments is null ? null : Element(arguments) } };
    private static ToolExecutionCompleteEvent Completed(string callId, bool success, string? content) =>
        new() { Data = new() { ToolCallId = callId, Success = success, Result = content is null ? null : new() { Content = content } } };

    private static async Task ToolEventsAsync()
    {
        var native = new FakeNative();
        await using var session = await OpenAsync(native);
        var events = session.Events().GetAsyncEnumerator();
        var turn = Guid.NewGuid();
        await session.SubmitAsync(new(turn, "tools"));
        var longLine = "echo " + new string('a', 200);
        native.Emit(Started("command", "run_in_terminal", new { command = longLine + "\nGet-Date", note = "private" }));
        native.Emit(Started("empty", "run_in_terminal", null));
        native.Emit(Started("other", "lookup", new { command = "private argument" }));
        var command = await Next<ToolStarted>(events, "A started command must be shown.");
        Check(command is { CallId: "command", Category: ToolCategory.Command } && command.Turn == turn && command.Detail == longLine + "\nGet-Date", $"A started command must show the full command under its call. Got {command}.");
        Check(command.Action.Length is > 5 and < 200 && longLine.StartsWith(command.Action, StringComparison.Ordinal), $"The command label must be a short start of its first line. Got {command.Action}.");
        var empty = await Next<ToolStarted>(events, "A command without arguments must be shown.");
        Check(empty is { CallId: "empty", Category: ToolCategory.Command, Detail: "", Action.Length: > 0 }, $"A command without arguments still needs a label. Got {empty}.");
        var other = await Next<ToolStarted>(events, "Another tool must be shown.");
        Check(other is { CallId: "other", Category: ToolCategory.Other, Action.Length: > 0 } && !other.ToString().Contains("private"), $"Another tool must not be shown as a command or expose its arguments. Got {other}.");

        native.Emit(Completed("other", false, "private failure"));
        native.Emit(Completed("command", true, JsonSerializer.Serialize(new TerminalExecutionResult(TerminalExecutionStatus.Completed, "command output", true, 0))));
        native.Emit(Completed("empty", false, null));
        foreach (var (callId, status, text) in new[] { ("other", WorkStatus.Failed, "failed"), ("command", WorkStatus.Succeeded, "command output"), ("empty", WorkStatus.Failed, "") })
        {
            var output = await Next<ToolOutput>(events, $"The '{callId}' call must report output.");
            Check(output.CallId == callId && output.Turn == turn && output.Text.Contains(text) && output.Text.Length > 0 && !output.Text.Contains("private"), $"The '{callId}' output must stay with its call. Got {output}.");
            var completed = await Next<ToolCompleted>(events, $"The '{callId}' call must finish.");
            Check(completed.CallId == callId && completed.Turn == turn && completed.Status == status, $"The '{callId}' call must finish as {status}. Got {completed}.");
        }
    }

    private static async Task TerminalResultsAsync()
    {
        const string truncated = "truncated", failure = "reported failure";
        var native = new FakeNative();
        var terminal = new FakeTerminal();
        await using var session = await OpenAsync(native, terminal);
        var events = session.Events().GetAsyncEnumerator();
        await session.SubmitAsync(new(Guid.NewGuid(), "results"));
        (string Name, bool Approve, TerminalExecutionResult Result, bool Success, WorkStatus Status, string[] Shown, string[] Hidden)[] cases =
        [
            ("success", true, new(TerminalExecutionStatus.Completed, "hello", true, 0, "C:/fixture"), true, WorkStatus.Succeeded, ["hello", "C:/fixture", "0"], [truncated, failure]),
            ("truncated", true, new(TerminalExecutionStatus.Completed, "tail", true, 0, Truncated: true), true, WorkStatus.Succeeded, ["tail", truncated], [failure]),
            ("nonzero", true, new(TerminalExecutionStatus.Completed, "no such file", false, 17), true, WorkStatus.Failed, ["no such file", "17", failure], [truncated]),
            ("sdk-failed", true, new(TerminalExecutionStatus.Completed, "ran", true, 0), false, WorkStatus.Failed, ["ran"], [failure]),
            ("busy", true, new(TerminalExecutionStatus.Busy), true, WorkStatus.Failed, ["busy"], [failure]),
            ("busy-explained", true, new(TerminalExecutionStatus.Busy, Message: "Finish vim first."), true, WorkStatus.Failed, ["Finish vim first."], ["was busy"]),
            ("unsupported", true, new(TerminalExecutionStatus.Unsupported), true, WorkStatus.Failed, ["could not run"], []),
            ("exited", true, new(TerminalExecutionStatus.Exited), true, WorkStatus.Failed, ["exited"], []),
            ("interrupted", true, new(TerminalExecutionStatus.Interrupted, "partial"), true, WorkStatus.Cancelled, ["partial", "Interrupted"], ["failed"]),
            ("stuck", true, new(TerminalExecutionStatus.InterruptionFailed), true, WorkStatus.Failed, ["Interruption failed"], []),
            ("declined", false, new(TerminalExecutionStatus.Completed, "must not run"), true, WorkStatus.Cancelled, ["Denied"], ["must not run"]),
        ];
        foreach (var (name, approve, result, success, status, shown, hidden) in cases)
        {
            terminal.Result = result;
            terminal.Commands.Clear();
            var run = native.RunToolJson("command " + name, name);
            var asked = await Next<ApprovalRequest>(events, $"The '{name}' command must ask before running.");
            Check(asked.CallId == name && asked.Description == "command " + name && terminal.Commands.Count == 0, $"The '{name}' approval must name its call and exact command before it runs. Got {asked}.");
            await session.RespondAsync(new(asked.Request, approve));
            var json = await Within(run, $"The '{name}' tool call must return.");
            Check(terminal.Commands.SequenceEqual(approve ? ["command " + name] : []), $"The '{name}' command must run exactly when it is approved.");
            if (approve) Check((await Next<ToolExecuting>(events, $"The '{name}' command must report that it runs.")).CallId == name, "Execution must name its call.");
            native.Emit(Started(name, "run_in_terminal", new { command = "command " + name }));
            native.Emit(Completed(name, success, json));
            await Next<ToolStarted>(events, $"The '{name}' command must start.");
            var text = (await Next<ToolOutput>(events, $"The '{name}' command must report output.")).Text;
            Check(shown.All(text.Contains) && !hidden.Any(text.Contains) && !text.Contains("outputFormat", StringComparison.OrdinalIgnoreCase), $"The '{name}' result text is wrong. Got: {text}");
            var completed = await Next<ToolCompleted>(events, $"The '{name}' command must finish.");
            Check(completed.CallId == name && completed.Status == status, $"The '{name}' command must be shown as {status}. Got {completed}.");
        }
    }

    private static async Task PendingRequestsAsync()
    {
        // The SDK blocks on these callbacks, so Stop must answer them before it can expect idle.
        var native = new FakeNative();
        await using (var session = await OpenAsync(native))
        {
            var events = session.Events().GetAsyncEnumerator();
            var turn = Guid.NewGuid();
            await session.SubmitAsync(new(turn, "stop"));
            var permission = native.AskPermission("pending", "call");
            var question = native.AskQuestion("pending?");
            await Next<ApprovalRequest>(events, "The permission must be pending.");
            await Next<QuestionRequest>(events, "The question must be pending.");
            var stop = session.InterruptAsync(turn);
            Check(await Within(permission, "Stop must decline a pending permission without waiting for native idle.") is PermissionDecisionReject, "Stop must reject a pending permission.");
            Check((await Within(question, "Stop must release a pending question without waiting for native idle.")).Answer == "", "Stop must not invent an answer.");
            native.Idle();
            await stop;
            await Next<TurnInterrupted>(events, "The stopped turn must settle.");
        }
        native = new FakeNative();
        await using (var session = await OpenAsync(native))
        {
            await session.SubmitAsync(new(Guid.NewGuid(), "delivery failure"));
            var permission = native.AskPermission("pending", "call");
            native.Delta(new string('x', AgentEventMailbox.CharacterLimit + 1));
            Check(await Within(permission, "A delivery failure must decline a pending permission without waiting for native idle.") is PermissionDecisionReject, "A delivery failure must reject a pending permission.");
            native.Idle();
        }
    }

    private static async Task InterruptionFailureAsync()
    {
        foreach (var stuck in new[] { false, true })
        {
            var native = new FakeNative();
            native.Abort = () => { native.Idle(); return Task.CompletedTask; };
            var terminal = new HeldTerminal();
            await using var session = await OpenAsync(native, terminal);
            using var release = terminal;
            var events = session.Events().GetAsyncEnumerator();
            var turn = Guid.NewGuid();
            await session.SubmitAsync(new(turn, "stop a command"));
            var run = native.RunTool("long command", "call");
            await session.RespondAsync(new((await Next<ApprovalRequest>(events, "The command must ask.")).Request, true));
            await Next<ToolExecuting>(events, "The command must run.");
            var stop = session.InterruptAsync(turn);
            await Within(terminal.Cancelled.Task.ContinueWith(_ => true), "Stop must cancel the running command.");
            terminal.Release.SetResult(new(stuck ? TerminalExecutionStatus.InterruptionFailed : TerminalExecutionStatus.Interrupted));
            await Within(stop.ContinueWith(_ => true), "Stop must finish once the command settles.");
            await run;
            if (!stuck)
            {
                await Next<TurnInterrupted>(events, "A stopped command must settle its turn.");
                await session.SubmitAsync(new(Guid.NewGuid(), "still usable"));
                Check(native.Sent.Count == 2, "A clean Stop must leave the session usable.");
                continue;
            }
            var ended = false;
            try { while (await Within(events.MoveNextAsync().AsTask(), "A command that cannot be interrupted must end the session.")) { } } catch (IOException) { ended = true; }
            Check(ended && native.Aborts == 0, "A command that cannot be interrupted must end the session, not report a clean Stop.");
            await RejectedAsync(session, native, "A session whose command could not be interrupted must be reopened.");
        }
    }

    private static async Task RejectedAsync(CopilotHarness.Session session, FakeNative native, string message)
    {
        var sent = native.Sent.Count;
        var rejected = false;
        try { await session.SubmitAsync(new(Guid.NewGuid(), "retry")); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && native.Sent.Count == sent, message);
    }

    private static async Task FailedSubmissionAsync()
    {
        var native = new FakeNative { Send = () => throw new IOException("transport closed") };
        await using var session = await OpenAsync(native);
        var events = session.Events().GetAsyncEnumerator();
        var reported = false;
        try { await session.SubmitAsync(new(Guid.NewGuid(), "lost")); } catch (IOException ex) { reported = ex.Message == "transport closed"; }
        Check(reported, "A failed submission must reach the caller.");
        native.Send = null;
        Check(await Within(native.AskPermission("late", "call"), "A permission after a failed submission must not wait.") is PermissionDecisionReject, "A permission after a failed submission must be rejected.");
        native.Idle();
        await RejectedAsync(session, native, "A failed submission must make the session unusable, even after a late idle.");
        var ended = false;
        try { while (await Within(events.MoveNextAsync().AsTask(), "A failed submission must end the event stream.")) { } } catch (IOException) { ended = true; }
        Check(ended, "A failed submission must end the event stream with an error.");
    }

    private static async Task DisposalAsync()
    {
        var native = new FakeNative();
        var session = await OpenAsync(native);
        var events = session.Events().GetAsyncEnumerator();
        await session.SubmitAsync(new(Guid.NewGuid(), "dispose"));
        var permission = native.AskPermission("pending", "call");
        await Next<ApprovalRequest>(events, "The permission must be pending.");
        await session.DisposeAsync();
        var settled = await Task.WhenAny(permission, Task.Delay(TimeSpan.FromSeconds(15))) == permission;
        Check(settled && !(permission.IsCompletedSuccessfully && permission.Result is not PermissionDecisionReject), "Closing the session must settle a pending permission without approving it.");
        Check(!await Within(events.MoveNextAsync().AsTask(), "Closing the session must end its event stream."), "A closed session must not report more events.");
        Check(native.Disposed, "Closing the session must close the SDK session.");
    }
}

sealed class FakeTerminal : IHostTerminal
{
    public TerminalExecutionResult Result = new(TerminalExecutionStatus.Completed);
    public List<string> Commands { get; } = [];
    public Task<TerminalExecutionResult> ExecuteAsync(TerminalExecutionRequest request, CancellationToken cancellationToken = default)
    {
        Commands.Add(request.Command);
        return Task.FromResult(Result);
    }
}

sealed class HeldTerminal : IHostTerminal, IDisposable
{
    public void Dispose() => Release.TrySetResult(new(TerminalExecutionStatus.Interrupted));
    internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<TerminalExecutionResult> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<TerminalExecutionResult> ExecuteAsync(TerminalExecutionRequest request, CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(() => Cancelled.TrySetResult());
        Started.SetResult();
        return await Release.Task;
    }
}
