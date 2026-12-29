using System.Diagnostics;
using AgentTerm.Agents;
using AgentTerm.Terminal;

/// <summary>
/// A program that reads its cursor makes the console host ask the terminal, then send the answer back as an absolute move.
/// </summary>
internal static class ResizeCursorChecks
{
    private const string Begin = "[LINE", End = "]END";
    private static readonly string Fill = new('f', 86);

    internal static void RunFixture()
    {
        while (true)
        {
            var key = Console.ReadKey(intercept: true).KeyChar;
            if (key == 'l')
            {
                // The host asks only after a sequence it does not know. Every shell integration marker is one.
                Console.Write("\u001b]777;fixture\a" + Begin + Fill);
                _ = Console.CursorLeft;
            }
            else if (key == 'q') Console.Write("own-query\u001b[6n");
            else if (key == 'e') Console.WriteLine(End);
            else if (key == 'p') Console.Write("plain");
            else if (key == 'w') Console.WriteLine($"[{Console.WindowWidth}x{Console.WindowHeight}]");
        }
    }

    internal static async Task RunAsync()
    {
        foreach (var (from, to) in new (ushort, ushort)[] { (120, 72), (72, 40), (40, 120) })
            await CheckTextStaysJoined(from, to);
        await CheckEditorStart(from: 40, to: 120, "PS " + new string('a', 86) + "> ");
        await CheckEditorStart(from: 120, to: 72, "PS short> ");
        await CheckIdleResizeDoesNotWait();
        await CheckUnansweredQueryAndBurst();
        Console.WriteLine("Resizes during a cursor exchange keep text joined, need no output when idle, always end and deliver the last size.");
    }

    private static async Task CheckTextStaysJoined(ushort from, ushort to)
    {
        await using var session = await StartAsync(from);
        using var held = new ManualResetEventSlim();
        using var resizing = new ManualResetEventSlim();
        void HoldCursorReply()
        {
            if (!session.CursorReplyPending) return;
            held.Set();
            resizing.Wait(TimeSpan.FromSeconds(5));
            Thread.Sleep(10);
        }
        session.OutputAvailable += HoldCursorReply;
        try
        {
            session.Send("l");
            if (!held.Wait(TimeSpan.FromSeconds(5)) || !session.CursorReplyPending)
                throw new Exception($"No pending cursor reply before resizing from {from} to {to}.");
            resizing.Set();
            session.Resize(to, 30);
        }
        finally
        {
            session.OutputAvailable -= HoldCursorReply;
            resizing.Set();
        }
        session.Send("e");
        var expected = string.Join("\n", (Begin + Fill + End).Chunk(to).Select(row => new string(row)));
        await Wait(session, () => Text(session).Contains(expected),
            $"text written after a resize to continue where the line ended ({from} to {to} columns). Expected:\n{expected}\nScreen:");
    }

    // PSReadLine reads its start cell, then the console width. A resize between the two leaves an old cell with the new
    // width. The fixture key produces that state, because the real gap is microseconds wide.
    private static async Task CheckEditorStart(ushort from, ushort to, string prompt)
    {
        await using var session = new TerminalSession(from, 30, TestShell.Profile);
        await TestShell.StartLegacyAsync(session);
        var setup = await session.ExecuteAsync(new($$"""
            Set-PSReadLineOption -PredictionSource None -HistorySaveStyle SaveNothing
            Set-PSReadLineKeyHandler -Chord Ctrl+Alt+F11 -ScriptBlock {
                $hidden = [Reflection.BindingFlags]'NonPublic,Instance'
                $editor = [Microsoft.PowerShell.PSConsoleReadLine].GetField('_singleton', [Reflection.BindingFlags]'NonPublic,Static').GetValue($null)
                $render = $editor.GetType().GetField('_previousRender', $hidden).GetValue($editor)
                $render.GetType().GetField('bufferWidth').SetValue($render, {{to}})
                [Console]::Write([char]27 + ']0;width-replaced' + [char]7)
            }
            $global:__AgentTermPrompt = { '{{prompt}}' }
            'r' * 100
            """));
        if (setup.Succeeded != true) throw new Exception("The editor fixture must install.\n" + session.ReadText());
        await Wait(session, () => Text(session).EndsWith(prompt.TrimEnd().Chunk(from).Select(row => new string(row)).Last(), StringComparison.Ordinal), "the fixture prompt");
        await Task.Delay(250);
        session.Send("\u001b[23;7~");
        await Wait(session, () => session.Title == "width-replaced", "the fixture key");
        session.Resize(to, 30);
        session.Send("echo editor-start\r");
        var expected = string.Join("\n", (prompt + "echo editor-start").Chunk(to).Select(row => new string(row))) + "\neditor-start";
        await Wait(session, () => Text(session).Contains(expected), $"typed text to follow the prompt after a resize during editor start ({from} to {to} columns). Expected:\n{expected}\nScreen:");
    }

    private static async Task CheckIdleResizeDoesNotWait()
    {
        await using var session = await StartAsync(120);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        session.OutputAvailable += () => { held.Set(); release.Wait(5000); };
        session.Send("p");
        if (!held.Wait(5000)) throw new Exception("The fixture must print plain text.");
        var fastest = TimeSpan.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            var clock = Stopwatch.StartNew();
            session.Resize((ushort)(100 + i), 30);
            if (clock.Elapsed < fastest) fastest = clock.Elapsed;
        }
        release.Set();
        if (fastest > TimeSpan.FromMilliseconds(20))
            throw new Exception($"A resize must not wait when no cursor query is open. The fastest of five took {fastest.TotalMilliseconds:F1} ms.");
    }

    private static async Task CheckUnansweredQueryAndBurst()
    {
        await using var session = await StartAsync(120);
        session.Send("q");
        await Wait(session, () => Text(session).Contains("own-query"), "the program's own query");
        var clock = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => session.DispatchAsync(s => s.Resize((ushort)(60 + i), 25))));
        if (clock.Elapsed > TimeSpan.FromSeconds(1))
            throw new Exception($"Forty queued resizes must share one short wait. They took {clock.ElapsedMilliseconds} ms.");
        await Task.Delay(100);
        session.Send("w");
        await Wait(session, () => Text(session).Contains("[99x25]"), "the last size of a burst to reach the program");
        if (session.ReadFrame() is not { Columns: 99, Rows: 25 }) throw new Exception("The terminal must end at the last size of a burst.");
    }

    private static async Task<TerminalSession> StartAsync(ushort columns)
    {
        var session = new TerminalSession(columns, 30, new ShellProfile("cursor-fixture", "Cursor fixture",
            Path.Combine(AppContext.BaseDirectory, "AgentTerm.ConPty.Smoke.exe"), "--cursor-fixture", AppContext.BaseDirectory));
        session.Start();
        session.Send("w");
        await Wait(session, () => Text(session).Contains($"[{columns}x30]"), "the fixture to start");
        await Task.Delay(50);
        return session;
    }

    private static string Text(TerminalSession session) => session.ReadText().Replace("\r", "");

    private static async Task Wait(TerminalSession session, Func<bool> condition, string message)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { while (!condition()) await Task.Delay(10, timeout.Token); }
        catch (OperationCanceledException) { throw new Exception("Timed out waiting for " + message + "\n" + session.ReadText()); }
    }
}
