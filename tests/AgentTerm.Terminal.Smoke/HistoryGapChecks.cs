using System.Diagnostics;
using System.Text;
using AgentTerm.Terminal;

// Search highlights, exact-case search, semantic command output, screen-versus-transcript capture, and async export.
internal static class HistoryGapChecks
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    public static void Run()
    {
        Console.WriteLine("libghostty-vt " + GhosttyTerminal.NativeVersion);
        Highlights();
        SemanticOutput();
        FencedOutput();
        if (OperatingSystem.IsWindows()) SessionChecksAsync().GetAwaiter().GetResult();
        Console.WriteLine("History gap checks passed.");
    }

    private static string CellsText(TerminalFrame frame, TerminalSearchSpan span) =>
        string.Concat(Enumerable.Range(span.StartColumn, span.EndColumn - span.StartColumn + 1).Select(c => frame.Cells[span.Row * frame.Columns + c].Text));

    private static void Highlights()
    {
        using var terminal = new GhosttyTerminal(12, 4);
        terminal.Write(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 30).Select(i => i % 3 == 0 ? $"row{i:D2} FOO\r\n" : $"row{i:D2} foo\r\n")) + "tail xxxxxfo"));
        terminal.Write("o"u8);
        Check(terminal.Find("foo", false), "Fixture needs a match.");
        var frame = terminal.ReadFrame();
        var highlights = terminal.PrepareSearchHighlightsSynchronously()!;
        Check(highlights.ContentVersion == frame.ContentVersion && highlights.ViewportOffset == frame.Viewport.Offset, "Highlights describe the captured viewport.");
        TerminalSearchSpan[] visible = [new(0, 6, 8, false), new(1, 6, 8, false), new(2, 10, 11, true), new(3, 0, 0, true)];
        Check(highlights.Spans.SequenceEqual(visible), "Every visible match highlights its exact cells, one span per wrapped row: " + string.Join(", ", highlights.Spans));
        Check(terminal.ReadSelectionText() == "foo", "The current match is selected.");
        Check(ReferenceEquals(highlights, terminal.PrepareSearchHighlightsSynchronously()), "Unchanged state reuses the highlight snapshot.");

        terminal.ScrollTo(0);
        var top = terminal.ReadFrame();
        var scrolled = terminal.PrepareSearchHighlightsSynchronously()!;
        Check(scrolled.ViewportOffset == 0 && scrolled.Spans.Length > 0 && scrolled.Spans.All(s => CellsText(top, s).Equals("foo", StringComparison.OrdinalIgnoreCase)),
            "A viewport shift re-derives highlights for the new rows.");

        terminal.PrepareSearch("FOO", true);
        var exact = terminal.PrepareSearchHighlightsSynchronously()!;
        Check(exact.Spans.Length > 0 && exact.Spans.All(s => CellsText(top, s) == "FOO"), "Match case highlights only exact-case matches.");
        terminal.PrepareSearch("", false);
        Check(terminal.PrepareSearchHighlightsSynchronously() is null, "Clearing the query removes highlights.");

    }

    private static async Task LiveWrappedHighlightAsync()
    {
        await using var session = new TerminalSession(12, 4);
        session.ProcessOutput("foo\r\ntail xxxxxfoo"u8.ToArray());
        Check((await session.FindAsync("foo", false)).Found, "Live highlight fixture needs a match.");
        var spans = (await SearchFrameChecks.ReadHighlightedFrameAsync(session)).SearchHighlights!.Spans;
        Check(spans.SequenceEqual([new(0, 0, 2, false), new(1, 10, 11, true), new(2, 0, 0, true)]),
            "A live pane must highlight every cell of a soft-wrapped match: " + string.Join(", ", spans));
    }

    private static async Task ScrollingAsync()
    {
        await using var session = new TerminalSession(20, 4);
        session.ProcessOutput(Encoding.UTF8.GetBytes(string.Join("\r\n", Enumerable.Range(0, 30).Select(i => $"line{i:D2}"))));
        Check(TopRow() == "line26", $"A pane starts at its newest output, got <{TopRow()}>.");
        session.ScrollLines(-5);
        Check(TopRow() == "line21", $"Scrolling back five lines must move five lines, got <{TopRow()}>.");
        session.ScrollLines(3);
        Check(TopRow() == "line24", $"Scrolling forward three lines must move three lines, got <{TopRow()}>.");

        string TopRow()
        {
            var frame = session.ReadFrame();
            return string.Concat(frame.Cells.Take(frame.Columns).Select(cell => cell.Text)).TrimEnd();
        }
    }

    private static void SemanticOutput()
    {
        using var terminal = new GhosttyTerminal(30, 8);
        terminal.Write("\u001b]133;A\a$ \u001b]133;B\aecho\r\n\u001b]133;C\aout one\r\nout two\r\n\u001b]133;D;0\a\u001b]133;A\a$ "u8);
        var frame = terminal.ReadFrame();
        var outputRow = frame.Viewport.Offset + 1;
        Check(terminal.ReadCommandOutput(outputRow, 3) == "out one\nout two", "Semantic output text: <" + terminal.ReadCommandOutput(outputRow, 3) + ">.");
        Check(!terminal.HasSelection(), "Reading command output leaves the selection alone.");
        terminal.BeginSelection(0, 0); terminal.ExtendSelection(1, 0); terminal.EndSelection();
        Check(!terminal.SelectCommandOutput(frame.Viewport.Offset, 0) && terminal.ReadSelectionText() == "$", "A prompt row is not output and keeps the user selection.");
        Check(terminal.SelectCommandOutput(outputRow + 1, 0) && terminal.ReadSelectionText() == "out one\nout two", "Selecting command output installs the native output range.");
    }

    // The same bytes feed the terminal and the transcript. The screen result applies CR rewrites; the transcript keeps them.
    private static void FencedOutput()
    {
        const string started = "\u001b]133;A\aPS> \u001b]133;B\acmd\r\nCommand started [a:x]\r\n\u001b]133;C\a", ended = "Command ended [a:x]\r\n\u001b]133;D;0\a\u001b]133;A\aPS> ";
        string? Run(string beforeTrack, string body, out CommandOutputCapture capture, ushort columns = 40, Action<GhosttyTerminal>? before = null)
        {
            using var terminal = new GhosttyTerminal(columns, 6);
            var stream = new TerminalProtocolStream(terminal);
            var transcript = capture = new CommandOutputCapture("a:x");
            stream.Output += bytes => transcript.Feed(bytes);
            stream.Write(Encoding.UTF8.GetBytes(started + beforeTrack));
            using var start = terminal.TrackCommandOutputStart()!;
            stream.Write(Encoding.UTF8.GetBytes(body + ended));
            before?.Invoke(terminal);
            var screen = terminal.ReadFencedCommandOutput(start, transcript.StartFence, transcript.EndFence);
            transcript.Resolve(screen);
            return screen;
        }
        var screen = Run("", "10%\r20%\r100%\r\nline \u001b[31mred\u001b[0m  \r\n\r\nlast\r\n", out var capture);
        Check(screen == "100%\r\nline red\r\n\r\nlast\r\n", "Screen result applies CR rewrites and SGR: <" + screen + ">.");
        Check(capture.Transcript == "10%\r20%\r100%\r\nline red  \r\n\r\nlast\r\n", "Transcript stays lossless: <" + capture.Transcript + ">.");
        Check(capture.FromScreen && capture.Text == screen && !capture.Truncated, "A proven screen region replaces the transcript.");

        Check(Run("", "", out capture) == "" && capture.FromScreen && capture.Text == "", "Empty output resolves to empty text.");
        Check(Run("", "a very long output line that wraps\r\n", out capture, 12) == "a very long output line that wraps\r\n", "Narrow screens unwrap the output and match wrapped fences.");

        Check(Run("early\r\n", "late\r\n", out capture) is null && !capture.FromScreen && capture.Text == "early\r\nlate\r\n", "Output before the start marker falls back to the transcript.");
        Check(Run("", "before clear\r\n\u001b[2J\u001b[3J\u001b[Hafter\r\n", out capture) is null && capture.Text.Contains("before clear"), "A clear that removes the start fence keeps the transcript.");
        Check(Run("", "x\r\n", out capture, before: t => t.Write("\u001b[?1049h"u8)) is null, "The alternate screen cannot prove the primary region.");
        Check(Run("", string.Concat(Enumerable.Repeat("evicted\r\n", 10_100)), out capture) is null && capture.Text.StartsWith("evicted"), "Expired history keeps the transcript.");

        var limited = new CommandOutputCapture("a:x");
        limited.Resolve(new string('y', CommandOutputCapture.Limit + 10));
        Check(limited.Truncated && limited.Text.Length == CommandOutputCapture.Limit, "Screen results share the transcript limit.");
    }

    private static async Task SessionChecksAsync()
    {
        await using var session = new TerminalSession(40, 6);
        session.ProcessOutput(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 40).Select(i => $"Needle {i:D2} needle\r\n"))));

        var first = await session.FindAsync("needle", true);
        Check(first.Found && first.SelectedOrdinal is { } a && first.Matches == 80, $"Found result reports its ordinal: {first}.");
        var next = await session.FindAsync("needle", true);
        Check(next.SelectedOrdinal == (first.SelectedOrdinal % 80) + 1, $"Enter moves to the next ordinal: {first.SelectedOrdinal} then {next.SelectedOrdinal}.");
        var exact = await session.FindAsync("Needle", false, true);
        Check(exact.Found && exact.Matches == 40 && exact.SelectedOrdinal is >= 1 and <= 40 && session.ReadSelectionText() == "Needle", $"Exact-case ordinal counts exact matches only: {exact}.");

        // Automatic refresh must not replace a selection the user made.
        session.BeginSelection(0, 0); session.ExtendSelection(3, 0); session.EndSelection();
        var userText = session.ReadSelectionText();
        session.ProcessOutput("more needle output\r\n"u8.ToArray());
        var refresh = await session.FindAsync("Needle", false, true, retainSelection: true);
        Check(!refresh.Found && session.ReadSelectionText() == userText && refresh.Matches == 40, $"Refresh keeps the user selection: {refresh}, <{session.ReadSelectionText()}>.");
        Check((await SearchFrameChecks.ReadHighlightedFrameAsync(session)).SearchHighlights is { Spans.Length: > 0 }, "Highlights stay available while the user selection is kept.");

        // Reflow moves the search-installed selection; refresh still recognizes it as the search's own match.
        session.ClearSelection();
        Check((await session.FindAsync("Needle", true, true)).Found, "Fixture needs a selected match before reflow.");
        await session.StopAsync();
        session.Resize(30, 6);
        session.ProcessOutput("after reflow\r\n"u8.ToArray());
        var afterReflow = await session.FindAsync("Needle", true, true, retainSelection: true);
        Check(afterReflow.Found && session.ReadSelectionText() == "Needle", $"Refresh after reflow keeps the search match: {afterReflow}, <{session.ReadSelectionText()}>.");
        Check((await session.FindAsync("Needle", true, true)).Found && session.ReadSelectionText() == "Needle", "Explicit navigation re-acquires after reflow.");
        session.Resize(40, 6);

        var history = await session.ExportHistoryAsync(TerminalExportFormat.Plain);
        string[] rows = [.. Enumerable.Range(0, 40).Select(i => $"Needle {i:D2} needle"), "more needle output", "after reflow"];
        Check(history!.Text.TrimEnd().ReplaceLineEndings("\n") == string.Join("\n", rows), "Async export must carry the whole history in order: <" + history.Text + ">.");
        var html = (await session.ExportHistoryAsync(TerminalExportFormat.Html))!.Text;
        Check(html.Contains('<') && rows.All(row => html.Contains(row)), "Async HTML export must carry every history row.");
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try { await session.ExportHistoryAsync(TerminalExportFormat.Html, cancellationToken: cancellation.Token); throw new Exception("Canceled export must not return a snapshot."); }
            catch (OperationCanceledException) { }
        }
        session.ClearSelection();
        Check(await session.ExportHistoryAsync(TerminalExportFormat.Plain, true) is null && await session.CopySelectionRichAsync() is null, "No selection exports nothing.");
        session.BeginSelection(0, 0); session.ExtendSelection(5, 0); session.EndSelection();
        var copy = await session.CopySelectionRichAsync();
        Check(copy is not null && copy.Text == session.ReadSelectionText() && copy.Html.Contains(copy.Text), "Rich copy carries HTML and text from one snapshot.");

        // Exact-case filtering cost over a large candidate set. Reported, not asserted against a fixed budget.
        await using var large = new TerminalSession(100, 30);
        large.ProcessOutput(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 9000).Select(i => $"Needle {i:D5} needle row\r\n"))));
        var timer = Stopwatch.StartNew();
        var largeExact = await large.FindAsync("Needle", true, true);
        Check(largeExact.Found && largeExact.Matches == 9000, $"Large exact search: {largeExact}.");
        Console.WriteLine($"Exact-case search over {largeExact.Matches * 2} candidates: {timer.ElapsedMilliseconds} ms.");

        var highlightedDuringSearch = false;
        var interleaved = await large.FindAsync("needle row", false, progress: new Progress(value =>
        {
            if (!value.Complete) highlightedDuringSearch |= SearchFrameChecks.ReadHighlightedFrameAsync(large).GetAwaiter().GetResult().SearchHighlights is { Spans.Length: > 0 };
        }));
        var undisturbed = await large.FindAsync("needle ROW", false);
        Check(highlightedDuringSearch, "Highlights must appear while a history search is still running.");
        Check(interleaved.Matches == 9000 && undisturbed.Matches == 9000, $"Highlighting during search keeps totals: {interleaved.Matches}/{undisturbed.Matches}.");
        await large.FindAsync("", true);
        Check(large.ReadFrame().SearchHighlights is null, "Closing find clears highlights.");

        await LiveWrappedHighlightAsync();
        await ScrollingAsync();
        await MixedCaseSearchAsync();
        await SearchBuffersReleasedAsync();

        await session.DisposeAsync();
        try { session.ReadFrame(); throw new Exception("Reading a disposed session must fail."); } catch (ObjectDisposedException) { }
    }

    private static byte[] MixedCaseRows() =>
        Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 500).Select(i => $"{i:D3} Needle needle NEEDLE nEEDLE needle\r\n")));

    private static async Task MixedCaseSearchAsync()
    {
        await using var session = new TerminalSession(60, 8);
        session.ProcessOutput(MixedCaseRows());
        var insensitive = await session.FindAsync("needle", true);
        var lower = await session.FindAsync("needle", true, true);
        var upper = await session.FindAsync("NEEDLE", true, true);
        Check(upper.Found && session.ReadSelectionText() == "NEEDLE", $"Case-sensitive search selects an exact match: <{session.ReadSelectionText()}>.");
        var title = await session.FindAsync("Needle", true, true);
        var absent = await session.FindAsync("NeEdLe", true, true);
        Check(insensitive.Matches == 2500 && lower.Matches == 1000 && upper.Matches == 500 && title.Matches == 500 && absent is { Matches: 0, Found: false },
            $"Case-sensitive search counts only exact matches: {insensitive.Matches}/{lower.Matches}/{upper.Matches}/{title.Matches}/{absent.Matches}.");

        static bool[] Classify(TimeSpan budget)
        {
            using var terminal = new GhosttyTerminal(60, 8);
            terminal.Write(MixedCaseRows());
            Check(terminal.Find("needle", true, true), "Classification fixture needs a match.");
            var flags = new bool[terminal.SearchCount()];
            for (var i = 0; i < flags.Length;) i = terminal.ClassifySearchCandidates(flags, i, budget);
            return flags;
        }
        var direct = Classify(TimeSpan.MaxValue);
        var deferred = Classify(TimeSpan.Zero);
        Check(direct.Length == 2500 && direct.Count(f => f) == 1000 && direct.SequenceEqual(deferred),
            $"Direct and deferred exact classification agree: {direct.Count(f => f)}/{deferred.Count(f => f)} of {direct.Length}.");
    }

    private static async Task SearchBuffersReleasedAsync()
    {
        await using var session = new TerminalSession(100, 30);
        var row = string.Concat(Enumerable.Repeat("aA ", 30));
        session.ProcessOutput(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 3000).Select(_ => row + "\r\n"))));
        static long Live() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return GC.GetTotalMemory(true); }
        await session.FindAsync("warm", true, true);
        await session.FindAsync("", true);
        var baseline = Live();
        var timer = Stopwatch.StartNew();
        var exact = await session.FindAsync("a", true, true);
        var elapsed = timer.ElapsedMilliseconds;
        var open = Live() - baseline;
        await session.FindAsync("", true);
        var closed = Live() - baseline;
        Console.WriteLine($"Exact-case search over {exact.Matches * 2} candidates: {elapsed} ms, {open / 1024} KiB held open, {closed / 1024} KiB after close.");
        Check(exact.Matches == 90_000, $"Dense exact search: {exact}.");
        Check(open < exact.Matches * 4, $"An open exact search holds at most its per-candidate flags: {open} bytes for {exact.Matches * 2} candidates.");
        Check(closed < 256 * 1024, $"Closing find releases search buffers: {closed} bytes retained.");
    }

    private sealed class Progress(Action<TerminalSearchProgress> action) : IProgress<TerminalSearchProgress>
    {
        public void Report(TerminalSearchProgress value) => action(value);
    }
}
