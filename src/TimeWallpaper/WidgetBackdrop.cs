using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TimeWallpaper;

internal enum WallpaperPosition { Center, Tile, Stretch, Fit, Fill, Span }

internal sealed record WallpaperBackdropInfo(string? Path, WallpaperPosition Position, Color Color, BitmapSource? Frame = null);

internal sealed class WidgetBackdrop
{
    private string? imagePath;
    private DateTime imageWriteTime;
    private Pixels? still;
    private Pixels? pixels;
    private WallpaperPosition position;
    private Color color;
    private Rect display, area;

    public void Prepare(WallpaperBackdropInfo? info, DisplayBounds monitor, Rect desktop)
    {
        color = info?.Color ?? Colors.Black;
        position = info?.Position ?? WallpaperPosition.Stretch;
        display = new Rect(monitor.Left, monitor.Top, monitor.Width, monitor.Height);
        area = position == WallpaperPosition.Span && !desktop.IsEmpty ? desktop : display;
        if (info?.Frame is { } frame)
        {
            pixels = Pixels.TryRead(frame);
            position = WallpaperPosition.Stretch;
            area = display;
            return;
        }

        var path = info?.Path;
        DateTime modified = default;
        if (path != null)
        {
            try { modified = File.GetLastWriteTimeUtc(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                path = null;
            }
        }
        if (path != imagePath || modified != imageWriteTime)
        {
            imagePath = path;
            imageWriteTime = modified;
            still = null;
            if (path != null)
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                    still = Pixels.TryRead(decoder.Frames[0]);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                    or ArgumentException or InvalidOperationException or FormatException or System.Runtime.InteropServices.COMException) { }
            }
        }
        pixels = still;
    }

    public double Luminance(Rect region)
    {
        var background = Luma(color.R, color.G, color.B);
        if (pixels is not { } image || display.IsEmpty)
            return background;

        var target = area;
        if (position is WallpaperPosition.Center or WallpaperPosition.Fit or WallpaperPosition.Fill or WallpaperPosition.Span)
        {
            var xScale = area.Width / image.OriginalWidth;
            var yScale = area.Height / image.OriginalHeight;
            var scale = position switch
            {
                WallpaperPosition.Center => 1,
                WallpaperPosition.Fit => Math.Min(xScale, yScale),
                _ => Math.Max(xScale, yScale)
            };
            var width = image.OriginalWidth * scale;
            var height = image.OriginalHeight * scale;
            target = new Rect(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
        }

        double sum = 0;
        const int grid = 7;
        for (var row = 0; row < grid; row++)
        {
            for (var column = 0; column < grid; column++)
            {
                var x = display.X + (region.X + region.Width * (column + 0.5) / grid) * display.Width;
                var y = display.Y + (region.Y + region.Height * (row + 0.5) / grid) * display.Height;
                if (position == WallpaperPosition.Tile)
                {
                    sum += image.Sample((x - area.X) % image.OriginalWidth / image.OriginalWidth,
                        (y - area.Y) % image.OriginalHeight / image.OriginalHeight, background);
                }
                else
                {
                    sum += image.Sample((x - target.X) / target.Width, (y - target.Y) / target.Height, background);
                }
            }
        }
        return sum / (grid * grid);
    }

    public static bool LightText(double luminance, bool? previous = null) => previous switch
    {
        true => luminance < 0.23,
        false => luminance < 0.14,
        null => luminance < 0.179
    };

    private static double Luma(byte red, byte green, byte blue) =>
        0.2126 * Linear(red) + 0.7152 * Linear(green) + 0.0722 * Linear(blue);

    private static double Linear(byte channel)
    {
        var value = channel / 255d;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    private sealed record Pixels(int Width, int Height, int OriginalWidth, int OriginalHeight, byte[] Bgra)
    {
        public static Pixels? TryRead(BitmapSource source)
        {
            if (source.PixelWidth == 0 || source.PixelHeight == 0)
                return null;
            var scale = Math.Min(1, 128d / Math.Max(source.PixelWidth, source.PixelHeight));
            BitmapSource small = scale < 1 ? new TransformedBitmap(source, new ScaleTransform(scale, scale)) : source;
            if (small.Format != PixelFormats.Bgra32)
                small = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            var bytes = new byte[small.PixelWidth * small.PixelHeight * 4];
            small.CopyPixels(bytes, small.PixelWidth * 4, 0);
            return new Pixels(small.PixelWidth, small.PixelHeight, source.PixelWidth, source.PixelHeight, bytes);
        }

        public double Sample(double x, double y, double background)
        {
            if (!(x is >= 0 and < 1 && y is >= 0 and < 1))
                return background;
            var offset = 4 * ((int)(x * Width) + (int)(y * Height) * Width);
            var alpha = Bgra[offset + 3] / 255d;
            return Luma(Bgra[offset + 2], Bgra[offset + 1], Bgra[offset]) * alpha + background * (1 - alpha);
        }
    }
}
