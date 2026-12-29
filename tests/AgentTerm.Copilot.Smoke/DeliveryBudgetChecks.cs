using System.Text;
using AgentTerm.Agents;
using AgentTerm.Copilot;
using GitHub.Copilot.Rpc;
using static FakeNative;
#pragma warning disable GHCP001

internal static class DeliveryBudgetChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var turn = Guid.NewGuid();
        var mailbox = new AgentEventMailbox();
        const int count = 10_000;
        var chunk = new string('x', 80);
        for (var i = 0; i < count; i++) Check(mailbox.TryWrite(new TextDelta(turn, chunk)), "An ordinary burst must coalesce without overload.");
        var backlog = mailbox.Backlog;
        Check(backlog.Characters == count * chunk.Length, "Coalescing retains every character.");
        var request = new ApprovalRequest(turn, Guid.NewGuid(), "permission");
        Check(mailbox.TryWrite(request) && mailbox.TryWrite(new TextDelta(turn, "after approval")) && mailbox.TryWrite(new TurnCompleted(turn)), "Control events fit after the burst.");
        mailbox.Complete();
        var delivered = new List<AgentEvent>();
        await foreach (var item in mailbox.ReadAllAsync(timeout.Token)) delivered.Add(item);
        var approval = delivered.IndexOf(request);
        Check(approval > 0 && string.Concat(delivered.Take(approval).Cast<TextDelta>().Select(x => x.Text)) == new string('x', 800_000), "Text before approval is exact and ordered.");
        Check(delivered[approval + 1] is TextDelta { Text: "after approval" } && delivered[approval + 2] is TurnCompleted, "Batching cannot cross approval or completion.");
        Console.WriteLine($"Agent delivery burst: {count} original text events -> {backlog.Events} queued batches; {backlog.Characters} characters preserved.");
        const long applyBudget = 16 * 1024 * 1024;
        var timeline = new AgentTimeline();
        var allocationStart = GC.GetAllocatedBytesForCurrentThread();
        foreach (var item in delivered.Take(approval)) timeline.Apply(item);
        var applied = GC.GetAllocatedBytesForCurrentThread() - allocationStart;
        var shown = timeline.Entries.OfType<TimelineMessage>().Single().Text;
        Check(shown.Length <= AgentTimeline.TextLimit && shown.StartsWith("[Earlier text omitted]", StringComparison.Ordinal) && shown.EndsWith(new string('x', 4096), StringComparison.Ordinal), "A long reply keeps its newest text and marks the omission.");
        Check(applied < applyBudget, $"Showing an 800,000 character burst must allocate less than {applyBudget:N0} bytes, got {applied:N0}.");
        Console.WriteLine($"Timeline application allocation for the burst: {applied:N0} bytes.");
        await BudgetRecoveryAsync(turn);

        // Count and byte bounds are independent. Oversized individual events must not enter the queue.
        mailbox = new AgentEventMailbox();
        Check(!mailbox.TryWrite(new TextDelta(turn, new string('x', AgentEventMailbox.CharacterLimit + 1))) && mailbox.Backlog == (0, 0), "Oversized event is rejected before retaining it.");
        for (var i = 0; i < AgentEventMailbox.EventLimit; i++) Check(mailbox.TryWrite(new ToolExecuting(turn, i.ToString())), "Events within the count budget are accepted.");
        Check(!mailbox.TryWrite(new TurnCompleted(turn)) && mailbox.Backlog.Events == AgentEventMailbox.EventLimit, "Non-text events cannot exceed the count budget.");

        var native = new FakeNative();
        await using (var session = await OpenAsync(native))
        {
            await session.SubmitAsync(new(turn, "Unicode"));
            native.Final("final only", "one");
            native.Delta("a\ud83e");
            native.Delta("\udd89");
            native.Final("a🦉 tail");
            native.Final("a🦉 tail");
            native.Final("revised 🦉");
            native.Idle();
            await using var events = session.Events(timeout.Token).GetAsyncEnumerator();
            var output = new StringBuilder();
            while (await events.MoveNextAsync() && events.Current is TextDelta text) output.Append(text.Text);
            Check(output.ToString() == "final onlya🦉 tail\n[Final response differs from streamed text]\nrevised 🦉", "Reconciliation preserves a separate final-only message, split surrogates, suffixes, repeated finals and differing finals.");
            Check(events.Current is TurnCompleted, "Reconciliation preserves idle completion.");
        }

        var abortEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = new FakeNative();
        busy.Abort = () => { abortEntered.TrySetResult(); busy.Idle(); return Task.CompletedTask; };
        await using (var overloaded = await OpenAsync(busy))
        {
            await overloaded.SubmitAsync(new(turn, "overflow"));
            busy.Delta("accepted prefix");
            var permission = busy.AskPermission("pending approval", "call");
            busy.Delta(new string('x', AgentEventMailbox.CharacterLimit + 1));
            Check(await permission.WaitAsync(timeout.Token) is PermissionDecisionReject, "Overflow declines pending approval without blocking SDK callbacks.");
            await abortEntered.Task.WaitAsync(timeout.Token);
            var items = new List<AgentEvent>();
            var failed = false;
            try { await foreach (var item in overloaded.Events(timeout.Token)) items.Add(item); }
            catch (IOException ex) { failed = ex.Message.Contains("pending event budget", StringComparison.Ordinal); }
            Check(failed && items is [TextDelta { Text: "accepted prefix" }, ApprovalRequest], "Accepted events drain in order before explicit overload failure.");
            var rejected = false;
            try { await overloaded.SubmitAsync(new(Guid.NewGuid(), "retry")); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Overload cannot revive on late idle.");
        }

        var chatty = new FakeNative();
        chatty.Abort = () => { chatty.Idle(); return Task.CompletedTask; };
        await using (var responses = await OpenAsync(chatty))
        {
            await responses.SubmitAsync(new(turn, "response count"));
            for (var i = 0; i <= CopilotHarness.Session.ReconciliationLimit; i++) chatty.Final("", i.ToString());
            var failed = false;
            try { await foreach (var item in responses.Events(timeout.Token)) { } }
            catch (IOException ex) { failed = ex.Message.Contains("response count budget", StringComparison.Ordinal); }
            Check(failed, "Finalized response metadata is bounded even with a fast consumer.");
        }

        MeasureReconciliationAllocation();
        await OverflowDuringExecutionAsync(timeout.Token);
        Console.WriteLine("Agent delivery budgets, overload failure/approval ordering, and Unicode reconciliation checks passed.");
    }

    private static async Task OverflowDuringExecutionAsync(CancellationToken cancellation)
    {
        var terminal = new HeldTerminal();
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var native = new FakeNative { Abort = () => { aborted.TrySetResult(); return Task.CompletedTask; } };
        await using var session = await OpenAsync(native, terminal);
        using var release = terminal;
        await session.SubmitAsync(new(Guid.NewGuid(), "owned execution"));
        var execution = native.RunTool("owned command", "call");
        await using var events = session.Events(cancellation).GetAsyncEnumerator();
        Check(await events.MoveNextAsync() && events.Current is ApprovalRequest, "Execution first requests permission.");
        await session.RespondAsync(new(((ApprovalRequest)events.Current).Request, Approved: true));
        await terminal.Started.Task.WaitAsync(cancellation);
        native.Delta(new string('x', AgentEventMailbox.CharacterLimit + 1));
        await terminal.Cancelled.Task.WaitAsync(cancellation);
        await Task.WhenAny(aborted.Task, Task.Delay(100, cancellation));
        Check(!aborted.Task.IsCompleted, "Overflow must not abort the turn while its command still owns the terminal.");
        var disposal = session.DisposeAsync().AsTask();
        await Task.WhenAny(disposal, Task.Delay(100, cancellation));
        Check(!disposal.IsCompleted && !native.Disposed, "Closing the session must wait for the command that still owns the terminal.");
        terminal.Release.SetResult(new(TerminalExecutionStatus.Interrupted));
        Check((await execution.WaitAsync(cancellation)).Status == TerminalExecutionStatus.Interrupted, "Owned execution reports its interruption.");
        await disposal.WaitAsync(cancellation);
    }

    private static async Task BudgetRecoveryAsync(Guid turn)
    {
        var mailbox = new AgentEventMailbox();
        var events = mailbox.ReadAllAsync(default).GetAsyncEnumerator();
        var chunk = new string('y', 1000);
        for (var round = 0; round < 40; round++)
        {
            for (var i = 0; i < 100; i++) Check(mailbox.TryWrite(new TextDelta(turn, chunk)), $"Read text must return its budget. Refused in round {round}.");
            var read = 0;
            while (read < 100 * chunk.Length)
                read += ((TextDelta)await Within(NextAsync(), $"Text written after the queue emptied must be delivered. Got {read} characters in round {round}.")).Text.Length;
        }
        var parked = await Within(Task.Factory.StartNew(() => events.MoveNextAsync().AsTask()), "Reading an empty queue must not block the reader.");
        mailbox.Complete();
        Check(!await Within(parked, "Completion must wake a waiting reader."), "An empty, completed queue has nothing to deliver.");
        async Task<AgentEvent> NextAsync() { Check(await events.MoveNextAsync(), "The stream must stay open."); return events.Current; }
    }

    private static void MeasureReconciliationAllocation()
    {
        const long budget = 64 * 1024;
        var chunk = new string('x', 4096);
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var current = new ResponseReconciliation();
        for (var i = 0; i < 1024; i++) current.Append(chunk);
        var used = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(used < budget, $"Tracking a 4 Mi character reply must allocate less than {budget:N0} bytes, got {used:N0}.");
        var full = new string('x', 1024 * chunk.Length);
        Check(current.IsPrefixOf(full + "!") && !current.IsPrefixOf("y" + full[1..]), "Tracking must still tell a continuation from a different reply.");
        Console.WriteLine($"Response reconciliation append allocation: {used:N0} bytes. Native hash state not included.");
    }
}
