using AgentTerm.Terminal;

internal static class SearchFrameChecks
{
    internal static void Run()
    {
        using var terminal = new GhosttyTerminal(20, 4);
        terminal.Write("one one\r\nother"u8);
        if (!terminal.Find("one", true)) throw new Exception("Search fixture has no match.");
        var capture = terminal.BeginFrame();
        var captured = capture.SearchHighlights ?? throw new Exception("Search spans were not captured with the frame.");
        if (captured.Spans.Length != 2 || !captured.Spans.Any(span => span.Selected))
            throw new Exception("Both viewport matches and the current match must be captured.");
        terminal.Write("\x1b[1;1Hxxx"u8);
        var frame = terminal.CompleteFrame(capture);
        if (!ReferenceEquals(frame.SearchHighlights, captured) || frame.ContentVersion != captured.ContentVersion)
            throw new Exception("Split capture mixed live highlights with an older frame.");
        terminal.ReadFrame();
        terminal.Write("\x1b[?2026h\x1b[2;1Hone"u8);
        var held = terminal.ReadFrame();
        if (held.SearchHighlights is not null) throw new Exception("A native write callback must not run search feed.");
        terminal.Write("\x1b[?2026l"u8);
        if (terminal.ReadFrame().SearchHighlights is null) throw new Exception("Ordinary capture must restore highlights after a hold.");
        terminal.Find("", true);
        if (terminal.ReadFrame().SearchHighlights is not null) throw new Exception("Clearing search left highlights behind.");
        if (frame.SearchHighlights.Spans.Length != 2) throw new Exception("A retained frame's search spans changed.");
        DenseSelectionReuse();
        PreparationSlices();
        if (OperatingSystem.IsWindows()) SessionPreparationAsync().GetAwaiter().GetResult();
    }

    private static void DenseSelectionReuse()
    {
        using var terminal = new GhosttyTerminal(80, 4);
        terminal.Write(System.Text.Encoding.UTF8.GetBytes(string.Join("\r\n", Enumerable.Repeat(string.Concat(Enumerable.Repeat("aA ", 26)), 4))));
        if (!terminal.Find("a", true, caseSensitive: true)) throw new Exception("Dense fixture needs exact matches.");
        var first = terminal.ReadFrame().SearchHighlights!;
        if (first.Spans.Length != 104 || first.Spans.Count(s => s.Selected) != 1) throw new Exception("Exact highlights must include only lowercase matches.");
        if (!terminal.Find("a", true, caseSensitive: true)) throw new Exception("Search navigation failed.");
        var next = terminal.ReadFrame().SearchHighlights!;
        if (next.Spans.Length != 104 || next.Spans.Count(s => s.Selected) != 1 ||
            first.Spans.Single(s => s.Selected) == next.Spans.Single(s => s.Selected))
            throw new Exception("Search navigation must move the selected highlight.");
        var checks = terminal.HighlightExactChecks;
        for (var i = 0; i < 10; i++) { terminal.Find("a", true, caseSensitive: true); terminal.ReadFrame(); }
        if (terminal.HighlightExactChecks - checks >= 208)
            throw new Exception($"Moving between matches must not filter the viewport again. Ten moves ran {terminal.HighlightExactChecks - checks} checks.");
        if (first.Spans.Count(s => s.Selected) != 1) throw new Exception("Navigation mutated retained highlights.");
        terminal.Write("\x1b[1;1HX"u8);
        var changed = terminal.ReadFrame().SearchHighlights!;
        if (changed.Spans.Length != 103)
            throw new Exception("Content changes must refresh exact highlights.");
        if (!terminal.Find("A", true, caseSensitive: true)) throw new Exception("Changed query needs matches.");
        var query = terminal.ReadFrame().SearchHighlights!;
        if (query.Spans.Length != 104)
            throw new Exception("Query changes must refresh exact highlights.");
    }
    private static void PreparationSlices()
    {
        using var terminal = new GhosttyTerminal(80, 4);
        terminal.Write(System.Text.Encoding.UTF8.GetBytes(string.Join("\r\n", Enumerable.Repeat(string.Concat(Enumerable.Repeat("aA ", 26)), 4))));
        terminal.Find("a", true, true);
        var empty = terminal.BeginFrameWithPreparedSearch();
        if (empty.SearchHighlights is not null) throw new Exception("Live capture must not wait for search highlights.");
        terminal.CompleteFrame(empty);
        if (terminal.PrepareSearchHighlightsSlice(TimeSpan.Zero)) throw new Exception("Dense preparation must yield.");
        var slices = 1;
        do
        {
            if (++slices > 300) throw new Exception("History candidate reads must not restart highlight preparation.");
            terminal.ClassifySearchCandidates(new bool[terminal.SearchCount()], 0, TimeSpan.Zero);
        } while (!terminal.PrepareSearchHighlightsSlice(TimeSpan.Zero));
        terminal.Write("\x1b[1;1HX"u8);
        if (terminal.ReadPreparedSearchHighlights() is not null) throw new Exception("A changed content version must reject preparation.");
        while (!terminal.PrepareSearchHighlightsSlice(TimeSpan.Zero)) { }
        var first = terminal.CompleteFrame(terminal.BeginFrameWithPreparedSearch());
        if (first.SearchHighlights is not { Spans.Length: 103 } || first.ContentVersion != first.SearchHighlights.ContentVersion)
            throw new Exception("Prepared exact highlights must match current content.");
        terminal.Find("A", true, true);
        if (terminal.ReadPreparedSearchHighlights() is not null) throw new Exception("A changed query must reject preparation.");
        while (!terminal.PrepareSearchHighlightsSlice(TimeSpan.Zero)) { }
        var second = terminal.CompleteFrame(terminal.BeginFrameWithPreparedSearch());
        if (second.SearchHighlights is not { Spans.Length: 104 } || first.SearchHighlights.Spans.Length != 103)
            throw new Exception("Query replacement must publish owned highlights without changing retained frames.");
        terminal.Find("A", true, true);
        if (terminal.ReadPreparedSearchHighlights() is not null) throw new Exception("Navigation must invalidate the selected marker.");
        if (!terminal.PrepareSearchHighlightsSlice(TimeSpan.Zero)) throw new Exception("Navigation must update the selected marker in one slice, without filtering the viewport again.");
        var navigated = terminal.ReadPreparedSearchHighlights()!;
        if (navigated.Spans.Count(span => span.Selected) != 1 ||
            navigated.Spans.Single(span => span.Selected) == second.SearchHighlights.Spans.Single(span => span.Selected))
            throw new Exception("Navigation must move the selected marker.");
        terminal.Resize(40, 4);
        if (terminal.ReadPreparedSearchHighlights() is not null) throw new Exception("Resize must invalidate the prepared viewport.");
        terminal.Write("\x1b[?1049hA A"u8);
        if (terminal.ReadPreparedSearchHighlights() is not null) throw new Exception("A screen switch must reject old highlights.");
        while (!terminal.PrepareSearchHighlightsSlice(TimeSpan.Zero)) { }
        if (terminal.ReadPreparedSearchHighlights() is not { AlternateScreen: true })
            throw new Exception("Prepared highlights must describe the active screen.");
        terminal.Write("\x1b[?1049l"u8);
        if (terminal.ReadPreparedSearchHighlights() is not null) throw new Exception("Returning to the primary screen must reject alternate highlights.");
        terminal.PrepareSearchHighlightsSlice(TimeSpan.Zero);
        terminal.Find("", true);
        if (terminal.ReadPreparedSearchHighlights() is not null || !terminal.PrepareSearchHighlightsSlice(TimeSpan.Zero))
            throw new Exception("Clearing search must cancel pending highlights.");
    }

    internal static async Task<TerminalFrame> ReadHighlightedFrameAsync(TerminalSession session)
    {
        var redraws = new SemaphoreSlim(0);
        void Signal() => redraws.Release();
        session.OutputAvailable += Signal;
        try
        {
            while (true)
            {
                var frame = session.ReadFrame();
                if (frame.SearchHighlights is not null) return frame;
                if (!await redraws.WaitAsync(TimeSpan.FromSeconds(10)))
                    throw new Exception("A pane must request a redraw when its search highlights are ready.");
            }
        }
        finally { session.OutputAvailable -= Signal; }
    }

    private static async Task SessionPreparationAsync()
    {
        await using var session = new TerminalSession(80, 4);
        session.ProcessOutput("one ONE one"u8.ToArray());
        await session.FindAsync("one", true, true);
        if (session.ReadFrame().SearchHighlights is not null) throw new Exception("Session capture must return before search preparation.");
        var first = await ReadHighlightedFrameAsync(session);
        if (first.SearchHighlights is not { Spans.Length: 2 }) throw new Exception("A live pane must highlight both exact matches.");
        await session.FindAsync("ONE", true, true);
        var updated = await ReadHighlightedFrameAsync(session);
        if (updated.SearchHighlights is not { Spans: [{ Row: 0, StartColumn: 4, EndColumn: 6, Selected: true }] } ||
            updated.ContentVersion != updated.SearchHighlights.ContentVersion)
            throw new Exception("Replacement query must publish the current highlights and request redraw.");
    }

}
