using AgentTerm.Agents;
using AgentTerm.Copilot;
using GitHub.Copilot.Rpc;
using static FakeNative;
#pragma warning disable GHCP001

static class LifecycleChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static async Task RunAsync()
    {
        await ApprovalOwnershipAsync();
        await CallbackOwnershipAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var abortEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAbort = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var native = new FakeNative
        {
            Abort = async () =>
            {
                abortEntered.TrySetResult(); await releaseAbort.Task;
                throw new IOException("Old abort failed after native idle.");
            },
        };
        await using (var session = await OpenAsync(native))
        {
            var turn = Guid.NewGuid();
            await session.SubmitAsync(new(turn, "stop"));
            var first = session.InterruptAsync(turn);
            await abortEntered.Task.WaitAsync(timeout.Token);
            var second = session.InterruptAsync(turn);
            Check(!first.IsCompleted && !second.IsCompleted, "Every Stop caller must wait for the native drain.");
            await Task.Delay(100, timeout.Token);
            Check(native.Aborts == 1, "Concurrent Stop must abort once.");
            native.Idle();
            await session.SubmitAsync(new(Guid.NewGuid(), "new turn"));
            releaseAbort.SetResult();
            await Task.WhenAll(first, second).WaitAsync(timeout.Token);
            await using var events = session.Events(timeout.Token).GetAsyncEnumerator();
            Check(await events.MoveNextAsync() && events.Current is TurnInterrupted interrupted && interrupted.Turn == turn, "Only the stopped turn is interrupted.");
            native.Idle();
            Check(await events.MoveNextAsync() && events.Current is TurnCompleted completed && completed.Turn != turn, "Old Stop cannot finish the new turn.");
        }
        abortEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        native = new FakeNative { Abort = () => { abortEntered.TrySetResult(); return Task.CompletedTask; } };
        await using (var session = await OpenAsync(native))
        {
            var turn = Guid.NewGuid();
            await session.SubmitAsync(new(turn, "error"));
            native.Error("fixture error");
            await abortEntered.Task.WaitAsync(timeout.Token);
            var rejected = false;
            try { await session.SubmitAsync(new(Guid.NewGuid(), "too early")); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Error must not admit retry before native idle.");
            await using var events = session.Events(timeout.Token).GetAsyncEnumerator();
            var pending = events.MoveNextAsync().AsTask();
            Check(!pending.IsCompleted, "Failure must remain unpublished until drained.");
            native.Idle();
            Check(await pending && events.Current is TurnFailed failed && failed.Turn == turn && failed.Message == "fixture error", "Idle publishes the retained error for its original owner.");
            var next = Guid.NewGuid();
            await session.SubmitAsync(new(next, "retry"));
            native.Idle();
            Check(await events.MoveNextAsync() && events.Current is TurnCompleted completed && completed.Turn == next, "Retry completes only on its own idle.");
        }
        native = new FakeNative();
        await using (var session = await OpenAsync(native, drainTimeout: TimeSpan.FromMilliseconds(50)))
        {
            await session.SubmitAsync(new(Guid.NewGuid(), "never idle"));
            native.Error("fixture error");
            var failed = false;
            try { await foreach (var item in session.Events(timeout.Token)) { } } catch (IOException ex) { failed = ex.Message.Contains("fixture error"); }
            Check(failed, "Missing native idle must terminate the stream within the drain bound.");
            var rejected = false;
            native.Idle();
            try { await session.SubmitAsync(new(Guid.NewGuid(), "unusable")); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Late idle cannot revive a timed-out session.");
        }
        Console.WriteLine("Copilot native error/idle, concurrent Stop and bounded drain checks passed.");
    }
    private static async Task CallbackOwnershipAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var abortEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAbort = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var native = new FakeNative { Abort = async () => { abortEntered.TrySetResult(); await releaseAbort.Task; } };
        await using (var session = await OpenAsync(native))
        {
            var turn = Guid.NewGuid();
            await session.SubmitAsync(new(turn, "stopping"));
            var stopping = session.InterruptAsync(turn);
            await abortEntered.Task.WaitAsync(timeout.Token);
            Check(await Within(native.AskPermission("late permission", "late-call"), "A permission callback after Stop must not wait.") is PermissionDecisionReject, "A permission callback after Stop declines.");
            Check((await Within(native.AskQuestion("late question", ["yes"]), "A question callback after Stop must not wait.")).Answer == "", "A question callback after Stop gets no answer.");
            releaseAbort.SetResult();
            native.Idle();
            await stopping.WaitAsync(timeout.Token);
            await using var events = session.Events(timeout.Token).GetAsyncEnumerator();
            Check(await events.MoveNextAsync() && events.Current is TurnInterrupted interrupted && interrupted.Turn == turn, "A declined late callback emits no request.");
        }
        native = new FakeNative();
        await using (var session = await OpenAsync(native))
        {
            await using var events = session.Events(timeout.Token).GetAsyncEnumerator();
            var turn = Guid.NewGuid();
            await session.SubmitAsync(new(turn, "idle with pending requests"));
            var permission = native.AskPermission("pending permission", "call");
            Check(await events.MoveNextAsync() && events.Current is ApprovalRequest approval && approval.Turn == turn && approval.CallId == "call", "Permission request names its owning turn.");
            var stale = ((ApprovalRequest)events.Current).Request;
            var question = native.AskQuestion("pending question");
            Check(await events.MoveNextAsync() && events.Current is QuestionRequest asked && asked.Turn == turn, "Question request names its owning turn.");
            native.Idle();
            Check(await Within(permission, "Native idle must settle an outstanding permission.") is PermissionDecisionReject, "Native idle declines an outstanding permission.");
            Check((await Within(question, "Native idle must settle an outstanding question.")).Answer == "", "Native idle leaves an outstanding question unanswered.");
            Check(await events.MoveNextAsync() && events.Current is TurnCompleted completed && completed.Turn == turn, "Idle completes the turn.");
            Check(await Within(native.AskPermission("after idle", "orphan"), "A permission without an active turn must not wait.") is PermissionDecisionReject
                && (await Within(native.AskQuestion("after idle"), "A question without an active turn must not wait.")).Answer == "", "A callback without an active turn declines.");
            var next = Guid.NewGuid();
            await session.SubmitAsync(new(next, "fresh turn"));
            var fresh = native.AskPermission("fresh permission", "fresh-call");
            Check(await events.MoveNextAsync() && events.Current is ApprovalRequest freshApproval && freshApproval.Turn == next && freshApproval.Turn != Guid.Empty, "No orphan request precedes the fresh turn request.");
            await session.RespondAsync(new(stale, false));
            Check(!fresh.IsCompleted, "A stale response cannot settle the fresh request.");
            await session.RespondAsync(new(((ApprovalRequest)events.Current).Request, true));
            Check(await fresh.WaitAsync(timeout.Token) is PermissionDecisionApproveOnce, "Fresh turn approval succeeds.");
            native.Idle();
            Check(await events.MoveNextAsync() && events.Current is TurnCompleted done && done.Turn == next, "Fresh turn completes on its idle.");
        }
    }
    private static FakeNative IdleOnAbort()
    {
        var native = new FakeNative();
        native.Abort = () => { native.Idle(); return Task.CompletedTask; };
        return native;
    }
    private static async Task ApprovalOwnershipAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var transition in new[] { "stop", "new-turn", "dispose" })
        {
            var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var terminal = new FakeTerminal();
            var native = IdleOnAbort();
            await using (var session = await OpenAsync(native, terminal, approvalContinuation: async () => { paused.TrySetResult(); await resume.Task; }))
            {
                var turn = Guid.NewGuid();
                await session.SubmitAsync(new(turn, "old turn"));
                var command = native.RunTool("old command", "old-call");
                await using var events = session.Events(timeout.Token).GetAsyncEnumerator();
                Check(await events.MoveNextAsync() && events.Current is ApprovalRequest, "Command requests approval before execution.");
                await session.RespondAsync(new(((ApprovalRequest)events.Current).Request, true));
                await paused.Task.WaitAsync(timeout.Token);
                if (transition == "dispose") await session.DisposeAsync();
                else
                {
                    await session.InterruptAsync(turn).WaitAsync(timeout.Token);
                    if (transition == "new-turn") await session.SubmitAsync(new(Guid.NewGuid(), "new turn"));
                }
                resume.SetResult();
                Check((await command.WaitAsync(timeout.Token)).Status == TerminalExecutionStatus.Denied && terminal.Commands.Count == 0,
                    "An approved old command cannot start after " + transition + ".");
                if (transition == "new-turn")
                {
                    var fresh = native.RunTool("fresh command", "fresh-call");
                    while (await events.MoveNextAsync() && events.Current is not ApprovalRequest) { }
                    await session.RespondAsync(new(((ApprovalRequest)events.Current).Request, true));
                    Check((await fresh.WaitAsync(timeout.Token)).Status == TerminalExecutionStatus.Completed && terminal.Commands.SequenceEqual(new[] { "fresh command" }),
                        "Rejecting a stale approval must not disable the new turn.");
                }
            }
        }
        {
            var terminal = new FakeTerminal();
            var native = IdleOnAbort();
            await using (var session = await OpenAsync(native, terminal))
            {
                var turn = Guid.NewGuid();
                await session.SubmitAsync(new(turn, "unapproved"));
                var command = native.RunTool("must not execute", "call");
                await using var events = session.Events(timeout.Token).GetAsyncEnumerator();
                Check(await events.MoveNextAsync() && events.Current is ApprovalRequest, "Approval is pending.");
                var request = (ApprovalRequest)events.Current;
                await session.InterruptAsync(turn).WaitAsync(timeout.Token);
                await session.RespondAsync(new(request.Request, true));
                Check((await command.WaitAsync(timeout.Token)).Status == TerminalExecutionStatus.Denied && terminal.Commands.Count == 0,
                    "Stop before approval rejects a later response.");
            }
        }
        {
            var terminal = new HeldTerminal();
            var abortEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var native = new FakeNative();
            native.Abort = () => { abortEntered.SetResult(); native.Idle(); return Task.CompletedTask; };
            await using (var session = await OpenAsync(native, terminal))
            {
                using var release = terminal;
                var turn = Guid.NewGuid();
                await session.SubmitAsync(new(turn, "executing"));
                var command = native.RunTool("running command", "call");
                await using var events = session.Events(timeout.Token).GetAsyncEnumerator();
                await events.MoveNextAsync();
                await session.RespondAsync(new(((ApprovalRequest)events.Current).Request, true));
                Check(await events.MoveNextAsync() && events.Current is ToolExecuting, "Approved command starts on its owning turn.");
                var stopping = session.InterruptAsync(turn);
                await terminal.Cancelled.Task.WaitAsync(timeout.Token);
                await Task.WhenAny(abortEntered.Task, Task.Delay(100));
                Check(!stopping.IsCompleted && !abortEntered.Task.IsCompleted, "Stop cancels and drains registered execution before native abort.");
                terminal.Release.SetResult(new(TerminalExecutionStatus.Interrupted));
                await stopping.WaitAsync(timeout.Token);
                Check((await command).Status == TerminalExecutionStatus.Interrupted, "Stop preserves the terminal drain result.");
            }
        }
    }
}
