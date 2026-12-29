using System.Text;
using AgentTerm.Terminal;
using AgentTerm_App;

internal static class InputGapChecks
{
    internal static void Run()
    {
        if (OperatingSystem.IsWindows()) CheckWindowsLayout();
        using var terminal = new GhosttyTerminal();
        var keyboard = new TerminalKeyboardInput();
        var enter = new TerminalKeyboardInput.PhysicalKey(0x1C, false);
        var keypadEnter = new TerminalKeyboardInput.PhysicalKey(0x1C, true);
        var letter = new TerminalKeyboardInput.PhysicalKey(0x10, false);
        const TerminalModifiers locks = TerminalModifiers.CapsLock | TerminalModifiers.NumLock;
        const TerminalModifiers altGr = TerminalModifiers.Control | TerminalModifiers.Alt | TerminalModifiers.AltRight;
        const TerminalModifiers consumed = TerminalModifiers.Control | TerminalModifiers.Alt;
        const TerminalModifiers numLock = TerminalModifiers.NumLock;
        var keypadOne = new TerminalKeyboardInput.PhysicalKey(0x4F, false);
        var keypadDecimal = new TerminalKeyboardInput.PhysicalKey(0x53, false);

        Equal("\u001bA", Encode(0x41, new(0x1E, false), TerminalModifiers.Alt | TerminalModifiers.Shift),
            "Layout-free shortcuts still synthesize shifted text");
        Equal("\x1e", Encode(0x36, new(0x07, false), TerminalModifiers.Control | TerminalModifiers.Shift, layout: '6'),
            "A shifted dead key still supplies its unshifted Ctrl+6 identity");
        Equal(",", Encode(0x6E, keypadDecimal, numLock, text: ",", layout: ','), "Numeric keypad honors the layout decimal");
        terminal.Write("\x1b[>5u"u8);
        Equal("\x1b[55:47;6u", Encode(0x37, new(0x08, false), TerminalModifiers.Control | TerminalModifiers.Shift,
            text: "/", layout: '7'), "Kitty reports the layout's Shift+7, not US punctuation");
        terminal.Write("\x1b[<u"u8);

        terminal.Write("\x1b[>1u"u8);
        var space = new TerminalKeyboardInput.PhysicalKey(0x39, false);
        keyboard.KeyDown(space, 0x20, TerminalModifiers.Shift, false, TerminalKeyboardInput.Route.Text, ' ');
        Equal("\x1b[32;2u", Route(keyboard.PendingAscii(space, ' ')!.Value), "Shift+Space is distinct from Space");
        keyboard.KeyUp(space, TerminalModifiers.None);
        keyboard.KeyDown(letter, 0x51, TerminalModifiers.Shift | TerminalModifiers.CapsLock, false,
            TerminalKeyboardInput.Route.Text, 'q');
        Equal("q", Route(keyboard.Text(letter, "q")!.Value), "Shift still translates a letter under CapsLock");
        keyboard.KeyUp(letter, TerminalModifiers.None);
        Equal("1", Encode(0x61, keypadOne, numLock, text: "1", layout: '1'), "Kitty numeric keypad text");
        Equal(",", Encode(0x6E, keypadDecimal, numLock, text: ",", layout: ','), "Kitty localized keypad decimal");
        var digit = new TerminalKeyboardInput.PhysicalKey(0x02, false);
        keyboard.KeyDown(digit, 0x31, TerminalModifiers.Shift, false, TerminalKeyboardInput.Route.Text, layoutCodepoint: '1');
        var bang = keyboard.PendingAscii(digit, '!')!.Value;
        Equal("!", Route(bang), "Kitty disambiguation preserves shifted punctuation");
        keyboard.KeyDown(digit, 0x31, TerminalModifiers.Shift, true, TerminalKeyboardInput.Route.Text, layoutCodepoint: '1');
        Equal("!", Route(keyboard.PendingAscii(digit, '!')!.Value), "Held shifted punctuation repeats as text");
        var release = keyboard.KeyUp(digit, TerminalModifiers.Shift)!.Value;
        Equal("", Route(release), "Kitty disambiguation alone does not report releases");
        keyboard.KeyDown(letter, 0x51, TerminalModifiers.Shift | TerminalModifiers.ShiftRight, false,
            TerminalKeyboardInput.Route.Text, layoutCodepoint: 'q');
        Equal("Q", Route(keyboard.Text(letter, "Q")!.Value), "Native text preserves right Shift");
        keyboard.KeyUp(letter, TerminalModifiers.None);
        keyboard.KeyDown(letter, 0x51, altGr | TerminalModifiers.Shift, false,
            TerminalKeyboardInput.Route.Text, 'q');
        Equal("Ω", Route(keyboard.Text(letter, "Ω")!.Value), "Shift and AltGr can translate one character together");
        keyboard.KeyUp(letter, TerminalModifiers.None);
        Equal("\x1b[13;2u", Encode(0x0D, enter, TerminalModifiers.Shift), "Shift+Enter remains a modified key");
        terminal.Write("\x1b[<u\x1b[>15u"u8);
        Equal("\x1b[49:33;2u", Route(bang), "Kitty report-all retains Shift and the shifted alternate");
        Equal("\x1b[49;2:3u", Route(release), "Kitty release retains the physical digit and Shift");
        terminal.Write("\x1b[<u"u8);
        Equal("!", Route(bang), "Legacy shifted punctuation remains text");

        Equal("\r", Encode(0x0D, enter), "Main Enter in legacy mode");
        Equal("\r", Encode(0x0D, keypadEnter), "Keypad Enter in legacy mode");
        terminal.Write("\x1b[?66h\x1b[?1035l"u8);
        Equal("\x1bOq", Encode(0x61, keypadOne, numLock, text: "1", layout: '1'), "Application mode wins over keypad text");
        Equal("\x1bOn", Encode(0x6E, keypadDecimal, numLock, text: ",", layout: ','), "Application keypad decimal");
        Equal("\x1bOM", Encode(0x0D, keypadEnter), "Application keypad Enter");
        Equal("\r", Encode(0x0D, enter), "Main Enter remains distinct from application keypad Enter");
        terminal.Write("\x1b[?1035h"u8);
        Equal("\r", Encode(0x0D, keypadEnter, TerminalModifiers.NumLock), "NumLock overrides application keypad mode");
        terminal.Write("\x1b[?66l\x1b[>15u"u8);
        Equal("\x1b[57400;129u", Encode(0x61, keypadOne, numLock, text: "1", layout: '1'),
            "Kitty report-all keeps keypad identity with translated text");
        Equal("\x1b[57400;129:2u", Encode(0x61, keypadOne, numLock, TerminalKeyAction.Repeat, "1", '1'),
            "Kitty keypad repeat keeps the lock state and physical key");
        Equal("\x1b[57400::49;129:3u", Encode(0x61, keypadOne, numLock, TerminalKeyAction.Release),
            "Kitty keypad release retains the base alternate without translated text");
        Equal("\x1b[57414u", Encode(0x0D, keypadEnter), "Kitty keypad Enter identity");
        Equal("\x1b[13u", Encode(0x0D, enter), "Kitty main Enter identity");
        Equal("\x1b[57414;1:2u", Encode(0x0D, keypadEnter, action: TerminalKeyAction.Repeat), "Keypad repeat identity");
        Equal("\x1b[57414;1:3u", Encode(0x0D, keypadEnter, action: TerminalKeyAction.Release), "Keypad release identity");
        Equal("\x1b[57423u", Encode(0x24, new(0x47, false)), "NumLock-off keypad Home identity");
        Equal("\x1b[1;1:1H", Encode(0x24, new(0x47, true)), "Dedicated Home identity");

        // AZERTY logical A is at the physical Q position. Both values must survive.
        keyboard.KeyDown(letter, 0x41, locks, false, TerminalKeyboardInput.Route.Text, layoutCodepoint: 'a');
        var text = keyboard.Text(letter, "A")!.Value;
        Equal("\x1b[97::113;193u", Route(text), "Layout A, physical Q, and both lock states");
        Equal("\x1b[97::113;193:3u", Route(keyboard.KeyUp(letter, locks)!.Value), "Layout release retains physical identity");
        Equal("\x1b[97;65u", Encode(0x41, new(0x1E, false), TerminalModifiers.CapsLock, text: "A", layout: 'a'), "CapsLock report");
        Equal("\x1b[97;129u", Encode(0x41, new(0x1E, false), TerminalModifiers.NumLock, text: "a", layout: 'a'), "NumLock report");
        if (TerminalKeyboardInput.ShortcutModifiers(locks | TerminalModifiers.Control | TerminalModifiers.ControlRight)
            != TerminalModifiers.Control) throw new InvalidOperationException("Locks and modifier side must not change shortcut matching.");

        keyboard.KeyDown(letter, 0x51, altGr, false, TerminalKeyboardInput.Route.Text, 'q');
        var altGrText = keyboard.Text(letter, "@")!.Value;
        // Kitty preserves actual modifiers, while native consumed-mods determines text routing.
        Equal("\x1b[113;7u", Route(altGrText), "Kitty AltGr retains raw modifier state");
        Equal("\x1b[113;7:3u", Route(keyboard.KeyUp(letter, altGr)!.Value), "Kitty AltGr release");
        terminal.Write("\x1b[>3u"u8);
        Equal("@", Route(altGrText), "Kitty consumes translated modifiers when choosing its plain text path");
        terminal.Write("\x1b[<u"u8);
        Equal("\x1b[113;7u", Route(altGrText), "Popping Kitty flags restores full raw modifier reporting");

        terminal.Write("\x1b[<u"u8);
        // This catches encoders that accept consumed-mods but still turn AltGr into Ctrl+Alt shortcuts.
        Equal("@", Route(altGrText), "Legacy AltGr committed text");
        Equal("\x1b€", terminal.EncodeKey(0x45, consumed, TerminalKeyAction.Press, "€", 0x12,
            consumedModifiers: TerminalModifiers.Control, layoutCodepoint: 'e'), "Consumed Ctrl preserves unconsumed Alt");
        Equal("\x03", terminal.EncodeKey(0x43, consumed, TerminalKeyAction.Press, "c", 0x2E,
            consumedModifiers: TerminalModifiers.Alt, layoutCodepoint: 'c'), "Consumed Alt preserves unconsumed Ctrl");
        Equal("\x03", Encode(0x43, new(0x2E, false), TerminalModifiers.Control, text: "c", layout: 'c'), "Unconsumed Ctrl+C remains an interrupt");
        Equal("\x1bq", Encode(0x51, letter, TerminalModifiers.Alt, text: "q", layout: 'q'), "Unconsumed Alt keeps its escape prefix");
        terminal.Write("\x1b[>4;2m"u8);
        Equal("@", Route(altGrText), "Consumed AltGr in modifyOtherKeys mode 2");
        Equal("\x1b[27;5;99~", Encode(0x43, new(0x2E, false), TerminalModifiers.Control, text: "c", layout: 'c'), "Unconsumed Ctrl+C in modifyOtherKeys mode 2");
        terminal.Write("\x1b[>4;0m"u8);
        Equal("a", Encode(0x41, new(0x1E, false), locks, text: "a", layout: 'a'), "Legacy ignores lock bits for text");

        terminal.Write("\x1b[>15u"u8);
        var copy = new TerminalKeyboardInput.PhysicalKey(0x2E, false);
        keyboard.KeyDown(copy, 0x43, TerminalModifiers.Control | locks, false, TerminalKeyboardInput.Route.Shortcut);
        if (keyboard.Text(copy, "c") is not null || keyboard.KeyUp(copy, locks) is not null || keyboard.Reset().Length != 0)
            throw new InvalidOperationException("Local shortcuts must not leak text, Kitty release, or focus-loss releases.");

        byte[] Encode(uint key, TerminalKeyboardInput.PhysicalKey physical, TerminalModifiers mods = TerminalModifiers.None,
            TerminalKeyAction action = TerminalKeyAction.Press, string? text = null, uint? layout = null) =>
            terminal.EncodeKey(key, mods, action, text, physical.ScanCode, physical.Extended, layoutCodepoint: layout);
        byte[] Route(TerminalKeyboardInput.KeyEvent key) => terminal.EncodeKey(key.Key, key.Modifiers, key.Action,
            key.Text, key.Physical.ScanCode, key.Physical.Extended, key.ConsumedModifiers, key.LayoutCodepoint);
    }

    private static void CheckWindowsLayout()
    {
        using var terminal = new GhosttyTerminal();
        const TerminalModifiers ctrlShift = TerminalModifiers.Control | TerminalModifiers.Shift;
        const TerminalModifiers altShift = TerminalModifiers.Alt | TerminalModifiers.Shift;
        const TerminalModifiers numLock = TerminalModifiers.NumLock;
        if (TerminalKeyboardLayout.Translate(0x0D, 0x1C, ctrlShift, direct: true).Text is not null ||
            TerminalKeyboardLayout.Translate(0x41, 0x1E, TerminalModifiers.Control | TerminalModifiers.Alt |
                TerminalModifiers.AltRight, direct: false).Text is not null)
            throw new InvalidOperationException("Direct controls and native AltGr text must not synthesize layout text.");

        if (!TerminalKeyboardLayout.IsStandardUsLayout()) return;
        terminal.Write("\x1b[>1u"u8);
        Equal("1", Direct(0x61, 0x4F, numLock), "Windows keypad digit");
        Equal("+", Direct(0x6B, 0x4E, numLock), "Windows keypad add");
        Equal("-", Direct(0x6D, 0x4A, numLock), "Windows keypad subtract");
        Equal("*", Direct(0x6A, 0x37, numLock), "Windows keypad multiply");
        Equal("/", Direct(0x6F, 0x35, numLock, extended: true), "Windows keypad divide");
        Equal(".", Direct(0x6E, 0x53, numLock), "Windows US keypad decimal");
        terminal.Write("\x1b[<u"u8);
        Equal("\u001bA", Direct(0x41, 0x1E, altShift), "Alt+Shift+A");
        Equal("\u001bA", Direct(0x41, 0x1E, TerminalModifiers.Alt | TerminalModifiers.CapsLock), "Alt+A under CapsLock");
        Equal("\u001ba", Direct(0x41, 0x1E, altShift | TerminalModifiers.CapsLock), "Shift inverts CapsLock");
        Equal("\x1b[97;6u", Direct(0x41, 0x1E, ctrlShift), "Ctrl+Shift+A is distinct from Ctrl+A");
        terminal.Write("\x1b[>5u"u8);
        Equal("\x1b[97:65;6u", Direct(0x41, 0x1E, ctrlShift), "Kitty shifted alternate");
        Equal("\x1b[49:33;6u", Direct(0x31, 0x02, ctrlShift), "Kitty shifted punctuation");

        byte[] Direct(uint key, uint scan, TerminalModifiers mods, bool extended = false)
        {
            var (codepoint, text) = TerminalKeyboardLayout.Translate(key, scan, mods, direct: true);
            return terminal.EncodeKey(key, mods, TerminalKeyAction.Press, text, scan, extended, layoutCodepoint: codepoint);
        }
    }

    private static void Equal(string expected, byte[] actual, string description)
    {
        var wanted = Encoding.UTF8.GetBytes(expected);
        if (!actual.AsSpan().SequenceEqual(wanted))
            throw new InvalidOperationException($"{description}. Expected {Convert.ToHexString(wanted)}, got {Convert.ToHexString(actual)}.");
    }
}
