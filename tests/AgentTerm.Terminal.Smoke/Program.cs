using System.Text;
using AgentTerm.Terminal;

var checks = new CheckRunner(args);
checks.Add("smooth-scroll", SmoothScrollChecks.Run);
checks.Add("overscan", OverscanChecks.Run);
checks.Add("host-contract", HostContractChecks.Run);
checks.Add("snapshot-archive", SnapshotArchiveChecks.Run);
checks.Add("history-features", HistoryFeatureChecks.Run);
checks.Add("search-frame", SearchFrameChecks.Run);
checks.Add("trailing-throttle", TrailingThrottleChecks.Run);
checks.Add("prompt-focus", PromptFocusChecks.Run);
checks.Add("program-title", ProgramTitleChecks.Run);
checks.Add("native-protocol", NativeProtocolChecks.Run);
checks.Add("fidelity", FidelityChecks.Run);
checks.Add("live-edge", LiveEdgeChecks.Run);
checks.Add("vt-plain-text", PlainText);
checks.Add("vt-title", Title);
checks.Add("vt-carriage-return", CarriageReturn);
checks.Add("vt-erase-and-cursor", EraseAndCursor);
checks.Add("vt-split-escape", SplitEscape);
checks.Add("vt-split-utf8", SplitUtf8);
checks.Add("vt-resize-reflow", ResizeReflow);
checks.Add("vt-alternate-screen", AlternateScreen);
checks.Add("vt-size-limits", SizeLimits);
checks.Add("vt-dispose", Dispose);
checks.Add("vt-query-replies", QueryReplies);
checks.Add("protocol-stream", ProtocolStreamChecks.Run);
checks.Add("protocol-stream-equivalence", ProtocolStreamEquivalenceChecks.Run);
checks.Add("render", RenderChecks.Run);
checks.Add("render-ownership", RenderOwnershipChecks.Run);
checks.Add("png-decoder", PngDecoderChecks.Run);
checks.Add("kitty-image", KittyImageChecks.Run);
checks.Add("program-status", ProgramStatusChecks.Run);
checks.Add("program-status-presentation", ProgramStatusPresentationChecks.Run);
checks.Add("progress-detector", ProgressDetectorChecks.Run);
checks.Add("preview-row", PreviewRowChecks.Run);
checks.Add("theme", ThemeChecks.Run);
checks.Add("effects", EffectsChecks.Run);
checks.Add("effects-host", EffectsHostChecks.Run);
checks.Add("input", InputChecks.Run);
checks.Add("mouse", MouseChecks.Run);
checks.Add("hyperlink", HyperlinkChecks.Run);
checks.Add("scrollback", ScrollbackChecks.Run);
checks.Add("preferences", PreferencesChecks.Run);
checks.Add("window-placement", WindowPlacementChecks.Run);
checks.Add("tab-position", TabPositionChecks.Run);
checks.Add("github-responses", GitHubChecks.ParseResponses);
checks.Add("github-refresh", GitHubChecks.Refresh);
checks.Add("github-cache", GitHubChecks.Cache);
checks.Add("github-presentation", GitHubChecks.Presentation);
checks.Add("pane-status", PaneStatusChecks.RunAsync);
return await checks.RunAsync();

static void PlainText()
{
    using var terminal = new GhosttyTerminal(20, 4);
    AssertText(terminal, "", "A new terminal should be empty.");
    terminal.Write(ReadOnlySpan<byte>.Empty);
    AssertText(terminal, "", "An empty write should preserve the screen.");

    terminal.Write(Encoding.UTF8.GetBytes("plain\x1b[31m red\x1b[0m"));
    AssertText(terminal, "plain red", "SGR sequences should not appear in plain text output.");
}

static void Title()
{
    using var terminal = new GhosttyTerminal(20, 4);
    if (terminal.ReadTitle() != "") throw new InvalidOperationException("A new terminal should have no title.");
    var title = Encoding.UTF8.GetBytes("\x1b]0;⠂ Fix tab é\a");
    terminal.Write(title.AsSpan(0, 7));
    terminal.Write(title.AsSpan(7));
    if (terminal.ReadTitle() != "⠂ Fix tab é") throw new InvalidOperationException($"OSC 0 should set a UTF-8 title, got <{terminal.ReadTitle()}>.");
    terminal.Write("\x1b]2;Claude Code\x1b\\"u8);
    if (terminal.ReadTitle() != "Claude Code") throw new InvalidOperationException("OSC 2 with ST should replace the title.");
    AssertText(terminal, "", "Title sequences should not print.");
}

static void CarriageReturn()
{
    using var terminal = new GhosttyTerminal(20, 4);
    terminal.Write("abcdef\rOK"u8);
    AssertText(terminal, "OKcdef", "Carriage return should overwrite the start of the current row.");
}

static void EraseAndCursor()
{
    using var terminal = new GhosttyTerminal(20, 4);
    terminal.Write("old\r\ncontent\x1b[2J"u8);
    AssertText(terminal, "", "Erase display should remove all existing screen text.");
    terminal.Write("\x1b[2;3Hhere"u8);
    AssertText(terminal, "\n  here", "Cursor positioning should use one-based row and column coordinates.");
    terminal.Write("\x1b[1;1Htop"u8);
    AssertText(terminal, "top\n  here", "Cursor movement should leave other rows intact.");
}

static void SplitEscape()
{
    using var terminal = new GhosttyTerminal(20, 4);
    terminal.Write("old"u8);
    terminal.Write("\x1b"u8);
    terminal.Write("[2"u8);
    terminal.Write("J\x1b["u8);
    terminal.Write("2;"u8);
    terminal.Write("3Hnew"u8);
    AssertText(terminal, "\n  new", "Escape sequences split across writes should clear and position the cursor.");
}

static void SplitUtf8()
{
    using var terminal = new GhosttyTerminal(20, 4);
    var utf8 = Encoding.UTF8.GetBytes("Aé€🙂界");
    for (var index = 0; index < utf8.Length; index++)
        terminal.Write(utf8.AsSpan(index, 1));
    AssertText(terminal, "Aé€🙂界", "Split two-, three-, and four-byte UTF-8 sequences should preserve text.");
}

static void ResizeReflow()
{
    using var terminal = new GhosttyTerminal(4, 4);
    terminal.Write("abcdef"u8);
    AssertText(terminal, "abcd\nef", "Text should wrap at the original width.");
    terminal.Resize(8, 4);
    AssertText(terminal, "abcdef", "Widening should reflow soft-wrapped rows.");
    terminal.Write("ghi"u8);
    AssertText(terminal, "abcdefgh\ni", "New text should wrap at the resized width.");
    terminal.Resize(3, 4);
    AssertText(terminal, "abc\ndef\nghi", "Narrowing should reflow the existing text.");
}

static void AlternateScreen()
{
    using var terminal = new GhosttyTerminal(10, 2);
    terminal.Write("one\r\ntwo\r\nthree"u8);
    AssertText(terminal, "two\nthree", "ReadText should exclude rows that scrolled into history.");
    terminal.Write("\x1b[?1049h\x1b[Halt"u8);
    AssertText(terminal, "alt", "ReadText should follow the alternate screen.");
    terminal.Write("\x1b[?1049l"u8);
    AssertText(terminal, "two\nthree", "Leaving the alternate screen should restore the primary screen.");
}

static void SizeLimits()
{
    using var terminal = new GhosttyTerminal();
    AssertThrows<ArgumentOutOfRangeException>(() => terminal.Resize(0, 4), "Zero resize width should be rejected.");
    AssertThrows<ArgumentOutOfRangeException>(() => terminal.Resize(4, 0), "Zero resize height should be rejected.");
    AssertThrows<ArgumentOutOfRangeException>(() => new GhosttyTerminal(0, 4), "Zero initial width should be rejected.");
    AssertThrows<ArgumentOutOfRangeException>(() => new GhosttyTerminal(4, 0), "Zero initial height should be rejected.");
}

static void Dispose()
{
    using var terminal = new GhosttyTerminal();
    terminal.Dispose();
    terminal.Dispose();
    AssertThrows<ObjectDisposedException>(() => terminal.ReadText(), "Reading a disposed terminal should fail clearly.");
    AssertThrows<ObjectDisposedException>(() => terminal.Write("x"u8), "Writing a disposed terminal should fail clearly.");
    AssertThrows<ObjectDisposedException>(() => terminal.Write(ReadOnlySpan<byte>.Empty), "Empty writes should still reject disposal.");
    AssertThrows<ObjectDisposedException>(() => terminal.Resize(4, 4), "Resizing a disposed terminal should fail clearly.");
}

static void QueryReplies()
{
    using var terminal = new GhosttyTerminal(20, 4);
    terminal.Write("abc\x1b[6n"u8);
    var replies = terminal.TakeResponses();
    if (replies.Length != 1 || Encoding.UTF8.GetString(replies[0]) != "\x1b[1;4R")
        throw new InvalidOperationException("A cursor position query must produce the current cursor reply.");
    if (terminal.TakeResponses().Length != 0)
        throw new InvalidOperationException("Replies must be drained exactly once.");
    AssertText(terminal, "abc", "Query replies must not be drawn into the terminal.");
}

static void AssertText(GhosttyTerminal terminal, string expected, string message)
{
    var actual = terminal.ReadText();
    if (!string.Equals(actual, expected, StringComparison.Ordinal))
        throw new InvalidOperationException($"{message} Expected <{expected}>, got <{actual}>.");
}

static void AssertThrows<T>(Action action, string message) where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return;
    }
    throw new InvalidOperationException(message);
}
