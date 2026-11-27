using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace TimeWallpaper;

internal sealed class DesktopParticles : FrameworkElement
{
    private const int DefaultMaximum = 135;
    private const string DigitalCharacters = "013479<>/XYZ";
    private const double DigitalCellWidth = 13;
    private const double DigitalCellHeight = 15;
    private static readonly Typeface DigitalFont = new("Consolas");
    private static readonly Geometry Leaf = CreateLeaf();
    private readonly (double X, double Y, double Phase)[] seeds = Enumerable.Range(0, DefaultMaximum * 2)
        .Select(_ => (Random.Shared.NextDouble(), Random.Shared.NextDouble(), Random.Shared.NextDouble())).ToArray();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private DecorationEffect effect;
    private string? color;
    private double density = 1;
    private double speed = 1;
    private double timeAtSpeedChange;
    private double speedChangedAt;
    private Brush body = Brushes.Transparent;
    private Brush accent = Brushes.Transparent;
    private Brush soft = Brushes.Transparent;
    private Pen line = new(Brushes.Transparent, 1);
    private Pen highlight = new(Brushes.Transparent, 1);
    private DrawingImage[,]? digitalGlyphs;
    private double digitalDpi;

    public void SetEffect(DecorationEffect value, string? tint, double amount, double rate)
    {
        amount = Normalize(amount);
        rate = Normalize(rate);
        if (effect == value && color == tint && density == amount && speed == rate)
            return;

        if (speed != rate)
        {
            var now = clock.Elapsed.TotalSeconds;
            timeAtSpeedChange += (now - speedChangedAt) * speed;
            speedChangedAt = now;
            speed = rate;
        }

        if (effect != value || color != tint)
        {
            effect = value;
            color = tint;
            SetPalette(ParseTint(tint));
        }

        density = amount;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (effect == DecorationEffect.None || width <= 0 || height <= 0)
            return;

        var seconds = timeAtSpeedChange + (clock.Elapsed.TotalSeconds - speedChangedAt) * speed;
        var baseCount = (int)Math.Clamp(width * height / 16_000, 16, DefaultMaximum);
        baseCount = effect switch
        {
            DecorationEffect.Fireflies => Math.Max(9, baseCount / 3),
            DecorationEffect.Leaves or DecorationEffect.Sakura or DecorationEffect.Bubbles => Math.Max(9, baseCount / 2),
            DecorationEffect.Meteors => Math.Clamp(baseCount / 8, 5, 12),
            DecorationEffect.Fog => Math.Clamp(baseCount / 3, 6, 16),
            DecorationEffect.Aurora => Math.Clamp(baseCount / 12, 4, 8),
            DecorationEffect.WaterRipples => Math.Max(6, baseCount / 4),
            DecorationEffect.DigitalRain => Math.Clamp((int)(width / 28), 8, 75),
            _ => baseCount
        };
        var count = Math.Clamp((int)Math.Round(baseCount * density), 1, seeds.Length);

        if (effect == DecorationEffect.DigitalRain)
            EnsureDigitalGlyphs();

        for (var i = 0; i < count; i++)
        {
            var (x, y, phase) = seeds[i];
            var startX = x * width;
            var startY = y * (height + 36);
            var wave = phase * Math.Tau + seconds * (0.6 + phase);
            switch (effect)
            {
                case DecorationEffect.Snow:
                    var flakeSize = 1 + phase * 2.2;
                    var flake = new Point(startX + Math.Sin(wave) * 12,
                        (startY + seconds * (18 + phase * 46)) % (height + 36) - 18);
                    context.DrawEllipse(body, null, flake, flakeSize, flakeSize);
                    break;
                case DecorationEffect.Rain:
                    var drop = new Point(startX, (startY + seconds * (365 + phase * 260)) % (height + 36) - 18);
                    context.DrawLine(line, drop, new Point(drop.X + 3 + phase * 5, drop.Y - 8 - phase * 13));
                    break;
                case DecorationEffect.Fireflies:
                    var light = new Point(startX + Math.Sin(wave) * 19,
                        y * height + Math.Cos(wave * 0.58) * 13);
                    var radius = 1.1 + phase * 1.4;
                    context.PushOpacity(0.25 + (1 + Math.Sin(wave * 1.5)) * 0.37);
                    context.DrawEllipse(soft, null, light, radius * 2.6, radius * 2.6);
                    context.DrawEllipse(body, null, light, radius, radius);
                    context.Pop();
                    break;
                case DecorationEffect.Leaves:
                    var leafX = Wrap(startX + seconds * (11 + phase * 17) + Math.Sin(wave) * 26, width + 48) - 24;
                    var leafY = (startY + seconds * (15 + phase * 37)) % (height + 36) - 18;
                    DrawLeaf(context, new Point(leafX, leafY), wave, 0.66 + phase * 0.65, i % 3 == 1 ? accent : body);
                    break;
                case DecorationEffect.Sakura:
                    var petalX = Wrap(startX + seconds * (15 + phase * 13) + Math.Sin(wave * 1.25) * 31, width + 32) - 16;
                    var petalY = (startY + seconds * (19 + phase * 27)) % (height + 36) - 18;
                    var petal = new Point(petalX, petalY);
                    var size = 2.1 + phase * 2.7;
                    var fold = 0.4 + Math.Abs(Math.Sin(wave)) * 0.65;
                    var lobe = new Vector(Math.Cos(wave * 0.7), Math.Sin(wave * 0.7)) * size * 0.52;
                    context.DrawEllipse(soft, null, petal, size * 1.06, size * fold);
                    context.DrawEllipse(body, null, petal + lobe, size * 0.69, size * fold * 0.71);
                    context.DrawEllipse(accent, null, petal - lobe, size * 0.49, size * fold * 0.65);
                    break;
                case DecorationEffect.Meteors:
                    DrawMeteor(context, width, height, x, y, phase, seconds);
                    break;
                case DecorationEffect.Embers:
                    var ember = new Point(startX + Math.Sin(wave * 1.3) * (12 + phase * 26),
                        Wrap(startY - seconds * (28 + phase * 53), height + 36) - 18);
                    var emberSize = 0.85 + phase * 1.8;
                    context.PushOpacity(0.22 + 0.75 * Math.Abs(Math.Sin(wave * 1.37)));
                    context.DrawEllipse(soft, null, ember, emberSize * 2.7, emberSize * 2.7);
                    context.DrawLine(line, ember, new Point(ember.X + 1.5, ember.Y + emberSize * 2.6));
                    context.DrawEllipse(body, null, ember, emberSize, emberSize * 0.8);
                    context.Pop();
                    break;
                case DecorationEffect.Bubbles:
                    var bubbleRadius = 4.5 + phase * 12;
                    var bubble = new Point(startX + Math.Sin(wave * 0.7) * (9 + phase * 17),
                        Wrap(startY - seconds * (12 + phase * 28), height + 36) - 18);
                    context.DrawEllipse(soft, line, bubble, bubbleRadius, bubbleRadius);
                    context.DrawEllipse(accent, null, bubble - new Vector(bubbleRadius * 0.4, bubbleRadius * 0.43),
                        bubbleRadius * 0.24, bubbleRadius * 0.15);
                    break;
                case DecorationEffect.Fog:
                    var cloudWidth = width * (0.23 + phase * 0.2);
                    var cloudHeight = height * (0.055 + phase * 0.09);
                    var cloud = new Point(Wrap(startX + seconds * (7 + phase * 9), width + cloudWidth * 2) - cloudWidth,
                        height * (0.12 + y * 0.82) + Math.Sin(wave * 0.27) * cloudHeight * 0.22);
                    context.DrawEllipse(i % 3 == 1 ? accent : soft, null, cloud, cloudWidth, cloudHeight);
                    break;
                case DecorationEffect.Aurora:
                    DrawAurora(context, width, height, y, phase, seconds, i);
                    break;
                case DecorationEffect.Stardust:
                    var star = new Point(Wrap(startX - seconds * (4 + phase * 9), width + 12) - 6,
                        y * height + Math.Sin(wave * 0.38) * 12);
                    var shine = Math.Pow(0.5 + 0.5 * Math.Sin(wave * 2.1), 4);
                    var ray = 2 + phase * 4;
                    context.PushOpacity(0.15 + shine * 0.85);
                    context.DrawEllipse(soft, null, star, ray * 1.5, ray * 1.5);
                    context.DrawLine(line, star - new Vector(ray, 0), star + new Vector(ray, 0));
                    context.DrawLine(highlight, star - new Vector(0, ray * 1.3), star + new Vector(0, ray * 1.3));
                    context.Pop();
                    break;
                case DecorationEffect.WaterRipples:
                    var age = (y + seconds * (0.28 + phase * 0.18)) % 1;
                    var ripple = new Point(startX, height * (0.03 + Wrap(y + phase, 1) * 0.94));
                    var ring = 3 + age * (35 + phase * 46);
                    context.PushOpacity((1 - age) * Math.Min(1, age * 8));
                    context.DrawEllipse(null, line, ripple, ring, ring * (0.38 + phase * 0.22));
                    context.DrawEllipse(null, highlight, ripple, ring * 0.72, ring * (0.29 + phase * 0.15));
                    context.Pop();
                    break;
                case DecorationEffect.DigitalRain:
                    DrawDigitalColumn(context, startX, height, y, phase, seconds, i);
                    break;
            }
        }
    }

    private void DrawLeaf(DrawingContext context, Point center, double wave, double scale, Brush fill)
    {
        var rotation = wave * 0.67;
        var cosine = Math.Cos(rotation) * scale;
        var sine = Math.Sin(rotation) * scale;
        var transform = new MatrixTransform(cosine, sine, -sine, cosine, center.X, center.Y);
        transform.Freeze();
        context.PushTransform(transform);
        context.DrawGeometry(fill, null, Leaf);
        context.DrawLine(line, new Point(-7, 0), new Point(7, 0));
        context.Pop();
    }

    private void DrawMeteor(DrawingContext context, double width, double height, double x,
        double y, double phase, double seconds)
    {
        var life = y + seconds * (0.39 + 0.23 * phase);
        var age = life % 1;
        if (age > 0.64)
            return;

        var progress = age / 0.64;
        var shift = Wrap(x + Math.Floor(life) * 0.618, 1);
        var head = new Point(width * (shift * 0.91 - 0.15 + progress * 0.24),
            height * (0.06 + phase * 0.43 + progress * 0.42));
        var tail = new Vector(-(36 + phase * 110), -(20 + phase * 68));
        context.PushOpacity(Math.Min(1, progress * 6) * Math.Min(1, (1 - progress) * 4));
        context.DrawLine(line, head, head + tail);
        context.DrawLine(highlight, head, head + tail * 0.36);
        context.DrawEllipse(soft, null, head, 9, 9);
        context.DrawEllipse(body, null, head, 2.3, 2.3);
        context.Pop();
    }

    private void DrawAurora(DrawingContext context, double width, double height, double y,
        double phase, double seconds, int index)
    {
        var wave = seconds * (0.31 + phase * 0.24) + y * Math.Tau;
        var amplitude = height * (0.075 + phase * 0.09);
        var center = height * (0.21 + y * 0.39);
        var thickness = height * (0.09 + phase * 0.17);
        var left = center + Math.Sin(wave) * amplitude;
        var middle = center + Math.Sin(wave + 1.6) * amplitude;
        var right = center + Math.Sin(wave + 3.6) * amplitude;
        var ribbon = new StreamGeometry();
        using (var path = ribbon.Open())
        {
            path.BeginFigure(new Point(0, left), true, true);
            path.BezierTo(new Point(width * 0.13, left - amplitude),
                new Point(width * 0.35, middle + amplitude), new Point(width * 0.5, middle), true, false);
            path.BezierTo(new Point(width * 0.64, middle - amplitude),
                new Point(width * 0.86, right + amplitude), new Point(width, right), true, false);
            path.LineTo(new Point(width, right + thickness), true, false);
            path.BezierTo(new Point(width * 0.86, right + amplitude + thickness),
                new Point(width * 0.64, middle - amplitude + thickness),
                new Point(width * 0.5, middle + thickness), true, false);
            path.BezierTo(new Point(width * 0.35, middle + amplitude + thickness),
                new Point(width * 0.13, left - amplitude + thickness), new Point(0, left + thickness), true, false);
        }
        ribbon.Freeze();
        context.DrawGeometry(index % 2 == 0 ? soft : accent, null, ribbon);
    }

    private void DrawDigitalColumn(DrawingContext context, double x, double height, double y,
        double phase, double seconds, int index)
    {
        var length = 5 + (int)(phase * 9);
        var trackHeight = height + length * DigitalCellHeight;
        var travel = y * trackHeight + seconds * (85 + phase * 135);
        var head = travel % trackHeight;
        var frame = (int)(travel / DigitalCellHeight % DigitalCharacters.Length);
        for (var row = 0; row < length; row++)
        {
            var position = head - row * DigitalCellHeight;
            if (position < -DigitalCellHeight || position >= height)
                continue;
            var character = (index * 7 + row * 5 + frame) % DigitalCharacters.Length;
            var shade = row == 0 ? 0 : Math.Min(4, 1 + row * 4 / length);
            context.DrawImage(digitalGlyphs![shade, character],
                new Rect(x, position, DigitalCellWidth, DigitalCellHeight));
        }
    }

    private void EnsureDigitalGlyphs()
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (digitalGlyphs is not null && digitalDpi == dpi)
            return;

        digitalDpi = dpi;
        var tint = ParseTint(color) ?? Color.FromRgb(92, 255, 141);
        byte[] strengths = [245, 183, 131, 83, 42];
        digitalGlyphs = new DrawingImage[strengths.Length, DigitalCharacters.Length];
        for (var shade = 0; shade < strengths.Length; shade++)
        {
            var brush = Solid(tint, strengths[shade]);
            for (var i = 0; i < DigitalCharacters.Length; i++)
            {
                var glyph = new FormattedText(DigitalCharacters[i].ToString(),
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight, DigitalFont, 13, brush, dpi);
                var drawing = new DrawingGroup();
                using (var context = drawing.Open())
                {
                    context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, DigitalCellWidth, DigitalCellHeight));
                    context.DrawText(glyph, new Point());
                }
                var image = new DrawingImage(drawing);
                image.Freeze();
                digitalGlyphs[shade, i] = image;
            }
        }
    }

    private void SetPalette(Color? tint)
    {
        digitalGlyphs = null;
        switch (effect)
        {
            case DecorationEffect.Snow:
                body = Solid(tint ?? Color.FromRgb(247, 252, 255), 215);
                break;
            case DecorationEffect.Rain:
                line = Stroke(tint ?? Color.FromRgb(175, 217, 255), 135, 1.15);
                break;
            case DecorationEffect.Fireflies:
                soft = Solid(tint ?? Color.FromRgb(194, 236, 91), 66);
                body = Solid(tint ?? Color.FromRgb(232, 255, 157), 240);
                break;
            case DecorationEffect.Leaves:
                body = Solid(tint ?? Color.FromRgb(244, 141, 51), 205);
                accent = Solid(tint ?? Color.FromRgb(218, 71, 35), 175);
                line = Stroke(tint ?? Color.FromRgb(255, 205, 103), 123, 0.7);
                break;
            case DecorationEffect.Sakura:
                body = Solid(tint ?? Color.FromRgb(255, 187, 221), 230);
                accent = Solid(tint ?? Color.FromRgb(255, 224, 241), 210);
                soft = Solid(tint ?? Color.FromRgb(221, 103, 170), 116);
                break;
            case DecorationEffect.Meteors:
                body = Solid(tint ?? Color.FromRgb(235, 248, 255), 255);
                soft = Glow(tint ?? Color.FromRgb(130, 190, 255), 125);
                line = Stroke(tint ?? Color.FromRgb(117, 175, 255), 95, 1.2);
                highlight = Stroke(tint ?? Color.FromRgb(192, 231, 255), 211, 2);
                break;
            case DecorationEffect.Embers:
                body = Solid(tint ?? Color.FromRgb(255, 192, 104), 244);
                soft = Glow(tint ?? Color.FromRgb(255, 82, 32), 151);
                line = Stroke(tint ?? Color.FromRgb(255, 109, 45), 137, 0.85);
                break;
            case DecorationEffect.Bubbles:
                soft = Glow(tint ?? Color.FromRgb(118, 223, 252), 47);
                accent = Solid(tint ?? Color.FromRgb(219, 250, 255), 195);
                line = Stroke(tint ?? Color.FromRgb(154, 231, 255), 145, 1.05);
                break;
            case DecorationEffect.Fog:
                soft = Glow(tint ?? Color.FromRgb(203, 226, 244), 76);
                accent = Glow(tint ?? Color.FromRgb(154, 185, 213), 57);
                break;
            case DecorationEffect.Aurora:
                soft = AuroraGlow(tint ?? Color.FromRgb(85, 246, 174), 112);
                accent = AuroraGlow(tint ?? Color.FromRgb(153, 123, 255), 84);
                break;
            case DecorationEffect.Stardust:
                soft = Glow(tint ?? Color.FromRgb(171, 146, 255), 121);
                line = Stroke(tint ?? Color.FromRgb(227, 204, 255), 231, 0.8);
                highlight = Stroke(tint ?? Color.FromRgb(254, 236, 255), 246, 0.8);
                break;
            case DecorationEffect.WaterRipples:
                line = Stroke(tint ?? Color.FromRgb(128, 222, 252), 183, 1.25);
                highlight = Stroke(tint ?? Color.FromRgb(198, 238, 255), 113, 0.8);
                break;
        }
    }

    private static StreamGeometry CreateLeaf()
    {
        var leaf = new StreamGeometry();
        using (var path = leaf.Open())
        {
            path.BeginFigure(new Point(-8, 0), true, true);
            path.QuadraticBezierTo(new Point(-2, -9), new Point(9, 0), true, false);
            path.QuadraticBezierTo(new Point(-1, 7), new Point(-8, 0), true, false);
        }
        leaf.Freeze();
        return leaf;
    }

    private static Color? ParseTint(string? tint)
    {
        if (tint is null || tint.Length != 7 || tint[0] != '#'
            || !uint.TryParse(tint.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            return null;
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static SolidColorBrush Solid(Color color, byte alpha)
    {
        var brush = new SolidColorBrush(WithAlpha(color, alpha));
        brush.Freeze();
        return brush;
    }

    private static Pen Stroke(Color color, byte alpha, double width)
    {
        var pen = new Pen(Solid(color, alpha), width);
        pen.Freeze();
        return pen;
    }

    private static RadialGradientBrush Glow(Color color, byte alpha)
    {
        var brush = new RadialGradientBrush(WithAlpha(color, alpha), WithAlpha(color, 0));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush AuroraGlow(Color color, byte alpha)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(WithAlpha(color, 0), 0),
                new GradientStop(WithAlpha(color, alpha), 0.52),
                new GradientStop(WithAlpha(color, 0), 1)
            }
        };
        brush.Freeze();
        return brush;
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static double Wrap(double value, double range) => value - Math.Floor(value / range) * range;

    private static double Normalize(double multiplier) => double.IsFinite(multiplier) ? Math.Clamp(multiplier, 0.25, 2) : 1;
}
