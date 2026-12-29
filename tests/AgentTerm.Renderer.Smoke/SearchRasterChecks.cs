using AgentTerm.Terminal;
using AgentTerm_App;
using Microsoft.Graphics.Canvas;
using Windows.UI;

internal static class SearchRasterChecks
{
    internal static void Run(CanvasDevice device)
    {
        using var image = new CanvasRenderTarget(device, 80, 40, 96);
        foreach (var theme in new[] { TerminalThemes.Resolve("agent-dark", false), TerminalThemes.Resolve("agent-light", true) })
        foreach (var acrylic in new[] { false, true })
        {
            using var terminal = new GhosttyTerminal(8, 2);
            terminal.SetTheme(theme);
            terminal.Write("界 界"u8);
            terminal.Find("界", true);
            terminal.ClearSelection();
            var frame = terminal.ReadFrame();
            var context = $"{theme.Id}, acrylic={acrylic}";
            Draw(frame);
            var plain = Corner(7);
            var spans = frame.SearchHighlights!.Spans;
            var other = Tint(spans.Single(match => !match.Selected).StartColumn);
            var current = Tint(spans.Single(match => match.Selected).StartColumn);
            if (Difference(other, plain) < 16) throw new Exception($"A search match must stand out from plain cells, got {other} on {plain} ({context}).");
            if (Difference(current, plain) < 16) throw new Exception($"The current match must stand out from plain cells, got {current} on {plain} ({context}).");
            if (Difference(current, other) < 16)
                throw new Exception($"The current search match must look different from the other matches, got {current} and {other} ({context}).");
            Draw(frame with { SearchHighlights = null });
            if (Corner(spans[0].StartColumn) != plain || Corner(spans[1].StartColumn) != plain)
                throw new Exception($"Clearing search must remove the highlight background ({context}).");

            Color Tint(int column)
            {
                var (head, tail) = (Corner(column), Corner(column + 1));
                if (tail != head) throw new Exception($"Search highlight did not cover a wide glyph's continuation ({context}).");
                return head;
            }

            void Draw(TerminalFrame value)
            {
                using var drawing = image.CreateDrawingSession();
                TerminalSurface.DrawFrame(drawing, value, 10, 20, false, false, transparentBackground: acrylic, hideCursor: true);
            }
        }

        Color Corner(int column) => image.GetPixelColors(column * 10, 0, 1, 1)[0];
    }

    private static int Difference(Color left, Color right) => Math.Max(Math.Abs(left.A - right.A),
        Math.Max(Math.Abs(left.R - right.R), Math.Max(Math.Abs(left.G - right.G), Math.Abs(left.B - right.B))));
}
