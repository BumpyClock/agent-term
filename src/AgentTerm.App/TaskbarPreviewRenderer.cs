using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

namespace AgentTerm_App;

internal static class TaskbarPreviewRenderer
{
    internal static byte[] Draw(IReadOnlyList<PreviewRow> rows, int width, int height, bool dark, bool showDetails)
    {
        const float layoutWidth = 240;
        const float inset = 5;
        const float textWidth = layoutWidth - 2 * inset;
        const float footerHeight = 23;
        var scale = width / layoutWidth;
        var single = rows.Count == 1;
        var visible = Math.Min(rows.Count, 2);
        var overflow = rows.Count > visible;
        var rowHeight = (height / scale - (overflow ? footerHeight : 0)) / visible;
        var colors = Palette.Current(dark);
        var device = CanvasDevice.GetSharedDevice();
        using var target = new CanvasRenderTarget(device, width, height, 96);
        using var source = CreateText(13.5f, 600);
        using var location = CreateText(12.5f, 400, showDetails ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Left);
        using var status = CreateText(17, 600);
        using var secondary = CreateText(13, 400);
        if (single) source.WordWrapping = status.WordWrapping = secondary.WordWrapping = CanvasWordWrapping.Wrap;
        using var value = CreateText(16, 600, CanvasHorizontalAlignment.Right);
        using (var drawing = target.CreateDrawingSession())
        {
            drawing.Clear(default(Color));
            drawing.Transform = Matrix3x2.CreateScale(scale);
            drawing.TextAntialiasing = CanvasTextAntialiasing.Grayscale;
            for (var i = 0; i < visible; i++)
            {
                var row = rows[i];
                var top = i * rowHeight;
                if (i > 0) drawing.FillRectangle(inset, top, textWidth, 1, colors.Separator);
                var accent = colors.Status(row.State, dark);
                var detail = showDetails ? SingleLine(row.Detail) : "";
                var message = row.State == PreviewState.Working && detail.Length > 0 ? detail : row.Status;
                var extra = detail.Length > 0 && detail != message;
                var percent = row.Percent is { } amount ? $"{amount}%" : "";
                var showNumber = percent.Length > 0 && !message.EndsWith(percent, StringComparison.Ordinal);
                var identity = $"Tab {row.Tab} · Pane {row.Pane}";
                using var locator = new CanvasTextLayout(device, identity, location, textWidth, 18);
                var nameWidth = Math.Max(1, textWidth - (float)locator.LayoutBounds.Width - 8);
                using var name = new CanvasTextLayout(device, showDetails ? SingleLine(row.Name) : "", source, nameWidth, single ? 37 : 18);
                var messageWidth = textWidth - 15 - (showNumber ? 48 : 0);
                using var lines = new CanvasTextLayout(device, message, status, messageWidth, single ? 46 : 23);
                var messageHeight = (float)lines.LayoutBounds.Height;
                using var request = extra ? new CanvasTextLayout(device, detail, secondary, textWidth - 15, single ? 54 : 18) : null;
                var detailHeight = (float)(request?.LayoutBounds.Height ?? 0);
                var barHeight = row.Percent is null || (extra && !single) ? 0 : 3.5f;
                var barGap = barHeight == 0 ? 0 : single ? 20 : 5;
                var lead = Math.Max(18, (float)name.LayoutBounds.Height) + (single ? 16 : overflow ? 1 : 3);
                var contentHeight = lead + messageHeight + detailHeight + barGap + barHeight;
                var y = top + Math.Min(26, (rowHeight - contentHeight) / 2);

                drawing.DrawTextLayout(locator, inset, y, colors.Secondary);
                if (showDetails)
                    drawing.DrawTextLayout(name, inset, y - (float)name.LayoutBounds.Y, colors.Text);

                y += lead;
                drawing.FillCircle(inset + 4, y + 11, 3.5f, accent);
                drawing.DrawTextLayout(lines, inset + 15, y - (float)lines.LayoutBounds.Y, accent);
                if (showNumber)
                    drawing.DrawText(percent, new Rect(inset, y, textWidth, 22), accent, value);
                y += messageHeight;
                if (request is not null)
                    drawing.DrawTextLayout(request, inset + 15, y - (float)request.LayoutBounds.Y, colors.Secondary);
                if (barHeight > 0 && row.Percent is { } progress)
                    DrawProgress(drawing, inset, y + detailHeight + barGap, textWidth, barHeight, progress, accent, colors);
            }
            if (overflow)
            {
                var y = visible * rowHeight;
                drawing.FillRectangle(inset, y, textWidth, 1, colors.Separator);
                drawing.DrawText($"+{rows.Count - visible} more", new Rect(inset, y, textWidth, footerHeight - 2), colors.Secondary, secondary);
            }
        }
        return target.GetPixelBytes();
    }

    private static CanvasTextFormat CreateText(float size, ushort weight, CanvasHorizontalAlignment alignment = CanvasHorizontalAlignment.Left) => new()
    {
        FontFamily = "Segoe UI",
        FontSize = size,
        FontWeight = new FontWeight { Weight = weight },
        WordWrapping = CanvasWordWrapping.NoWrap,
        HorizontalAlignment = alignment,
        VerticalAlignment = CanvasVerticalAlignment.Center,
        TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
        TrimmingSign = CanvasTrimmingSign.Ellipsis,
        Options = CanvasDrawTextOptions.Clip
    };

    private static string SingleLine(string text) =>
        ProgramStatusPresentation.Clean(text).Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Replace('\u2028', ' ').Replace('\u2029', ' ').Trim();

    private static void DrawProgress(CanvasDrawingSession drawing, float x, float y, float width, float height,
        int percent, Color accent, Palette colors)
    {
        var radius = height / 2;
        if (colors.HighContrast)
            drawing.DrawRectangle(x, y, width, height, accent, 1);
        else
            drawing.FillRoundedRectangle(x, y, width, height, radius, radius, colors.Track);
        if (percent > 0)
            drawing.FillRoundedRectangle(x, y, width * percent / 100, height, radius, radius, accent);
    }

    private static Color Rgb(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private readonly record struct Palette(Color Track, Color Text, Color Secondary, Color Separator, bool HighContrast)
    {
        internal static Palette Current(bool dark)
        {
            if (new AccessibilitySettings().HighContrast)
            {
                var settings = new UISettings();
                var foreground = Opaque(settings.GetColorValue(UIColorType.Foreground));
                return new(foreground, foreground, foreground, foreground, true);
            }

            return dark
                ? new(Color.FromArgb(46, 255, 255, 255), Rgb(0xFAFAFB), Rgb(0xD0D2D7), Color.FromArgb(38, 255, 255, 255), false)
                : new(Color.FromArgb(38, 0, 0, 0), Rgb(0x181A1E), Rgb(0x494D55), Color.FromArgb(36, 0, 0, 0), false);
        }

        internal Color Status(PreviewState state, bool dark)
        {
            if (HighContrast) return Text;

            return state switch
            {
                PreviewState.Blocked => Rgb(dark ? 0xFFD493u : 0x914B00u),
                PreviewState.Error => Rgb(dark ? 0xFFA7B0u : 0xA82536u),
                PreviewState.Paused => Rgb(dark ? 0xD8BDFEu : 0x694292u),
                PreviewState.Working => Rgb(dark ? 0x96CAFFu : 0x005EB7u),
                PreviewState.Done => Rgb(dark ? 0x9BE2B0u : 0x136A37u),
                _ => Secondary
            };
        }

        private static Color Opaque(Color color) => Color.FromArgb(255, color.R, color.G, color.B);
    }
}
