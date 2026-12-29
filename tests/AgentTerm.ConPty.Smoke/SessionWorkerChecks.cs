using AgentTerm.Terminal;

internal static class SessionWorkerChecks
{
    public static async Task RunAsync()
    {
        await using var busy = new TerminalSession(80, 24, TestShell.Profile);
        await using var quiet = new TerminalSession(80, 24, TestShell.Profile);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocked = busy.DispatchAsync(_ =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Worker test release missing.");
        });
        try
        {
            if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Worker did not start.");
            var first = busy.CaptureFrameAsync();
            var coalesced = busy.CaptureFrameAsync();
            if (!ReferenceEquals(first, coalesced)) throw new Exception("Pending captures did not coalesce.");
            var order = new List<int>();
            var operations = Enumerable.Range(0, 20).Select(index => busy.DispatchAsync(_ => order.Add(index))).ToArray();
            var afterCommands = busy.CaptureFrameAsync();
            if (ReferenceEquals(first, afterCommands)) throw new Exception("A command reused an older pending capture.");
            var independent = await quiet.CaptureFrameAsync().WaitAsync(TimeSpan.FromSeconds(10));
            if (independent.Frame.Cells.Length != 80 * 24) throw new Exception("Independent pane frame incomplete.");
            if (first.IsCompleted) throw new Exception("Busy pane escaped its serialized owner.");
            release.Set();
            await blocked;
            await Task.WhenAll(operations);
            var latest = await afterCommands.WaitAsync(TimeSpan.FromSeconds(10));
            if (!order.SequenceEqual(Enumerable.Range(0, 20))) throw new Exception("Session operations were reordered.");
            if (!ReferenceEquals(latest.Frame, busy.LatestFrame)) throw new Exception("Latest owned frame was not published.");
        }
        finally { release.Set(); }

        await busy.DisposeAsync();
        try { await busy.CaptureFrameAsync(); throw new Exception("Disposed session accepted capture."); }
        catch (ObjectDisposedException) { }
        try { await busy.DispatchAsync(_ => { }); throw new Exception("Disposed session accepted an operation."); }
        catch (ObjectDisposedException) { }
        await CheckCapacityAsync();
        await CheckSelectionReadOrderingAsync();
        await CheckIdleCompressionAsync();
        Console.WriteLine("Session worker checks passed. Independent panes, ordered commands, coalesced capture, publication and disposal.");
    }

    private static async Task CheckSelectionReadOrderingAsync()
    {
        await using var session = new TerminalSession(80, 24, TestShell.Profile);
        session.ProcessOutput("HELLO worker selection"u8.ToArray());
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocked = session.DispatchAsync(_ =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Selection ordering release missing.");
        });
        try
        {
            if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Selection worker did not start.");
            var selected = session.DispatchAsync(owner =>
            {
                owner.BeginSelection(0, 0);
                owner.ExtendSelection(4, 0);
                owner.EndSelection();
            });
            var rich = session.CopySelectionRichAsync();
            var exported = session.ExportHistoryAsync(TerminalExportFormat.Plain, selectionOnly: true);
            await Task.WhenAny(Task.WhenAll(rich, exported), Task.Delay(100));
            if (rich.IsCompleted || exported.IsCompleted)
                throw new Exception("A selection read bypassed the queued selection mutation.");
            release.Set();
            await blocked;
            await selected;
            var copy = await rich.WaitAsync(TimeSpan.FromSeconds(10));
            var export = await exported.WaitAsync(TimeSpan.FromSeconds(10));
            if (copy?.Text != "HELLO" || export?.Text != "HELLO")
                throw new Exception("Queued selection was not observed by rich copy and selection export.");
        }
        finally { release.Set(); }
    }

    private static async Task CheckIdleCompressionAsync()
    {
        await using var session = new TerminalSession(80, 24, TestShell.Profile);
        var lines = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("cold history compression fixture\r\n", 4000)));
        long CompressedPages() => long.Parse(System.Text.RegularExpressions.Regex.Match(session.ReadDiagnosticReport(), @"Compressed pages (\d+)").Groups[1].Value);
        var active = System.Diagnostics.Stopwatch.StartNew();
        while (active.Elapsed < TimeSpan.FromSeconds(3))
        {
            var lastOutput = System.Diagnostics.Stopwatch.StartNew();
            session.ProcessOutput(lines);
            await Task.Delay(100);
            var pages = CompressedPages();
            if (pages == 0) continue;
            if (lastOutput.Elapsed < TimeSpan.FromSeconds(2)) throw new Exception("History compressed while output was still arriving.");
            break;
        }
        var idle = System.Diagnostics.Stopwatch.StartNew();
        while (CompressedPages() == 0)
        {
            if (idle.Elapsed > TimeSpan.FromSeconds(20)) throw new Exception("History was not compressed after the session went idle.");
            await Task.Delay(100);
        }
        if (!session.ReadText().Contains("cold history compression fixture")) throw new Exception("Compression lost terminal text.");
    }

    private static async Task CheckCapacityAsync()
    {
        await using var session = new TerminalSession(80, 24, TestShell.Profile);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocked = session.DispatchAsync(_ =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Capacity test release missing.");
        });
        try
        {
            if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Capacity worker did not start.");
            var completed = 0;
            var accepted = Enumerable.Range(0, 1024).Select(_ => session.DispatchAsync(_ => completed++)).ToArray();
            try { await session.DispatchAsync(_ => completed++); throw new Exception("Full worker queue accepted an extra operation."); }
            catch (TerminalOperationQueueFullException) { }
            release.Set();
            await blocked;
            await Task.WhenAll(accepted).WaitAsync(TimeSpan.FromSeconds(10));
            if (completed != 1024) throw new Exception("Accepted operations were lost or a rejected operation executed.");
        }
        finally { release.Set(); }
    }
}
