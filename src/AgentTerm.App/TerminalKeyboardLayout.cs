using System.Runtime.InteropServices;
using System.Text;
using AgentTerm.Terminal;

namespace AgentTerm_App;

internal static class TerminalKeyboardLayout
{
    internal static unsafe bool IsStandardUsLayout()
    {
        Span<char> layoutName = stackalloc char[9];
        fixed (char* buffer = layoutName)
            return IsStandardUsLayout(GetKeyboardLayoutNameW(buffer), layoutName);
    }

    // CharacterReceived does not distinguish a dead key from a committed character.
    internal static bool IsStandardUsLayout(bool found, ReadOnlySpan<char> layoutName) =>
        found && layoutName.SequenceEqual("00000409\0");

    internal static unsafe (uint? UnshiftedCodepoint, string? Text) Translate(
        uint virtualKey, uint scanCode, TerminalModifiers modifiers, bool direct)
    {
        var layout = GetKeyboardLayout(0);
        byte* state = stackalloc byte[256];
        new Span<byte>(state, 256).Clear();
        var unshifted = ReadPrintableRune();
        uint? codepoint = (uint?)unshifted?.Value;
        bool keypad = virtualKey is >= 0x60 and <= 0x6F;
        if (!direct || (!keypad && (modifiers & (TerminalModifiers.Control | TerminalModifiers.Alt)) == 0))
            return (codepoint, null);

        // Windows supplies a navigation VK instead of a keypad digit when NumLock is off.
        // Ctrl and Alt belong to the encoder, not Windows character translation.
        if ((modifiers & (TerminalModifiers.Shift | TerminalModifiers.CapsLock | TerminalModifiers.NumLock)) == 0)
            return (codepoint, unshifted?.ToString());

        if ((modifiers & TerminalModifiers.Shift) != 0) state[0x10] = 0x80;
        if ((modifiers & TerminalModifiers.CapsLock) != 0) state[0x14] = 1;
        if ((modifiers & TerminalModifiers.NumLock) != 0) state[0x90] = 1;
        return (codepoint, ReadPrintableRune()?.ToString());

        Rune? ReadPrintableRune()
        {
            const uint preserveDeadKeyState = 4;
            const int capacity = 8;
            char* buffer = stackalloc char[capacity];
            int count = ToUnicodeEx(virtualKey, scanCode, state, buffer, capacity, preserveDeadKeyState, layout);
            if (count is < 1 or > 2) return null;
            var status = Rune.DecodeFromUtf16(new ReadOnlySpan<char>(buffer, count), out var rune, out var read);
            return status == System.Buffers.OperationStatus.Done && read == count && !Rune.IsControl(rune) ? rune : null;
        }
    }

    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern unsafe bool GetKeyboardLayoutNameW(char* layoutName);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern unsafe int ToUnicodeEx(uint virtualKey, uint scanCode, byte* state,
        char* buffer, int capacity, uint flags, nint layout);
}
