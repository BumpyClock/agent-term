using AgentTerm.Agents;

static class LifecycleChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static async Task RunAsync(Func<Func<bool>, Task> wait)
    {
        var location = new AgentLocation(Path.GetTempPath());
        var harness = new LifecycleHarness();
        IHostTerminal terminal = new Terminal();
        await using (var controller = new AgentSessionController(harness, () => terminal))
        {
            var thread = Environment.CurrentManagedThreadId;
            controller.Changed += () => Check(Environment.CurrentManagedThreadId == thread, "Controller mutations must stay on the UI context.");
            await controller.SubmitAsync("first", location);
            Check(harness.DescribeCalls == 0 && harness.OpenCalls == 1, "Submission opens directly without a discovery client/model-list preflight.");
            var first = harness.Sessions.Single();
            await Task.Run(() => first.Emit(new TurnCompleted(first.Turn)));
            await wait(() => controller.CanSubmit);
            await controller.SubmitAsync("reuse", location);
            Check(harness.Sessions.Count == 1, "Same terminal and cwd reuse the conversation.");
            first.Emit(new TurnCompleted(first.Turn));
            await wait(() => controller.CanSubmit);
            terminal = new Terminal();
            await controller.SubmitAsync("replacement", location);
            Check(first.Disposed && harness.Sessions.Count == 2 && ReferenceEquals(harness.Opened?.Terminal, terminal), "Same-cwd terminal replacement must rebind tools.");
            var second = harness.Sessions.Last();
            second.StopRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task? reentrantStop = null;
            var reentered = false;
            void OnChanged()
            {
                if (controller.State != AgentState.Interrupting || reentered) return;
                reentered = true;
                reentrantStop = controller.InterruptAsync();
            }
            controller.Changed += OnChanged;
            var stop = controller.InterruptAsync();
            controller.Changed -= OnChanged;
            var repeated = controller.InterruptAsync();
            Check(second.InterruptCalls == 1, "Repeated Stop, also from a change notification, must interrupt the provider once.");
            Check(reentrantStop is not null && !stop.IsCompleted && !reentrantStop.IsCompleted && !repeated.IsCompleted, "Every Stop caller waits for the provider.");
            second.Emit(new TurnInterrupted(second.Turn));
            await wait(() => controller.CanSubmit);
            await controller.SubmitAsync("after stop", location);
            second.StopRelease.SetException(new IOException("Old interruption failed."));
            await Task.WhenAll(stop, repeated, reentrantStop!);
            Check(!second.Disposed && controller.State == AgentState.Running, "Late Stop failure must not dispose or finish the new turn.");
            second.Emit(new TurnCompleted(second.Turn));
            await wait(() => controller.CanSubmit);
            await controller.SubmitAsync("lost stream", location);
            second.Fail(new IOException("Native idle drain expired."));
            await wait(() => controller.State == AgentState.Failed);
            Check(second.Disposed, "Unusable native session must be discarded before retry admission.");
            Check(controller.Timeline.Entries.OfType<TimelineMessage>().Any(m => m.Turn == second.Turn && m.Role == MessageRole.Failure && m.Text == "Native idle drain expired."), "A lost session must tell the user why, in its own turn.");
            await controller.SubmitAsync("fresh session", location);
            Check(harness.Sessions.Count == 3, "Retry after stream failure opens a fresh provider session.");
        }
        {
            harness = new LifecycleHarness { BlockOpen = true };
            await using var controller = new AgentSessionController(harness);
            var submission = controller.SubmitAsync("must not send", location);
            await harness.Entered.Task;
            Check(controller.HasActiveTurn && controller.CanInterrupt, "Startup owns a turn and offers real cancellation before provider open completes.");
            var stop = controller.InterruptAsync();
            Check(controller.HasActiveTurn && !controller.CanInterrupt, "Stopping retains turn ownership without offering a duplicate Stop.");
            Check(!controller.CanSubmit && !await controller.SubmitAsync("too soon", location), "Stop retains admission until startup unwinds.");
            var concurrentStop = controller.InterruptAsync();
            Check(!stop.IsCompleted && !concurrentStop.IsCompleted, "Every startup Stop caller waits until startup unwinds.");
            Check(harness.StartupToken.IsCancellationRequested, "Stop cancels the active startup token.");
            harness.Release.SetResult();
            await Task.WhenAll(stop, concurrentStop);
            Check(!await submission && controller.State == AgentState.Idle, "Canceled startup returns idle without sending.");
            Check(harness.Sessions.All(s => s.Disposed && s.Turn == Guid.Empty), "Late opened sessions are discarded without submitting.");
        }
        await DirectoryChangeAsync(wait);
        await SettledRequestAsync(location, wait);
        foreach (var failSubmit in new[] { false, true })
        {
            harness = new LifecycleHarness();
            await using var controller = new AgentSessionController(harness);
            await controller.SubmitAsync("first", location);
            var session = harness.Sessions.Single();
            if (failSubmit)
            {
                session.Emit(new TurnCompleted(session.Turn));
                await wait(() => controller.CanSubmit);
            }
            session.DisposeRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool>? submission = null;
            if (failSubmit) { session.FailSubmit = true; submission = controller.SubmitAsync("failed send", location); }
            else session.Fail(new IOException("Fixture stream failed."));
            await wait(() => session.Disposing);
            try
            {
                await controller.InterruptAsync();
                Check(!controller.CanSubmit && session.InterruptCalls == 0, "Stop during failure cleanup neither interrupts a detached session nor admits retry.");
            }
            finally { session.DisposeRelease.TrySetResult(); }
            if (submission is not null) Check(!await submission, "Failed submission remains failed after cleanup.");
            await wait(() => controller.State == AgentState.Failed);
            Check(session.Disposed, "Failure cleanup completes after Stop.");
            Check(await controller.SubmitAsync("retry", location) && harness.Sessions.Count == 2, "Retry after failure cleanup opens a fresh session.");
        }
        harness = new LifecycleHarness { OpenFailure = "Sign in with the provider before using Agent mode." };
        await using (var controller = new AgentSessionController(harness))
        {
            Check(!await controller.SubmitAsync("requires login", location) && controller.State == AgentState.Failed, "Open owns availability errors after removing discovery preflight.");
            Check(controller.Timeline.Entries.OfType<TimelineMessage>().Any(m => m.Role == MessageRole.Failure && m.Text == harness.OpenFailure), "The provider's actionable startup error reaches the user.");
            Check(harness.DescribeCalls == 0 && harness.OpenCalls == 1 && harness.Sessions.Count == 0, "Unavailable startup does not discover models or retain a session.");
            harness.OpenFailure = null;
            Check(await controller.SubmitAsync("retry after login", location) && harness.OpenCalls == 2, "A failed open leaves retry available.");
        }
        var late = new FakeHarness();
        await using (var controller = new AgentSessionController(late))
        {
            var states = new List<(AgentState State, bool Request)>();
            controller.Changed += () => states.Add((controller.State, controller.Request is not null));
            await controller.SubmitAsync("stop me", location);
            var session = late.Session;
            session.StopRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var stop = controller.InterruptAsync();
            Check(controller.State == AgentState.Interrupting, "Stop publishes Interrupting before the provider drains.");
            var approval = Guid.NewGuid();
            var question = Guid.NewGuid();
            session.Emit(new TextDelta(session.Turn, "kept text"));
            session.Emit(new ApprovalRequest(session.Turn, approval, "late approval", "call"));
            session.Emit(new QuestionRequest(session.Turn, question, "late question", [], true));
            await wait(() => session.Responses.Count == 2 || controller.State != AgentState.Interrupting);
            Check(controller.State == AgentState.Interrupting && controller.Request is null && !controller.CanSubmit && !controller.CanInterrupt, "Late requests must not replace Interrupting or become actionable.");
            Check(!controller.AwaitsApproval("call"), "A declined late approval must not make its tool row claim it awaits approval.");
            Check(session.Responses.Count(r => r.Request == approval) == 1 && session.Responses.Count(r => r.Request == question) == 1, "Each late request is declined exactly once.");
            Check(session.Responses.All(r => !r.Approved && r.Answer is null), "Late requests are declined, never approved or answered.");
            Check(controller.Timeline.Entries.OfType<TimelineMessage>().Any(m => m.Role == MessageRole.Assistant && m.Text == "kept text"), "Output delivered while stopping is retained.");
            session.Emit(new TurnInterrupted(session.Turn));
            await wait(() => controller.CanSubmit);
            session.StopRelease.SetResult();
            await stop;
            Check(controller.State == AgentState.Idle && controller.Request is null && controller.CurrentTask?.LastOutcome == WorkStatus.Cancelled, "Stopped turn settles idle and cancelled.");
            Check(controller.Timeline.Entries.OfType<TimelineMessage>().Count(m => m.Role == MessageRole.Cancelled) == 1, "Stop records exactly one stopped notice.");
            Check(states.All(s => s.State is not (AgentState.WaitingForApproval or AgentState.WaitingForInput) && !s.Request), "No observer may see a late request while stopping.");
            Check(session.Responses.Count == 2, "Settling does not decline anything further.");
        }
        Console.WriteLine("Controller lifecycle and UI-context checks passed.");
        Console.WriteLine("Submission startup calls: discovery 0, open 1; availability failure and retry preserved.");
    }
    private static async Task DirectoryChangeAsync(Func<Func<bool>, Task> wait)
    {
        var harness = new LifecycleHarness();
        IHostTerminal terminal = new Terminal();
        await using var controller = new AgentSessionController(harness, () => terminal);
        var before = new AgentLocation(Path.Combine(Path.GetTempPath(), "before"));
        var after = new AgentLocation(Path.Combine(Path.GetTempPath(), "after"));
        await controller.SubmitAsync("first directory", before);
        var first = harness.Sessions.Single();
        Check(harness.Opened?.Location == before && controller.Location == before, "The first turn opens in the shell's directory.");
        first.Emit(new TurnCompleted(first.Turn));
        await wait(() => controller.CanSubmit);
        Check(await controller.SubmitAsync("second directory", after), "A turn after a directory change is admitted.");
        Check(harness.Opened?.Location == after && ReferenceEquals(harness.Opened.Terminal, terminal) && controller.Location == after, "A turn after a directory change must run in the new directory.");
        Check(first.Disposed && harness.Sessions.Count == 2 && harness.Sessions[1].Turn != Guid.Empty && first.Turn != harness.Sessions[1].Turn, "The new turn must go to the session for the new directory only.");
    }
    private static async Task SettledRequestAsync(AgentLocation location, Func<Func<bool>, Task> wait)
    {
        var harness = new FakeHarness();
        await using var controller = new AgentSessionController(harness);
        var session = harness.Session;
        await controller.SubmitAsync("ends early", location);
        var stale = new ApprovalRequest(session.Turn, Guid.NewGuid(), "stale command", "stale-call");
        session.Emit(stale);
        await wait(() => controller.Request == stale);
        session.Emit(new TurnFailed(session.Turn, "provider failed"));
        await wait(() => controller.State == AgentState.Failed);
        Check(controller.Request is null && !controller.AwaitsApproval("stale-call"), "An approval must disappear with the turn that asked for it.");
        Check(!await controller.RespondAsync(new(stale.Request, true)) && session.Responses.Count == 0, "An approval from a finished turn must not be answerable.");
        await controller.SubmitAsync("next", location);
        var fresh = new ApprovalRequest(session.Turn, Guid.NewGuid(), "fresh command");
        session.Emit(fresh);
        await wait(() => controller.State == AgentState.WaitingForApproval);
        Check(controller.Request == fresh, "The next turn must show its own approval, not a leftover one.");

        var pending = new ApprovalRequest(session.Turn, Guid.NewGuid(), "pending command", "pending-call");
        session.Emit(pending);
        await wait(() => controller.AwaitsApproval("pending-call"));
        session.StopRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = controller.InterruptAsync();
        Check(controller.State == AgentState.Interrupting && controller.Request is null && !controller.AwaitsApproval("pending-call"), "Stop must withdraw pending approvals before the provider settles.");
        Check(!await controller.RespondAsync(new(fresh.Request, true)) && session.Responses.Count == 0, "An approval must not be granted after Stop.");
        session.Emit(new TurnInterrupted(session.Turn));
        await wait(() => controller.CanSubmit);
        session.StopRelease.SetResult();
        await stop;
    }
    private sealed class Terminal : IHostTerminal
    {
        public Task<TerminalExecutionResult> ExecuteAsync(TerminalExecutionRequest request, CancellationToken cancellationToken = default) => Task.FromResult(new TerminalExecutionResult(TerminalExecutionStatus.Completed));
    }
    private sealed class LifecycleHarness : IAgentHarness
    {
        public bool BlockOpen;
        public int DescribeCalls, OpenCalls;
        public string? OpenFailure;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken StartupToken;
        public List<FakeSession> Sessions { get; } = [];
        public AgentOptions? Opened;
        public Task<HarnessDescription> DescribeAsync(AgentLocation location, CancellationToken cancellationToken = default)
        {
            DescribeCalls++;
            return Task.FromResult(new HarnessDescription(true, "fixture", []));
        }
        public async Task<IAgentSession> OpenAsync(AgentOptions options, CancellationToken cancellationToken = default)
        {
            OpenCalls++;
            if (OpenFailure is { } failure) throw new InvalidOperationException(failure);
            if (BlockOpen) { StartupToken = cancellationToken; Entered.SetResult(); await Release.Task; }
            Opened = options;
            var session = new FakeSession(); Sessions.Add(session); return session;
        }
    }
}
