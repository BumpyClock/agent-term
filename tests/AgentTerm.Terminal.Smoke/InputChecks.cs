using AgentTerm.Terminal;
using AgentTerm_App;

internal static class InputChecks
{
    public static void Run()
    {
        CheckKeyboardRouting();
        CheckTextSurrogates();
        CheckPhysicalAscii();
        CheckComposition();
        InputGapChecks.Run();
        KeyboardSelectionChecks.Run();
        using var terminal = new GhosttyTerminal();

        Check("a"u8, Key(0x41, text: "a", scan: 0x1E), "Printable key");
        Check("A"u8, Key(0x41, TerminalModifiers.Shift, text: "A", scan: 0x1E), "Shifted printable key");
        Check("é🙂界"u8, Key(0, text: "é🙂界"), "Committed Unicode text");
        var longText = new string('界', 100);
        Check(System.Text.Encoding.UTF8.GetBytes(longText), Key(0, text: longText), "Long committed text");
        CheckNamedKeys(applicationCursor: false);
        Check("\x1b[Z"u8, Key(0x09, TerminalModifiers.Shift, scan: 0x0F), "Shift+Tab");
        Check("\x1b[1;5D"u8, Key(0x25, TerminalModifiers.Control, scan: 0x4B, extended: true), "Ctrl+Left");
        Check("\x03"u8, Key(0x43, TerminalModifiers.Control, scan: 0x2E), "Ctrl+C");
        Check("\x03"u8, Key(0x43, TerminalModifiers.Control, text: "C"), "Ctrl+C with uppercase layout text");
        Check("\u001ba"u8, Key(0x41, TerminalModifiers.Alt, scan: 0x1E), "Alt+A");
        Check("\u001bé"u8, Key(0, TerminalModifiers.Alt, text: "é"), "Alt with Unicode text");
        Check("\x1b[A"u8, Key(0x26, action: TerminalKeyAction.Repeat, scan: 0x48, extended: true), "Legacy repeat");
        Check([], Key(0x26, action: TerminalKeyAction.Release, scan: 0x48, extended: true), "Legacy release");

        terminal.Write("\x1b[?1h\x1b[?66h\x1b[?1035l"u8);
        CheckNamedKeys(applicationCursor: true);
        Check("\x1bOq"u8, Key(0x61, scan: 0x4F), "Application keypad 1");
        terminal.Write("\x1b[?1035h"u8);
        Check("1"u8, Key(0x61, scan: 0x4F), "Numeric keypad override");
        terminal.Write("\x1b[?1l\x1b[?66l"u8);
        CheckNamedKeys(applicationCursor: false);
        Check("1"u8, Key(0x61, scan: 0x4F), "Restored keypad 1");

        terminal.Write("\x1b[?1036l"u8);
        Check("a"u8, Key(0x41, TerminalModifiers.Alt), "Alt escape prefix disabled");
        terminal.Write("\x1b[?1036h\x1b[?67h"u8);
        Check("\x08"u8, Key(0x08), "Backarrow mode");

        Check("é🙂\rline"u8, terminal.EncodePaste("é🙂\nline"), "Unbracketed Unicode paste");
        Check([], terminal.EncodeFocus(true), "Focus reporting disabled");
        terminal.Write("\x1b[?2004h\x1b[?1004h"u8);
        Check("\x1b[200~a\nb [201~ \x1b[201~"u8, terminal.EncodePaste("a\nb\u001b[201~\u0003"),
            "Bracketed paste sanitizes escape and interrupt bytes");
        Check([], terminal.EncodePaste(""), "Empty paste");
        Check("\x1b[I"u8, terminal.EncodeFocus(true), "Focus gained report");
        Check("\x1b[O"u8, terminal.EncodeFocus(false), "Focus lost report");
        terminal.Write("\x1b[?2004l\x1b[?1004l"u8);
        Check("plain"u8, terminal.EncodePaste("plain"), "Bracketed paste disabled");
        Check([], terminal.EncodeFocus(false), "Focus reporting restored to disabled");

        terminal.Write("\x1b[>3u"u8);
        Check("\x1b[1;1:2A"u8, Key(0x26, action: TerminalKeyAction.Repeat), "Kitty repeat event");
        Check("\x1b[1;1:3A"u8, Key(0x26, action: TerminalKeyAction.Release), "Kitty release event");
        terminal.Write("\x1b[<u"u8);
        Check([], Key(0x26, action: TerminalKeyAction.Release), "Kitty release reporting disabled");

        terminal.Write("\x1b[>11u"u8);
        Check("\x1b[1072u"u8, Key(0x41, text: "а"), "Kitty press uses the keyboard layout codepoint");
        Check("\x1b[1072;1:3u"u8, Key(0x41, action: TerminalKeyAction.Release), "Kitty release matches layout press");
        Check("\x1b[97u"u8, Key(0x41, text: "a"), "Kitty press after layout changes");
        Check("é🙂界"u8, Key(0, text: "é🙂界"), "Kitty committed Unicode text");
        Check([], Key(0xff, action: TerminalKeyAction.Release), "Unknown key release");

        byte[] Key(uint key, TerminalModifiers modifiers = TerminalModifiers.None,
            TerminalKeyAction action = TerminalKeyAction.Press, string? text = null, uint scan = 0, bool extended = false) =>
            terminal.EncodeKey(key, modifiers, action, text, scan, extended);

        // A keyboard sends the scan code with the virtual key. Injected input can leave it at zero.
        void CheckNamedKeys(bool applicationCursor)
        {
            foreach (var (name, key, scan, extended, normal, application) in NamedKeys)
            {
                var expected = System.Text.Encoding.ASCII.GetBytes(applicationCursor ? application ?? normal : normal);
                var mode = applicationCursor ? "application" : "normal";
                Check(expected, Key(key, scan: scan, extended: extended), $"{name} key in {mode} cursor mode");
                Check(expected, Key(key), $"{name} without a scan code in {mode} cursor mode");
            }
        }
    }

    // Set-1 scan codes and extended flags as Windows reports them, with the bytes xterm sends for each key.
    private static readonly (string Name, uint Key, uint Scan, bool Extended, string Normal, string? Application)[] NamedKeys =
    [
        ("Enter", 0x0D, 0x1C, false, "\r", null), ("Backspace", 0x08, 0x0E, false, "\x7f", null),
        ("Tab", 0x09, 0x0F, false, "\t", null), ("Escape", 0x1B, 0x01, false, "\x1b", null),
        ("Up", 0x26, 0x48, true, "\x1b[A", "\x1bOA"), ("Down", 0x28, 0x50, true, "\x1b[B", "\x1bOB"),
        ("Right", 0x27, 0x4D, true, "\x1b[C", "\x1bOC"), ("Left", 0x25, 0x4B, true, "\x1b[D", "\x1bOD"),
        ("Home", 0x24, 0x47, true, "\x1b[H", "\x1bOH"), ("End", 0x23, 0x4F, true, "\x1b[F", "\x1bOF"),
        ("Page Up", 0x21, 0x49, true, "\x1b[5~", null), ("Page Down", 0x22, 0x51, true, "\x1b[6~", null),
        ("Insert", 0x2D, 0x52, true, "\x1b[2~", null), ("Delete", 0x2E, 0x53, true, "\x1b[3~", null),
        ("F1", 0x70, 0x3B, false, "\x1bOP", null), ("F2", 0x71, 0x3C, false, "\x1bOQ", null),
        ("F3", 0x72, 0x3D, false, "\x1bOR", null), ("F4", 0x73, 0x3E, false, "\x1bOS", null),
        ("F5", 0x74, 0x3F, false, "\x1b[15~", null), ("F6", 0x75, 0x40, false, "\x1b[17~", null),
        ("F7", 0x76, 0x41, false, "\x1b[18~", null), ("F8", 0x77, 0x42, false, "\x1b[19~", null),
        ("F9", 0x78, 0x43, false, "\x1b[20~", null), ("F10", 0x79, 0x44, false, "\x1b[21~", null),
        ("F11", 0x7A, 0x57, false, "\x1b[23~", null), ("F12", 0x7B, 0x58, false, "\x1b[24~", null),
        ("F24", 0x87, 0x76, false, "\x1b[45~", null)
    ];

    private static void Check(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string description)
    {
        if (!actual.SequenceEqual(expected))
            throw new InvalidOperationException($"{description}. Expected {Convert.ToHexString(expected)}, got {Convert.ToHexString(actual)}.");
    }

    private static void CheckComposition()
    {
        var composition = new TerminalCompositionInput();
        composition.Start("a");
        Expect(composition.IsComposing, "Composition should stay active while candidates change.");
        Expect(composition.Finish("a日本語🙂") == "日本語🙂" && !composition.IsComposing,
            "A committed composition should send its final text once without earlier input.");
        Expect(composition.Finish("日本語") == "", "A duplicate completion must not send text again.");
        composition.Start("");
        Expect(composition.Finish("") == "", "A cancelled composition must not send text.");
        composition.Start("");
        composition.Cancel();
        Expect(composition.Finish("界") == "", "A completion after cancellation must not send text.");
    }

    private static void CheckKeyboardRouting()
    {
        var keyboard = new TerminalKeyboardInput();
        var tab = new TerminalKeyboardInput.PhysicalKey(0x0F, false);
        var escape = new TerminalKeyboardInput.PhysicalKey(0x01, false);
        var letter = new TerminalKeyboardInput.PhysicalKey(0x12, false);
        var ime = new TerminalKeyboardInput.PhysicalKey(0, false);
        const TerminalModifiers ctrlAlt = TerminalModifiers.Control | TerminalModifiers.Alt;

        keyboard.KeyDown(letter, 0x45, TerminalModifiers.Shift, false, TerminalKeyboardInput.Route.Text);
        Expect(keyboard.Text(letter, "E") is { Key: 0x45, Text: "E", Modifiers: TerminalModifiers.Shift } &&
            keyboard.KeyUp(letter, TerminalModifiers.Shift) is { Key: 0x45, Action: TerminalKeyAction.Release },
            "Native text input should retain its physical key and release.");
        Expect(keyboard.Text(null, "日本語") is { Key: 0, Text: "日本語" } && keyboard.Text(null, "") is null,
            "Multi-character native text should be forwarded once without a physical key.");

        var firstTab = keyboard.KeyDown(tab, 0x09, TerminalModifiers.Shift, false, TerminalKeyboardInput.Route.Direct);
        var repeatTab = keyboard.KeyDown(tab, 0x09, TerminalModifiers.Shift, true, TerminalKeyboardInput.Route.Direct);
        Expect(firstTab == TerminalKeyAction.Press && repeatTab == TerminalKeyAction.Repeat &&
            keyboard.Character(tab, '\t') is null &&
            keyboard.KeyUp(tab, TerminalModifiers.Shift) is { Key: 0x09, Action: TerminalKeyAction.Release },
            "Shift+Tab should forward the physical press, repeat and release once.");

        keyboard.KeyDown(escape, 0x1B, TerminalModifiers.None, false, TerminalKeyboardInput.Route.Direct);
        Expect(keyboard.Character(escape, '\u001B') is null &&
            keyboard.Character(ime, '界') is { Key: 0, Text: "界" } &&
            keyboard.KeyUp(escape, TerminalModifiers.None) is { Key: 0x1B, Action: TerminalKeyAction.Release },
            "Escape should forward its physical key and preserve unrelated IME text.");

        keyboard.KeyDown(letter, 0x45, ctrlAlt, false, TerminalKeyboardInput.Route.Text);
        keyboard.KeyDown(tab, 0x09, TerminalModifiers.Shift, false, TerminalKeyboardInput.Route.Direct);
        Expect(keyboard.Character(letter, '€') is { Key: 0x45, Text: "€", Modifiers: ctrlAlt, ConsumedModifiers: ctrlAlt } &&
            keyboard.KeyUp(letter, ctrlAlt) is { Key: 0x45, Action: TerminalKeyAction.Release, Modifiers: ctrlAlt, ConsumedModifiers: ctrlAlt },
            "AltGr text should preserve raw Ctrl and Alt separately from consumed modifiers.");

        keyboard.KeyDown(tab, 0x09, TerminalModifiers.Control | TerminalModifiers.Shift, false,
            TerminalKeyboardInput.Route.Shortcut);
        Expect(keyboard.IsShortcut(tab) && keyboard.Character(tab, '\t') is null &&
            keyboard.KeyUp(tab, TerminalModifiers.None) is null,
            "The local focus shortcut should consume its terminal character and release.");

        Expect(keyboard.Character(ime, '\uDC00') is null && keyboard.Character(ime, '\uD83D') is null &&
            keyboard.Character(ime, '\uDE42') is { Key: 0, Text: "🙂" },
            "Supplementary characters should assemble and an unpaired surrogate should be ignored.");
        keyboard.KeyDown(escape, 0x1B, TerminalModifiers.None, false, TerminalKeyboardInput.Route.Direct);
        Expect(keyboard.Reset() is [{ Key: 0x1B, Action: TerminalKeyAction.Release }] &&
            keyboard.KeyUp(escape, TerminalModifiers.None) is null,
            "Focus loss should release held terminal keys once and clear pending keyboard state.");
    }

    private static void CheckTextSurrogates()
    {
        var keyboard = new TerminalKeyboardInput();
        var letter = new TerminalKeyboardInput.PhysicalKey(0x12, false);
        var escape = new TerminalKeyboardInput.PhysicalKey(0x01, false);
        var packet = default(TerminalKeyboardInput.PhysicalKey);

        Expect(keyboard.Text(null, "\uDE42") is null, "A lone low surrogate should not send text.");
        keyboard.KeyDown(packet, 0xFF, TerminalModifiers.None, false, TerminalKeyboardInput.Route.Text);
        Expect(keyboard.Text(packet, "\uD83D") is null && keyboard.KeyUp(packet, TerminalModifiers.None) is null,
            "The first half of injected Unicode should not send text or a key release.");
        keyboard.KeyDown(packet, 0xFF, TerminalModifiers.None, false, TerminalKeyboardInput.Route.Text);
        Expect(keyboard.Text(packet, "\uDE42") is { Key: 0, Text: "🙂" } && keyboard.KeyUp(packet, TerminalModifiers.None) is null,
            "Separate injected Unicode changes should produce one supplementary character without a physical release.");
        Expect(keyboard.Text(null, "\uD83D") is null &&
            keyboard.Text(null, "é🙂界") is { Key: 0, Text: "é🙂界" } &&
            keyboard.Text(null, "\uDE42") is null,
            "Committed text should stay intact and discard an earlier incomplete character.");

        keyboard.KeyDown(letter, 0x45, TerminalModifiers.Shift, false, TerminalKeyboardInput.Route.Text);
        Expect(keyboard.Text(letter, "\uD83D") is null &&
            keyboard.Text(letter, "\uDE42") is { Key: 0x45, Text: "🙂", Modifiers: TerminalModifiers.Shift } &&
            keyboard.KeyUp(letter, TerminalModifiers.None) is { Key: 0x45, Action: TerminalKeyAction.Release },
            "A split character with a physical key should keep its press metadata and release.");

        Expect(keyboard.Text(null, "\uD83D") is null, "An incomplete character should not send text.");
        keyboard.KeyDown(escape, 0x1B, TerminalModifiers.None, false, TerminalKeyboardInput.Route.Direct);
        Expect(keyboard.Text(null, "\uDE42") is null, "An intervening direct key should break a partial character.");
        Expect(keyboard.Text(null, "\uD83D") is null && keyboard.Reset() is [{ Key: 0x1B, Action: TerminalKeyAction.Release }] &&
            keyboard.Text(null, "\uDE42") is null,
            "Focus loss should discard an incomplete character and still release held keys.");
    }

    private static void CheckPhysicalAscii()
    {
        Expect(TerminalKeyboardLayout.IsStandardUsLayout(true, "00000409\0") &&
            !TerminalKeyboardLayout.IsStandardUsLayout(true, "00020409\0") &&
            !TerminalKeyboardLayout.IsStandardUsLayout(false, "00000409\0"),
            "Only a successfully detected standard US layout should bypass the native editor.");

        var keyboard = new TerminalKeyboardInput();
        var letter = new TerminalKeyboardInput.PhysicalKey(0x12, false);
        var unknown = new TerminalKeyboardInput.PhysicalKey(0x13, false);
        var scanless = default(TerminalKeyboardInput.PhysicalKey);
        const TerminalModifiers shift = TerminalModifiers.Shift;
        const TerminalModifiers altGr = TerminalModifiers.Control | TerminalModifiers.Alt;
        const TerminalKeyboardInput.Route text = TerminalKeyboardInput.Route.Text;
        keyboard.KeyDown(letter, 0x45, shift, false, text, layoutCodepoint: 'e');
        Expect(keyboard.PendingAscii(unknown, 'E') is null &&
            keyboard.PendingAscii(letter, 'É') is null &&
            keyboard.PendingAscii(letter, 'E') is { Key: 0x45, Modifiers: shift, Text: "E", LayoutCodepoint: 'e', Action: TerminalKeyAction.Press } &&
            keyboard.PendingAscii(letter, 'E') is null,
            "Only a pending, matched printable ASCII character should be dispatched once.");
        keyboard.KeyDown(letter, 0x45, shift, true, text, layoutCodepoint: 'e');
        Expect(keyboard.PendingAscii(letter, 'E') is { Action: TerminalKeyAction.Repeat } &&
            keyboard.KeyUp(letter, shift) is { Key: 0x45, Action: TerminalKeyAction.Release } &&
            keyboard.PendingAscii(letter, 'E') is null,
            "Early character handling must preserve autorepeat and key release.");

        keyboard.KeyDown(letter, 0x45, altGr, false, text, 'e');
        Expect(keyboard.PendingAscii(letter, 'E') is null &&
            keyboard.Text(letter, "€") is { Text: "€", ConsumedModifiers: altGr } &&
            keyboard.KeyUp(letter, altGr) is { ConsumedModifiers: altGr },
            "AltGr text must retain the native path and consumed modifiers.");
        keyboard.KeyDown(letter, 0x45, TerminalModifiers.Control, false, TerminalKeyboardInput.Route.Shortcut);
        Expect(keyboard.PendingAscii(letter, 'E') is null && keyboard.KeyUp(letter, TerminalModifiers.Control) is null,
            "A local shortcut must not dispatch a physical character or release.");

        keyboard.KeyDown(letter, 0x45, TerminalModifiers.None, false, text);
        keyboard.KeyDown(scanless, 0xFF, TerminalModifiers.None, false, text);
        Expect(keyboard.PendingAscii(letter, 'e') is null && keyboard.Text(letter, "e") is { Text: "e" } &&
            keyboard.PendingAscii(scanless, 'a') is null && keyboard.Text(scanless, "a") is { Key: 0, Text: "a" },
            "Unmapped and scanless input must remain available through the native editor.");
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
