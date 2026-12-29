using AgentTerm.Agents;

static class TimelineChecks
{
    public static void Run()
    {
        var timeline = new AgentTimeline();
        var turn = Guid.NewGuid();
        timeline.Message(turn, MessageRole.User, "bounded calls");
        for (var i = 0; i < 300; i++)
        {
            timeline.Apply(new ToolStarted(turn, i.ToString(), "fixture", ToolCategory.Command, "command " + i, "command " + i));
            timeline.Apply(new ToolOutput(turn, i.ToString(), new string('x', 20000) + "end of " + i));
            timeline.Apply(new ToolCompleted(turn, i.ToString(), WorkStatus.Succeeded));
        }
        var groups = timeline.Entries.OfType<TimelineWorkGroup>().ToArray();
        var kept = groups.SelectMany(g => g.Tools).Select(t => int.Parse(t.CallId)).ToArray();
        Check(groups.All(group => group.Tools.Count <= 64), "A work group may hold at most 64 calls.");
        Check(timeline.HasTrimmed && kept.Length is >= 64 and <= 256, $"A long turn must keep 64 to 256 calls and mark trimming. Kept {kept.Length}, trimmed {timeline.HasTrimmed}.");
        Check(kept.SequenceEqual(Enumerable.Range(300 - kept.Length, kept.Length)), "The newest calls are kept, in order");
        Check(groups.SelectMany(g => g.Tools).All(t => t.Output.Length <= AgentTimeline.TextLimit && t.Output.StartsWith("[Earlier text omitted]", StringComparison.Ordinal) && t.Output.EndsWith("end of " + t.CallId, StringComparison.Ordinal)), "Long output keeps its newest text within the limit and marks the omission");
        timeline.Apply(new ToolOutput(turn, "0", "late old output"));
        Check(!groups.SelectMany(g => g.Tools).Any(t => t.Output.Contains("late old output")), "Trimmed call output cannot overwrite retained calls");
        var next = Guid.NewGuid();
        timeline.Message(next, MessageRole.User, "next turn");
        timeline.Apply(new ToolStarted(next, "0", "fixture", ToolCategory.Command, "next", "next"));
        timeline.Apply(new ToolCompleted(next, "0", WorkStatus.Cancelled));
        Check(timeline.Entries.OfType<TimelineMessage>().Any(m => m.Role == MessageRole.Cancelled), "Cancellation stays visible outside the group and distinct from failure");
        timeline.Apply(new ReasoningSummary(next, "A public harness summary"));
        var thinking = timeline.Entries.OfType<TimelineWorkGroup>().Last();
        thinking.Expanded = true;
        timeline.Apply(new ReasoningSummary(next, "Updated public summary"));
        Check(thinking.Expanded && thinking.Reasoning == "Updated public summary", "Supported summaries preserve expansion without inventing reasoning");

        var blank = Guid.NewGuid();
        timeline.Message(blank, MessageRole.User, "blank replies");
        var before = timeline.Entries.Count;
        timeline.Apply(new TextDelta(blank, ""));
        timeline.Apply(new TextDelta(blank, " \n"));
        Check(timeline.Entries.Count == before, "Blank assistant text creates no reply row");
        timeline.Apply(new TextDelta(blank, "real reply"));
        timeline.Apply(new TextDelta(blank, "\n"));
        Check(timeline.Entries.Last() is TimelineMessage { Role: MessageRole.Assistant, Text: " \nreal reply\n" }, "Whitespace inside a streaming reply is kept");
        timeline.Apply(new ToolStarted(blank, "late", "fixture", ToolCategory.Command, "late", "late"));
        timeline.Apply(new TextDelta(blank, "    "));
        timeline.Apply(new ToolStarted(blank, "boundary", "fixture", ToolCategory.Command, "boundary", "boundary"));
        timeline.Apply(new TextDelta(blank, "after boundary"));
        Check(timeline.Entries.Last() is TimelineMessage { Text: "after boundary" }, "Blank-only tool-boundary content is not prepended to a later reply");
        timeline.Apply(new ToolExecuting(blank, "missing"));
        var late = timeline.Entries.OfType<TimelineWorkGroup>().Last();
        Check(late.Summary == "Pending boundary" && !late.Tools[0].Executing, "Execution for another call does not mark this one");
        var priority = new AgentTimeline();
        priority.Apply(new ToolStarted(blank, "late", "fixture", ToolCategory.Command, "late", "late"));
        priority.Apply(new ToolExecuting(blank, "late"));
        priority.Apply(new ToolStarted(blank, "queued", "fixture", ToolCategory.Command, "queued", "queued"));
        var priorityGroup = priority.Entries.OfType<TimelineWorkGroup>().Last();
        Check(priorityGroup.Summary == "Running late", "An executing call takes priority over a newer pending call");
        priority.Apply(new ToolCompleted(blank, "late", WorkStatus.Succeeded));
        Check(priorityGroup.Summary == "Pending queued", "Pending calls remain visible after execution finishes");
        ChangeNotifications();
        SettleOneTurn();
    }

    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    private static void ChangeNotifications()
    {
        var timeline = new AgentTimeline();
        var turn = Guid.NewGuid();
        timeline.Apply(new ToolStarted(turn, "one", "fixture", ToolCategory.Command, "one", "one"));
        var group = timeline.Entries.OfType<TimelineWorkGroup>().Single();
        void Redraws(string change, bool expected, Action apply)
        {
            var before = group.Revision;
            apply();
            Check(group.Revision != before == expected, $"{change} must {(expected ? "" : "not ")}redraw the work row.");
        }
        Redraws("A second call", true, () => timeline.Apply(new ToolStarted(turn, "two", "fixture", ToolCategory.Command, "two", "two")));
        Redraws("A repeated start", false, () => timeline.Apply(new ToolStarted(turn, "two", "fixture", ToolCategory.Command, "two", "two")));
        Redraws("Execution", true, () => timeline.Apply(new ToolExecuting(turn, "one")));
        Redraws("Output", true, () => timeline.Apply(new ToolOutput(turn, "one", "text")));
        Redraws("Completion", true, () => timeline.Apply(new ToolCompleted(turn, "one", WorkStatus.Succeeded)));
        Redraws("A reasoning summary", true, () => timeline.Apply(new ReasoningSummary(turn, "summary")));
        Redraws("The same reasoning summary", false, () => timeline.Apply(new ReasoningSummary(turn, "summary")));
        Redraws("Another turn's output", false, () => timeline.Apply(new ToolOutput(Guid.NewGuid(), "two", "text")));
        Redraws("Settling a turn with a running call", true, () => timeline.Settle(turn));
        Check(group.Tools is [{ Status: WorkStatus.Succeeded }, { Status: WorkStatus.Cancelled }], "Settling cancels only the call that was still running");
    }

    private static void SettleOneTurn()
    {
        var timeline = new AgentTimeline();
        var ended = Guid.NewGuid();
        var other = Guid.NewGuid();
        timeline.Apply(new ToolStarted(ended, "call", "fixture", ToolCategory.Command, "ended", "ended"));
        timeline.Apply(new ToolStarted(other, "call", "fixture", ToolCategory.Command, "other", "other"));
        timeline.Settle(ended);
        var groups = timeline.Entries.OfType<TimelineWorkGroup>().ToArray();
        Check(groups.Single(g => g.Turn == ended).Tools[0].Status == WorkStatus.Cancelled, "Ending a turn cancels its running call");
        Check(groups.Single(g => g.Turn == other).Active, "Ending one turn must not cancel another turn's call");
    }
}

static class TaskChecks
{
    public static async Task RunAsync(Func<AgentSessionController> create, AgentLocation location, Func<Func<bool>, Task> wait)
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception("Tasks: " + message); }
        await using var controller = create();
        var first = controller.BeginTask();
        Check(first.Title == "" && controller.CurrentTask == first, "bare /agent opens an empty task");
        Check(await controller.SubmitAsync("size of downloads" + (char)10 + "details", location), "first request");
        Check(first.Title == "size of downloads" && first.Turns.Count == 1 && controller.RunningTask == first, "title is the first request line");
        Check(controller.Timeline.Entries.OfType<TimelineMessage>().Any(m => m.Role == MessageRole.User && first.Contains(m.Turn)), "the request renders in its task");
        Check(!await controller.SubmitAsync("busy", location), "no second turn while running");
        await controller.InterruptAsync();
        await wait(() => controller.State == AgentState.Idle);
        var second = controller.BeginTask();
        controller.ActivateTask(first);
        Check(controller.CurrentTask == first, "reopening a card routes follow-ups to that task");
        Check(controller.Tasks.SequenceEqual([first, second]), "tasks keep invocation order");
        for (var i = 0; i < AgentSessionController.TaskLimit + 3; i++) controller.BeginTask();
        Check(controller.Tasks.Count == AgentSessionController.TaskLimit && !controller.Tasks.Contains(first), "task history is bounded");
        await RequestOwnershipAsync(location, wait);
    }

    /// <summary>A request is actionable only in the task that owns its turn, even when that task is not the newest or the one being viewed.</summary>
    private static async Task RequestOwnershipAsync(AgentLocation location, Func<Func<bool>, Task> wait)
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception("Request ownership: " + message); }
        var harness = new FakeHarness();
        await using var controller = new AgentSessionController(harness);
        var session = harness.Session;
        async Task CompleteAsync(string text)
        {
            Check(await controller.SubmitAsync(text, location), "submit " + text);
            session.Emit(new TurnCompleted(session.Turn));
            await wait(() => controller.State == AgentState.Idle);
        }
        var a = controller.BeginTask();
        await CompleteAsync("task a");
        var b = controller.BeginTask();
        await CompleteAsync("task b");
        controller.ActivateTask(a);
        Check(await controller.SubmitAsync("task a follow up", location), "submit follow up in a");
        var turn = session.Turn;
        Check(a.Contains(turn) && !b.Contains(turn) && controller.RunningTask == a, "the follow up belongs to the older task");
        controller.ActivateTask(b);
        var approval = new ApprovalRequest(turn, Guid.NewGuid(), "Write-Output owned");
        session.Emit(approval);
        await wait(() => controller.Request == approval);
        Check(controller.CurrentTask == b, "an arriving request does not switch the viewed task");
        Check(controller.RequestFor(a) == approval, "the owning task can act on its request");
        Check(controller.RequestFor(b) is null, "a viewed task that does not own the turn cannot act on the request");
        Check(controller.RequestFor(null) is null, "no task view means no actionable request");
        Check(await controller.RespondAsync(new(approval.Request, true)) && session.Response == new AgentResponse(approval.Request, true), "the owner's answer reaches the provider with its id");
        var question = new QuestionRequest(turn, Guid.NewGuid(), "Pick", [], true);
        session.Emit(question);
        await wait(() => controller.Request == question);
        Check(controller.RequestFor(b) is null && controller.RequestFor(a) == question, "a freeform question follows the same ownership");
    }
}
