using System;
using AgentTerm_App;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Windows.Graphics.Effects;
using Windows.UI;

internal static class AcrylicRecipeChecks
{
    internal static void Run(CanvasDevice device)
    {
        var cases = new (byte Gray, double Opacity, byte TintAlpha, byte LuminosityGray, byte LuminosityAlpha)[]
        {
            (0, 0, 0, 32, 38), (0, 0.5, 108, 32, 151), (0, 0.85, 184, 32, 229), (0, 1, 217, 32, 255),
            (12, 0, 0, 32, 38), (12, 0.5, 109, 32, 151), (12, 0.85, 185, 32, 229), (12, 1, 218, 32, 255),
            (250, 0, 0, 246, 38), (250, 0.5, 60, 246, 151), (250, 0.85, 101, 246, 229), (250, 1, 119, 246, 255)
        };
        foreach (var (gray, opacity, tintAlpha, luminosityGray, luminosityAlpha) in cases)
        {
            var colors = AcrylicRecipe.Calculate(Color.FromArgb(255, gray, gray, gray), opacity);
            if (colors.Tint != Color.FromArgb(tintAlpha, gray, gray, gray) ||
                colors.Luminosity != Color.FromArgb(luminosityAlpha, luminosityGray, luminosityGray, luminosityGray))
                throw new Exception($"Incorrect acrylic colors for gray {gray} at {opacity}: {colors}.");
        }
        var saturated = AcrylicRecipe.Calculate(Color.FromArgb(255, 255, 0, 0), 0.85);
        if (saturated.Tint != Color.FromArgb(195, 255, 0, 0) ||
            saturated.Luminosity != Color.FromArgb(229, 246, 0, 0))
            throw new Exception($"Incorrect saturated acrylic colors: {saturated}.");

        // Expected pixels come from the published blend formulas, not from a render. With Lum = .3R + .59G + .11B:
        // Color takes the source's hue at the backdrop's Lum, Luminosity takes the backdrop's hue at the source's Lum,
        // and each result covers its backdrop by the source alpha. The recipe is Color with the luminosity color,
        // then Luminosity with the tint.
        var warm = Color.FromArgb(255, 220, 180, 100);
        var cool = Color.FromArgb(255, 40, 90, 200);
        var black = Color.FromArgb(255, 0, 0, 0);
        var red = Color.FromArgb(255, 255, 0, 0);
        var light = Color.FromArgb(255, 250, 250, 250);
        using var image = new CanvasRenderTarget(device, 1, 1, 96);
        AssertRendered(warm, black, 0, Color.FromArgb(255, 215, 180, 112));
        AssertRendered(warm, black, 0.5, Color.FromArgb(255, 114, 105, 86));
        AssertRendered(warm, black, 0.85, Color.FromArgb(255, 52, 51, 49));
        AssertRendered(warm, red, 0.85, Color.FromArgb(255, 170, 74, 65));
        AssertRendered(cool, light, 0.5, Color.FromArgb(255, 110, 126, 162));
        AssertRendered(cool, light, 0.85, Color.FromArgb(255, 148, 152, 161));
        AssertRendered(red, Color.FromArgb(255, 32, 32, 32), 1, Color.FromArgb(255, 32, 32, 32));

        void AssertRendered(Color backdrop, Color tint, double opacity, Color expected)
        {
            using var source = new ColorSourceEffect { Color = backdrop };
            var effect = AcrylicRecipe.CreateEffect(source, tint, opacity);
            // Win2D passes a translucent source color on without premultiplying it, and its blends expect premultiplied input.
            foreach (var color in ColorSources(effect)) color.Color = Premultiplied(color.Color);
            using ((IDisposable)effect)
            using (var drawing = image.CreateDrawingSession())
            {
                drawing.Clear(Color.FromArgb(0, 0, 0, 0));
                drawing.DrawImage((ICanvasImage)effect);
            }
            var actual = image.GetPixelColors()[0];
            // Two blends in a row can each round to either side of an 8-bit boundary.
            if (actual.A != expected.A || Math.Abs(actual.R - expected.R) > 2 ||
                Math.Abs(actual.G - expected.G) > 2 || Math.Abs(actual.B - expected.B) > 2)
                throw new Exception($"Acrylic over {backdrop} with background {tint} at {opacity} must render {expected}, got {actual}.");
        }
    }

    private static IEnumerable<ColorSourceEffect> ColorSources(IGraphicsEffectSource source) => source switch
    {
        ColorSourceEffect color => [color],
        BlendEffect blend => [.. ColorSources(blend.Background), .. ColorSources(blend.Foreground)],
        _ => []
    };

    private static Color Premultiplied(Color color) =>
        Color.FromArgb(color.A, Scaled(color.R, color.A), Scaled(color.G, color.A), Scaled(color.B, color.A));

    private static byte Scaled(byte value, byte alpha) => (byte)Math.Round(value * alpha / 255.0);
}
