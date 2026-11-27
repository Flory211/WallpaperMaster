using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TimeWallpaper;

internal sealed class WidgetCard : FrameworkElement
{
    public const double BaseWidth = 230;
    public const double BaseHeight = 136;

    private enum Layout
    {
        Big, Compact, Ring, Bar, Gauge, Columns, Line, Timeline, Grid, Heat, Dots,
        Pixels, Flip, Rows, Cards, Split, Clock, Hourglass, Sticky, Paper,
        Battery, Vertical, Photo, Polaroid, Gallery, Stack, Record, Marquee
    }

    private static Layout StyleOf(WidgetKind kind, int variant)
    {
        Layout[] styles = kind switch
        {
            WidgetKind.Calendar => [Layout.Grid, Layout.Timeline, Layout.Compact, Layout.Cards, Layout.Heat],
            WidgetKind.Countdown => [Layout.Big, Layout.Ring, Layout.Bar, Layout.Flip, Layout.Split],
            WidgetKind.FocusTimer => [Layout.Ring, Layout.Hourglass, Layout.Bar, Layout.Gauge, Layout.Pixels],
            WidgetKind.Stopwatch => [Layout.Big, Layout.Clock, Layout.Timeline, Layout.Compact, Layout.Cards],
            WidgetKind.Note => [Layout.Sticky, Layout.Paper, Layout.Big, Layout.Compact, Layout.Pixels],
            WidgetKind.Todo => [Layout.Rows, Layout.Compact, Layout.Split, Layout.Cards, Layout.Ring],
            WidgetKind.Habit => [Layout.Big, Layout.Grid, Layout.Dots, Layout.Bar, Layout.Heat],
            WidgetKind.WorldTime => [Layout.Split, Layout.Clock, Layout.Timeline, Layout.Cards, Layout.Bar],
            WidgetKind.Battery => [Layout.Battery, Layout.Ring, Layout.Vertical, Layout.Big, Layout.Line],
            WidgetKind.Cpu => [Layout.Gauge, Layout.Columns, Layout.Line, Layout.Big, Layout.Bar],
            WidgetKind.Memory => [Layout.Ring, Layout.Bar, Layout.Split, Layout.Pixels, Layout.Line],
            WidgetKind.Storage => [Layout.Cards, Layout.Ring, Layout.Columns, Layout.Rows, Layout.Compact],
            WidgetKind.Network => [Layout.Split, Layout.Line, Layout.Big, Layout.Columns, Layout.Compact],
            WidgetKind.NowPlaying => [Layout.Photo, Layout.Big, Layout.Compact, Layout.Bar, Layout.Record],
            WidgetKind.Photos => [Layout.Photo, Layout.Polaroid, Layout.Gallery, Layout.Timeline, Layout.Stack],
            WidgetKind.Quote => [Layout.Cards, Layout.Marquee, Layout.Big, Layout.Sticky, Layout.Paper],
            WidgetKind.Scene => [Layout.Big, Layout.Photo, Layout.Split, Layout.Gallery, Layout.Timeline],
            WidgetKind.YearProgress => [Layout.Bar, Layout.Ring, Layout.Heat, Layout.Timeline, Layout.Big],
            WidgetKind.WeekPlan => [Layout.Grid, Layout.Timeline, Layout.Cards, Layout.Rows, Layout.Heat],
            WidgetKind.Uptime => [Layout.Big, Layout.Compact, Layout.Ring, Layout.Timeline, Layout.Split],
            _ => [Layout.Big, Layout.Compact, Layout.Bar, Layout.Cards, Layout.Rows]
        };
        return styles[Math.Clamp(variant, 0, 4)];
    }

    private WidgetItem? item;
    private WidgetReading? value;
    private bool white = true;
    private bool hasTone;
    private DateTime now;
    private string? cachedPhoto;
    private ImageSource? photo;
    private readonly Dictionary<string, ImageSource?> gallery = new(StringComparer.OrdinalIgnoreCase);

    public void Update(WidgetItem settings, WidgetReading reading, double backgroundLuma, DateTime currentTime)
    {
        var contrast = settings.Tone switch
        {
            WidgetTone.Light => true,
            WidgetTone.Dark => false,
            _ => WidgetBackdrop.LightText(backgroundLuma, hasTone && item?.Tone == WidgetTone.Auto ? white : null)
        };
        hasTone = true;
        if (item == settings && white == contrast && value is { } previous && previous.Value == reading.Value
            && previous.Detail == reading.Detail && previous.Progress == reading.Progress
            && previous.Lines == null && reading.Lines == null && previous.Samples == null && reading.Samples == null
            && previous.ImagePaths == null && reading.ImagePaths == null && previous.ImagePath == reading.ImagePath
            && settings.Kind is not (WidgetKind.Quote or WidgetKind.NowPlaying or WidgetKind.WorldTime or WidgetKind.Stopwatch))
            return;

        item = settings;
        value = reading;
        white = contrast;
        now = currentTime;
        Opacity = settings.Opacity;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (item is not { } settings || value is not { } read || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.PushTransform(new ScaleTransform(ActualWidth / BaseWidth, ActualHeight / BaseHeight));
        var fore = white ? Brushes.White : Brushes.Black;
        var shade = white ? Colors.Black : Colors.White;
        var ink = new SolidColorBrush(Color.FromArgb(185, shade.R, shade.G, shade.B));
        var card = new SolidColorBrush(Color.FromArgb(105, shade.R, shade.G, shade.B));
        var accent = new SolidColorBrush((Color)ColorConverter.ConvertFromString(settings.Color));
        var muted = new SolidColorBrush(Color.FromArgb(125, accent.Color.R, accent.Color.G, accent.Color.B));
        var edge = new Pen(muted, 1);
        var layout = StyleOf(settings.Kind, settings.Variant);
        var progress = read.Progress is { } fraction && double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : (double?)null;
        var lines = read.Lines?.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray() ?? [];
        var label = WidgetCatalog.Title(settings.Kind);
        var mainText = settings.Kind == WidgetKind.Note && lines.Length > 0
            ? string.Join("\n", lines.Take(4)) : read.Value;
        var detail = settings.Kind == WidgetKind.Note && lines.Length > 0 ? "" : read.Detail;

        void Text(string? text, double x, double y, double size, double width, bool bold = false, int rows = 1)
        {
            if (string.IsNullOrWhiteSpace(text) || width < 1)
                return;
            var labelText = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                size, fore, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = width,
                MaxLineCount = rows,
                Trimming = TextTrimming.CharacterEllipsis
            };
            var origin = new Point(x, y);
            var shape = labelText.BuildGeometry(origin);
            dc.DrawGeometry(null, new Pen(ink, 1.5), shape);
            dc.DrawText(labelText, origin);
        }

        void Track(double x, double y, double width, double height)
        {
            dc.DrawRoundedRectangle(card, edge, new Rect(x, y, width, height), 4, 4);
            if (progress > 0)
                dc.DrawRoundedRectangle(accent, null, new Rect(x, y, width * progress.Value, height), 4, 4);
        }

        void Arc(Point center, double radius, double start, double extent, Brush brush, double width)
        {
            if (extent <= 0)
                return;
            var end = start + Math.Min(extent, Math.Tau - 0.0001);
            var geo = new StreamGeometry();
            using (var path = geo.Open())
            {
                path.BeginFigure(new Point(center.X + radius * Math.Cos(start), center.Y + radius * Math.Sin(start)), false, false);
                path.ArcTo(new Point(center.X + radius * Math.Cos(end), center.Y + radius * Math.Sin(end)),
                    new Size(radius, radius), 0, extent > Math.PI, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, new Pen(brush, width)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
            }, geo);
        }

        void ImageAt(ImageSource? image, Rect rect, double radius = 5)
        {
            dc.DrawRoundedRectangle(accent, null, rect, radius, radius);
            if (image is not { Width: > 0, Height: > 0 })
                return;
            dc.PushClip(new RectangleGeometry(rect, radius, radius));
            var scale = Math.Max(rect.Width / image.Width, rect.Height / image.Height);
            var w = image.Width * scale;
            var h = image.Height * scale;
            dc.DrawImage(image, new Rect(rect.X + (rect.Width - w) / 2, rect.Y + (rect.Height - h) / 2, w, h));
            dc.Pop();
        }

        void Info(double x, double y, double width)
        {
            Text(read.Value, x, y, 22, width, true, 2);
            Text(read.Detail, x, y + 56, 11, width, rows: 2);
        }

        void Rows(double x, double y, double width, bool block = false)
        {
            if (lines.Length == 0)
            {
                if (block)
                {
                    dc.DrawRoundedRectangle(card, edge, new Rect(x, y, width, 54), 7, 7);
                    Text(read.Value, x + 8, y + 5, 15, width - 15, true, 2);
                    Text(read.Detail, x + 8, y + 34, 10, width - 15);
                }
                else
                    Info(x, y, width);
                return;
            }
            for (var i = 0; i < Math.Min(lines.Length, 4); i++)
            {
                if (block)
                    dc.DrawRoundedRectangle(card, edge, new Rect(x, y + i * 19, width, 17), 3, 3);
                Text(lines[i], x + (block ? 5 : 0), y + i * 19, 11, width - 7);
            }
        }

        void PhotoStrip(int count, bool tilted = false, bool film = false)
        {
            var paths = read.ImagePaths?.Take(count).ToArray() ?? [];
            if (paths.Length == 0 && read.ImagePath != null)
                paths = [read.ImagePath];
            var frames = paths.Length == 0 ? count : paths.Length;
            var width = tilted ? 80 : 200d / frames;
            if (film)
            {
                dc.DrawRoundedRectangle(ink, edge, new Rect(10, 33, 209, 72), 3, 3);
                for (var i = 0; i < 17; i++)
                {
                    dc.DrawRectangle(muted, null, new Rect(14 + 12 * i, 35, 5, 3));
                    dc.DrawRectangle(muted, null, new Rect(14 + 12 * i, 100, 5, 3));
                }
            }
            for (var i = 0; i < frames; i++)
            {
                var x = tilted ? 30 + i * 24 : 14 + i * width;
                if (tilted)
                    dc.PushTransform(new RotateTransform((i % 2 == 0 ? -1 : 1) * (8 - i), x + width / 2, 73));
                ImageAt(i < paths.Length ? ReadImage(paths[i]) : null,
                    new Rect(x, (film ? 40 : 37) + (tilted ? i * 2 : 0), width - 3, film ? 56 : 66));
                if (tilted)
                    dc.Pop();
            }
            Text(paths.Length == 0 ? read.Value : read.Detail, 14, 109, 11, 200);
        }

        dc.DrawRoundedRectangle(card, edge, new Rect(0.5, 0.5, 229, 135), 11, 11);
        dc.DrawRoundedRectangle(accent, null, new Rect(13, 15, 4, 12), 2, 2);
        Text(label, 23, 12, 12, 194, true);

        switch (layout)
        {
            case Layout.Big:
                Text(mainText, 14, 37, mainText.Length > 18 ? 19 : 29, 200, true, settings.Kind == WidgetKind.Note ? 4 : 2);
                Text(detail, 14, 98, 11, 200, rows: 2);
                break;
            case Layout.Compact:
                Text(mainText, 14, 40, settings.Kind == WidgetKind.Note ? 13 : 19, 200, true, settings.Kind == WidgetKind.Note ? 3 : 2);
                Text(detail, 14, 91, 11, 200);
                dc.DrawLine(edge, new Point(14, 85), new Point(215, 85));
                break;
            case Layout.Ring:
                Arc(new Point(54, 81), 32, -Math.PI / 2, Math.Tau, muted, 6);
                Arc(new Point(54, 81), 32, -Math.PI / 2, (progress ?? 0) * Math.Tau, accent, 6);
                Text(progress is { } p ? $"{p:P0}" : "—", 32, 72, 13, 52, true);
                Info(96, 42, 121);
                break;
            case Layout.Bar:
                Text(read.Value, 14, 37, 19, 200, true, 2);
                Track(14, 88, 201, 12);
                Text(read.Detail, 14, 107, 11, 200);
                break;
            case Layout.Gauge:
                Arc(new Point(53, 95), 34, Math.PI, Math.PI, muted, 6);
                Arc(new Point(53, 95), 34, Math.PI, (progress ?? 0) * Math.PI, accent, 6);
                var heading = Math.PI + (progress ?? 0) * Math.PI;
                dc.DrawLine(new Pen(accent, 2), new Point(53, 95),
                    new Point(53 + 27 * Math.Cos(heading), 95 + 27 * Math.Sin(heading)));
                Info(96, 40, 120);
                break;
            case Layout.Columns:
            case Layout.Line:
                Text(read.Value, 14, 33, 17, 200, true);
                var samples = (read.Samples ?? (progress is { } amount ? new[] { amount } : [])).TakeLast(40)
                    .Where(double.IsFinite).Select(sample => Math.Clamp(sample, 0, 1)).ToArray();
                dc.DrawLine(edge, new Point(14, 107), new Point(215, 107));
                for (var i = 0; i < samples.Length; i++)
                {
                    var step = 198d / Math.Max(1, samples.Length);
                    var x = 14 + step * i;
                    var y = 107 - samples[i] * 43;
                    if (layout == Layout.Columns || samples.Length == 1)
                        dc.DrawRectangle(accent, null, new Rect(x, y, Math.Max(1, Math.Min(step - 2, 17)), 107 - y));
                    else if (i > 0)
                        dc.DrawLine(new Pen(accent, 2), new Point(x - step, 107 - samples[i - 1] * 43), new Point(x, y));
                }
                Text(read.Detail, 14, 112, 10, 200);
                break;
            case Layout.Grid:
            case Layout.Heat:
                Text(read.Value, 14, 34, 15, 200, true);
                if (settings.Kind == WidgetKind.Calendar)
                {
                    var monthDays = DateTime.DaysInMonth(now.Year, now.Month);
                    var firstDay = ((int)new DateTime(now.Year, now.Month, 1).DayOfWeek + 6) % 7;
                    for (var day = 1; day <= monthDays; day++)
                    {
                        var slot = day + firstDay - 1;
                        var x = 14 + (slot % 7) * 29;
                        var y = 54 + (slot / 7) * 12;
                        if (day == now.Day || layout == Layout.Heat && slot % 7 >= 5)
                            dc.DrawRoundedRectangle(day == now.Day ? accent : muted, null, new Rect(x, y, 25, 12), 3, 3);
                        Text(day.ToString(CultureInfo.InvariantCulture), x + 4, y, 9, 20);
                    }
                }
                else
                {
                    var count = settings.Kind == WidgetKind.YearProgress ? 84 : 7;
                    var columns = count == 7 ? 7 : 14;
                    for (var i = 0; i < count; i++)
                    {
                        var x = 14 + (i % columns) * (200d / columns);
                        var y = 60 + (i / columns) * 8;
                        var filled = read.Samples is { } days && i < days.Count
                            && settings.Kind is WidgetKind.Habit or WidgetKind.WeekPlan
                            ? days[i] > 0 : i < Math.Round(count * (progress ?? 0));
                        dc.DrawRoundedRectangle(filled ? accent : layout == Layout.Heat ? muted : card, edge,
                            new Rect(x, y, 200d / columns - 3, count == 7 ? 23 : 6), 2, 2);
                        if (count == 7 && settings.Kind == WidgetKind.WeekPlan)
                            Text("Пн Вт Ср Чт Пт Сб Вс".Split(' ')[i], x + 4, y + 4, 10, 24);
                        else if (count == 7 && i < lines.Length)
                            Text(i.ToString(CultureInfo.InvariantCulture), x + 8, y + 4, 10, 24);
                    }
                    Text(read.Detail, 14, 111, 10, 200);
                }
                break;
            case Layout.Pixels:
            case Layout.Dots:
                Text(mainText, 14, 36, settings.Kind == WidgetKind.Note ? 13 : 18, 200, true, settings.Kind == WidgetKind.Note ? 3 : 2);
                for (var i = 0; i < 11; i++)
                {
                    var filled = i < Math.Round(11 * (progress ?? (layout == Layout.Pixels ? .45 : 0)));
                    var brush = filled ? accent : muted;
                    if (layout == Layout.Pixels)
                        dc.DrawRectangle(brush, null, new Rect(15 + i * 18, 94, 12, 9));
                    else
                        dc.DrawEllipse(brush, null, new Point(20 + i * 18, 97), 5, 5);
                }
                Text(detail, 14, 111, 10, 200);
                break;
            case Layout.Flip:
                dc.DrawRoundedRectangle(ink, edge, new Rect(14, 39, 202, 56), 5, 5);
                dc.DrawLine(edge, new Point(14, 67), new Point(216, 67));
                Text(read.Value, 23, 47, 24, 182, true);
                Text(read.Detail, 14, 105, 11, 200, rows: 2);
                break;
            case Layout.Rows:
                Rows(14, 37, 200);
                break;
            case Layout.Cards:
                Rows(14, 37, 200, block: true);
                break;
            case Layout.Split:
                dc.DrawLine(edge, new Point(117, 40), new Point(117, 114));
                if (lines.Length > 1)
                {
                    Text(lines[0], 15, 46, 14, 93, true, 3);
                    Text(lines[1], 125, 46, 14, 91, true, 3);
                }
                else
                {
                    Text(read.Value, 15, 48, 17, 94, true, 3);
                    Text(read.Detail, 125, 48, 12, 91, rows: 4);
                }
                break;
            case Layout.Clock:
                var center = new Point(52, 79);
                dc.DrawEllipse(null, edge, center, 30, 30);
                var hand = -Math.PI / 2 + (progress ?? now.Second / 60d) * Math.Tau;
                for (var i = 0; i < 12; i++)
                {
                    var tick = i * Math.Tau / 12;
                    dc.DrawEllipse(muted, null, new Point(center.X + 25 * Math.Cos(tick), center.Y + 25 * Math.Sin(tick)), 1.5, 1.5);
                }
                dc.DrawLine(new Pen(accent, 2), center, new Point(center.X + 24 * Math.Cos(hand), center.Y + 24 * Math.Sin(hand)));
                Info(92, 39, 123);
                break;
            case Layout.Hourglass:
                var hourglass = new StreamGeometry();
                using (var path = hourglass.Open())
                {
                    path.BeginFigure(new Point(26, 46), true, true);
                    path.PolyLineTo([new Point(79, 46), new Point(55, 78), new Point(79, 110), new Point(26, 110), new Point(49, 78)], true, false);
                }
                dc.DrawGeometry(muted, edge, hourglass);
                dc.PushClip(hourglass);
                dc.DrawRectangle(accent, null, new Rect(25, 110 - 64 * (progress ?? 0), 56, 64 * (progress ?? 0)));
                dc.Pop();
                Info(91, 40, 124);
                break;
            case Layout.Sticky:
            case Layout.Paper:
                if (layout == Layout.Sticky)
                {
                    dc.DrawRoundedRectangle(muted, null, new Rect(55, 31, 119, 7), 2, 2);
                    dc.DrawRectangle(accent, null, new Rect(206, 111, 9, 9));
                }
                else
                {
                    for (var y = 51; y < 122; y += 15)
                        dc.DrawLine(edge, new Point(14, y), new Point(215, y));
                    dc.DrawLine(edge, new Point(24, 38), new Point(24, 123));
                }
                Text(mainText, 30, 42, settings.Kind == WidgetKind.Note ? 15 : 17, 180, true, 4);
                Text(detail, 30, 108, 10, 178);
                break;
            case Layout.Battery:
            case Layout.Vertical:
                var battery = layout == Layout.Battery ? new Rect(14, 58, 82, 45) : new Rect(33, 42, 36, 71);
                dc.DrawRoundedRectangle(card, edge, battery, 5, 5);
                dc.DrawRectangle(accent, null, layout == Layout.Battery
                    ? new Rect(97, 70, 5, 19) : new Rect(43, 37, 16, 5));
                if (progress is { } charge)
                {
                    var filling = layout == Layout.Battery
                        ? new Rect(battery.X + 4, battery.Y + 4, (battery.Width - 8) * charge, battery.Height - 8)
                        : new Rect(battery.X + 4, battery.Bottom - 4 - (battery.Height - 8) * charge,
                            battery.Width - 8, (battery.Height - 8) * charge);
                    dc.DrawRoundedRectangle(accent, null, filling, 3, 3);
                }
                Info(109, 43, 107);
                break;
            case Layout.Photo:
            case Layout.Polaroid:
                if (read.ImagePath != null || settings.Kind is WidgetKind.Photos or WidgetKind.Scene)
                {
                    var polaroid = layout == Layout.Polaroid;
                    if (polaroid)
                        dc.DrawRoundedRectangle(ink, edge, new Rect(15, 35, 111, 88), 4, 4);
                    ImageAt(read.ImagePath is { } photoPath ? ReadImage(photoPath) : null,
                        new Rect(19, 39, polaroid ? 103 : 96, polaroid ? 67 : 76));
                    Text(read.Value, 129, 42, 14, 83, true, 3);
                    Text(read.Detail, 129, 101, 10, 83, rows: 2);
                }
                else
                    Info(14, 38, 200);
                break;
            case Layout.Gallery:
                PhotoStrip(5);
                break;
            case Layout.Stack:
                PhotoStrip(4, tilted: true);
                break;
            case Layout.Record:
                var disc = new Point(57, 80);
                dc.DrawEllipse(ink, edge, disc, 35, 35);
                for (var radius = 12; radius <= 32; radius += 5)
                    dc.DrawEllipse(null, edge, disc, radius, radius);
                dc.DrawEllipse(accent, null, disc, 11, 11);
                var rotation = now.TimeOfDay.TotalSeconds * Math.Tau * 0.5;
                dc.DrawEllipse(fore, null, new Point(disc.X + Math.Cos(rotation) * 8, disc.Y + Math.Sin(rotation) * 8), 2, 2);
                Info(100, 40, 116);
                break;
            case Layout.Marquee:
                dc.PushClip(new RectangleGeometry(new Rect(14, 42, 202, 52)));
                var scroll = read.Value.Length > 30 ? 36 * (now.TimeOfDay.TotalSeconds % 7) : 0;
                Text(read.Value, 14 - scroll, 51, 18, 450, true);
                dc.Pop();
                Text(read.Detail, 14, 104, 10, 200);
                break;
            case Layout.Timeline:
                if (settings.Kind is WidgetKind.Photos or WidgetKind.Scene)
                {
                    PhotoStrip(5, film: true);
                    break;
                }
                Text(read.Value, 14, 38, 18, 200, true, 2);
                var total = settings.Kind is WidgetKind.Calendar or WidgetKind.WeekPlan ? 7 : settings.Kind == WidgetKind.YearProgress ? 12 : 6;
                dc.DrawLine(edge, new Point(19, 92), new Point(211, 92));
                for (var i = 0; i < total; i++)
                {
                    var filled = i <= (progress ?? 0) * (total - 1);
                    dc.DrawEllipse(filled ? accent : muted, null, new Point(19 + i * 192d / (total - 1), 92), 4, 4);
                }
                Text(lines.FirstOrDefault() ?? read.Detail, 14, 106, 10, 200);
                break;
        }

        dc.Pop();
        dc.Pop();
    }

    private ImageSource? ReadImage(string path)
    {
        if (path == cachedPhoto)
            return photo;
        if (gallery.TryGetValue(path, out var cached))
            return cached;
        ImageSource? image = null;
        try
        {
            if (File.Exists(path))
                image = WallpaperScheduler.LoadPreview(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or InvalidOperationException or FormatException or System.Runtime.InteropServices.COMException) { }
        if (gallery.Count >= 8)
            gallery.Clear();
        gallery[path] = image;
        cachedPhoto = path;
        photo = image;
        return image;
    }
}
