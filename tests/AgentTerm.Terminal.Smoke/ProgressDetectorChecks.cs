using AgentTerm.Terminal;
using System.Text;

internal static class ProgressDetectorChecks
{
    internal static void Run()
    {
        static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        using var terminal = new GhosttyTerminal(80, 6);
        var detector = new ProgressDetector();
        var stream = new TerminalProtocolStream(terminal);
        stream.ProtocolEvent += item =>
        {
            if (item is TerminalSemanticPrompt prompt) detector.Prompt(prompt, terminal);
            if (item is TerminalReset) detector.Reset();
            if (item is TerminalProgramStatusReport) detector.ClearEvidence();
        };
        var now = DateTimeOffset.UnixEpoch;
        InferredProgress? Write(string output)
        {
            ReadOnlySpan<byte> bytes = Encoding.UTF8.GetBytes(output);
            while (!bytes.IsEmpty)
            {
                var redraw = detector.FindRedraw(bytes);
                var length = redraw ?? bytes.Length;
                stream.Write(bytes[..length]);
                bytes = bytes[length..];
                if (redraw.HasValue) detector.Sample(terminal, now, false);
            }
            return detector.Read(terminal, now);
        }
        InferredProgress? Replace(string line) => Write("\r\e[2K" + line);

        for (var i = 1; i <= 10; i++)
            Check(Write($"download {i}%\r\n") is null, "Scrolling log lines must not become progress.");
        terminal.ScrollTo(0);
        var scrolled = terminal.ReadPresentedViewport();
        Check(Write("private line\r\nCopy 10%") is null && Replace("Copy 20%") is null &&
            Replace("Copy 20%") is null, "A single change and identical redraws are insufficient.");
        var copy = Replace("Copy \e[32m30%\e[0m");
        Check(copy == new InferredProgress("Copy 30%", 30, now.AddSeconds(60)), "Use only the matching parsed row at the live cursor.");
        Check(terminal.ReadPresentedViewport().Offset == scrolled.Offset, "Progress sampling must leave scrollback in place.");
        now = now.AddSeconds(59);
        Check(Write("\r\nunrelated text") == copy, "Unrelated output must neither replace the line nor renew its deadline.");
        now = now.AddSeconds(1);
        Check(detector.Read(terminal, now) is null, "Silence must expire unmarked output without another write.");

        Write("\e]133;A\aC:\\>\e]133;B\a");
        Check(Replace("echo 10%") is null && Replace("echo 20%") is null && Replace("echo 30%") is null,
            "The input row must stay private.");
        Write("\r\nFiles 1/8");
        Replace("Files 2/8");
        Check(Replace("Files 3/8") == new InferredProgress("Files 3/8", 37, now.AddMinutes(1)),
            "Prompt-only shells need a timeout for changing counters.");
        Check(Write("\e]133;A\a") is null, "A new prompt ends inferred progress.");
        Write("\e]133;C\a\r\nBuild [#----]");
        Replace("Build [##---]");
        Check(Replace("Build [###--]") == new InferredProgress("Build [###--]", 60, null),
            "A marked command owns a changing bar until command end.");
        now = now.AddMinutes(5);
        Check(Write("\r\nprivate detail") is { Message: "Build [###--]", ExpiresAt: null }, "Marked progress survives silence.");
        Check(Write("\e]133;D;0\a") is null, "Command end removes inferred progress.");

        Write("\e]133;C\a\r\n⠋ Loading");
        Check(Replace("⠙ Loading") is null && Replace("⠹ Loading") is null, "Spinner frames need a cycle.");
        Check(Replace("⠋ Loading") == new InferredProgress("⠋ Loading", null, null), "Repeating spinner cycles are indeterminate.");
        Check(Write("\ec") is null, "Full reset clears inferred progress.");
        terminal.ReadFrame();
        Replace("Run 1%");
        Replace("Run 2%");
        Check(Write("\e]133;C\a\r\e[2KRun 3%") is null, "A command cannot inherit a pending candidate.");
        Replace("Run 50%");
        Check(Replace("Run 100%") == new InferredProgress("Run 100%", 100, null), "100% remains progress until a boundary.");
        Check(string.Concat(terminal.ReadFrame().Cells.Take(8).Select(cell => cell.Text)) == "Run 100%",
            "Sampling must leave the changed cells available to the next frame.");
        Check(Write("\e]9;4;1;50\a\e]9;4;0\a") is null, "Removed explicit progress must not reveal an old inference.");
        Replace("Test [=>   ] 15%");
        Replace("Test [==>  ] 25%");
        Check(Replace("Test [===> ] 35%") is { Percent: 35, ExpiresAt: null }, "Prefer the exact percentage over a bar estimate.");
        Check(Write("\e]7501;state=done\a") is null, "Explicit reports retire earlier inferred progress.");

        Write("\ec\e[1;1HSync 10%\e[6;1HCapacity 99%");
        Write("\e[1;1H\e[2K\e[3;1HSync 20%\e[6;1H");
        Check(Write("\e[3;1H\e[2K\e[2;1HSync 30%\e[6;1H") is { Message: "Sync 30%", Percent: 30 },
            "Track a moving indicator past a static counter without disclosing its neighbors.");
        Check(Write("\ec") is null, "Reset clears all tracked rows.");

        Check(Write("\ec\r| Wait\r/ Wait\r- Wait\r\\ Wait\r| Wait") is { Message: "| Wait", Percent: null },
            "A full spinner cycle in one read must survive coalescing.");
        Check(Write("\ec\r10%\r20%\r30%\r80%") is { Message: "80%", Percent: 80 },
            "Use the latest value for rapid in-place progress.");
        Check(Write("\ec\r10%\r20%\r20%") is null, "Identical redraws do not advance progress.");
        Check(Write("\ec\r10%\r20%\e]133;D;0\a\r30%") is null, "A command boundary inside a burst must discard candidates.");
        Check(Write("\ec\e]0;private 10%\rprivate 20%\rprivate 30%\a") is null, "Control strings do not supply evidence.");
        Check(detector.FindRedraw("a\r\nb\r\n"u8) is null, "Ordinary logs must stay in a single write.");
        Check(detector.FindRedraw("a\r\nb\r"u8) == 5, "Keep the last frame when a redraw lands on a read boundary.");
        for (var i = 0; i < 100; i++) detector.FindRedraw("\r"u8);
        Check(detector.FindRedraw("\r"u8) is null, "Redraw detection must be bounded between reads.");
    }
}
