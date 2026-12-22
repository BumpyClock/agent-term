using AgentTerm.Agents;
using AgentTerm.Terminal;
using AgentTerm_App;

internal static class PreviewRowChecks
{
    internal static void Run()
    {
        var now = DateTimeOffset.UtcNow;
        var preview = new PanePreview("PowerShell", now.AddSeconds(-1));
        var inferred = new InferredProgress("Fetching 5/10", 50, now.AddSeconds(30));
        var signals = new TerminalActivity([], "⠹ Download", inferred, false);
        var working = new ProgramStatus("", ProgramState.Working, null, 42, "claude-code", null, null, "Checking files", now);
        var blocked = working with { Id = "@agent", State = ProgramState.Blocked, Title = "Check\u202e tests", Kind = "permission", Message = null };
        PreviewRow? Row(int seconds = 0) => preview.Read(2, 3, null, now.AddSeconds(seconds));

        Check(Row() is null, "Idle panes must leave the normal thumbnail available.");
        preview.UpdateTerminal(signals);
        Check(Row() == new PreviewRow(2, 3, PreviewState.Working, "Download", "Fetching 5/10", 50, now.AddSeconds(30)),
            "Matched progress must use the pane label, matched line, and actual expiry.");
        Check(Row(30) is null, "An expired match must disappear without any more output.");
        preview.UpdateProgress((TerminalProgressState.Indeterminate, 0));
        Check(Row() is { State: PreviewState.Working, Percent: null, Detail: "" }, "Indeterminate progress has no percentage.");
        preview.UpdateProgress((TerminalProgressState.Pause, 75));
        Check(Row() is { State: PreviewState.Paused, Percent: 75 }, "Reported progress outranks matched progress.");
        preview.UpdateTerminal(signals with { Reports = [working] });
        Check(Row() is { Name: "Claude Code", State: PreviewState.Working, Detail: "Checking files", Percent: 42 },
            "The active report owns the row, including its own percentage.");
        Check(preview.Read(2, 3, blocked, now) is { State: PreviewState.Blocked, Name: "Check tests", Status: "Approval needed", Detail: "" },
            "A blocked turn must win over working reports and retain the reason.");
        var question = blocked with { Kind = "question", Message = "Which package?" };
        Check(preview.Read(2, 3, question, now) is { Status: "Answer needed", Detail: "Which package?" },
            "The request type must stay separate from the private question.");
        preview.UpdateTerminal(new([], "", null, false));
        preview.UpdateProgress((TerminalProgressState.Set, 100));
        Check(Row() is { Name: "PowerShell", State: PreviewState.Working, Percent: 100 }, "100% does not confirm success.");
        preview.UpdateProgress(null);
        Check(Row() is null, "Clearing progress or resetting a working session must not claim success.");
        var failed = working with { State = ProgramState.Error, Progress = null, Id = "failed" };
        preview.UpdateTerminal(new([working, failed], "", null, false));
        Check(Row() is { State: PreviewState.Error } && Row(10) is { State: PreviewState.Working },
            "A fresh error outranks ongoing work until its result expires.");

        var done = working with { State = ProgramState.Done, IsActive = false, UpdatedAt = now.AddSeconds(1) };
        preview.UpdateTerminal(new([done], "", null, false));
        Check(Row(10) is { State: PreviewState.Done } && Row(11) is null, "The prompt must not extend a result's ten-second lifetime.");
        preview.UpdateTerminal(new([done], "", null, true));
        preview.UpdateTerminal(new([done], "", null, false));
        Check(Row(2) is null, "Starting a new command must retire the previous outcome permanently.");
        var latest = done with { Id = "child", UpdatedAt = now.AddSeconds(2) };
        preview.UpdateTerminal(new([done, latest], "", null, false));
        Check(Row(2) is { State: PreviewState.Done }, "The latest report supplies the result.");
        preview.UpdateTerminal(new([done], "", null, false));
        Check(Row(3) is null, "Clearing a child report retires its result even when its parent remains.");
        var history = new PanePreview("PowerShell", now.AddSeconds(2));
        history.UpdateTerminal(new([done], "", null, false));
        Check(history.Read(1, 1, null, now.AddSeconds(3)) is null, "Enabling previews must not replay old results.");
        var nextCommand = new PanePreview("PowerShell", now);
        nextCommand.UpdateTerminal(new([done], "", null, true));
        Check(nextCommand.Read(1, 1, null, now.AddSeconds(2)) is null, "Results first seen during the next command are already stale.");
        preview.UpdateAgent("Fix tests", WorkStatus.Cancelled, now);
        Check(Row() is { State: PreviewState.Stopped } && Row(10) is null, "An interrupted turn must appear briefly as stopped.");
        preview.UpdateAgent("Fix tests", WorkStatus.Failed, now);
        Check(Row() is { State: PreviewState.Error }, "A failed turn must show an error.");
        preview.UpdateAgent("Fix tests", WorkStatus.Succeeded, now);
        preview.UpdateTerminal(new([], "", null, false));
        Check(Row() is { State: PreviewState.Done, Name: "Fix tests" } && Row(10) is null, "Only confirmed success should show Done.");
        Console.WriteLine("Taskbar pane preview checks passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
