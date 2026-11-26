using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TimeWallpaper.Core;

namespace TimeWallpaper;

internal enum DecorationEffect { None, Snow, Rain, Fireflies }

internal sealed record DecorationOptions(bool Clock = false, bool Date = false, bool NextChange = false,
    DecorationEffect Effect = DecorationEffect.None, string? MonitorId = null)
{
    public bool HasWidgets => Clock || Date || NextChange;
    public bool Enabled => HasWidgets || Effect != DecorationEffect.None;
}

internal sealed class DesktopDecorations : IDisposable
{
    private sealed record Overlay(DisplayBounds Bounds, HwndSource Window, DecorationView View);
    private readonly Dictionary<string, Overlay> overlays = new(Schedule.MonitorIds);
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
    private nint parent;
    private long retryShellAt;

    public string? Problem { get; private set; }

    public DesktopDecorations() => timer.Tick += AdvanceParticles;

    public void Update(DecorationOptions options, IReadOnlyList<Display> displays, IReadOnlyList<Rule> rules, DateTime now)
    {
        Problem = null;
        var selected = options.Enabled
            ? displays.Where(display => display.Connected && display.Bounds.Width > 0 && display.Bounds.Height > 0
                && (options.MonitorId is null || Schedule.MonitorIds.Equals(options.MonitorId, display.Id))).ToArray()
            : [];
        if (selected.Length == 0)
        {
            Clear();
            retryShellAt = 0;
            return;
        }

        var currentParent = DesktopLayer.Find(createIfMissing: false);
        var tick = Environment.TickCount64;
        if (currentParent == 0 && tick >= retryShellAt)
        {
            currentParent = DesktopLayer.Find();
            retryShellAt = tick + 30_000;
        }
        if (currentParent != parent)
        {
            Clear();
            parent = currentParent;
        }
        if (parent == 0)
        {
            Problem = "Не удалось добавить виджеты и эффекты на рабочий стол Windows.";
            return;
        }
        retryShellAt = 0;

        foreach (var id in overlays.Keys.ToArray())
        {
            var overlay = overlays[id];
            if (overlay.Window.IsDisposed || !DesktopLayer.IsWindowVisible(overlay.Window.Handle)
                || !selected.Any(d => Schedule.MonitorIds.Equals(d.Id, id) && d.Bounds == overlay.Bounds))
            {
                overlays.Remove(id);
                overlay.Window.Dispose();
            }
        }

        foreach (var display in selected)
        {
            if (!overlays.TryGetValue(display.Id, out var overlay))
            {
                HwndSource? window = null;
                try
                {
                    var view = new DecorationView();
                    window = DesktopLayer.CreateSurface(parent, display.Bounds, "WallpaperMaster · Виджеты и эффекты",
                        transparent: true);
                    window.RootVisual = view;
                    overlay = new Overlay(display.Bounds, window, view);
                    overlays.Add(display.Id, overlay);
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                {
                    window?.Dispose();
                    Problem = "Не удалось показать виджеты и эффекты на мониторе.";
                    continue;
                }
            }
            var next = options.NextChange ? Schedule.Next(rules, display.Id, now) : null;
            overlay.View.Update(options, now, next);
        }

        timer.IsEnabled = overlays.Count > 0 && options.Effect != DecorationEffect.None;
    }

    private void AdvanceParticles(object? sender, EventArgs e)
    {
        foreach (var overlay in overlays.Values)
            overlay.View.AdvanceParticles();
    }

    private void Clear()
    {
        timer.Stop();
        foreach (var overlay in overlays.Values)
            overlay.Window.Dispose();
        overlays.Clear();
    }

    public void Dispose()
    {
        Clear();
        timer.Tick -= AdvanceParticles;
    }

    private sealed class DecorationView : Grid
    {
        private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
        private readonly Particles particles = new();
        private readonly Border widget;
        private readonly TextBlock clock = Line(38, FontWeights.SemiBold, Brushes.White);
        private readonly TextBlock date = Line(15, FontWeights.Normal, Brushes.White);
        private readonly TextBlock next = Line(13, FontWeights.Normal, Brushes.Gainsboro);

        public DecorationView()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            Children.Add(particles);
            var lines = new StackPanel();
            lines.Children.Add(clock);
            lines.Children.Add(date);
            lines.Children.Add(next);
            next.Margin = new Thickness(0, 4, 0, 0);
            widget = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(16, 24, 24, 0),
                Padding = new Thickness(19, 12, 19, 15),
                CornerRadius = new CornerRadius(14),
                Background = Tint(198, 15, 26, 36),
                BorderBrush = Tint(85, 255, 255, 255),
                BorderThickness = new Thickness(1),
                Child = lines
            };
            Children.Add(widget);
        }

        public void Update(DecorationOptions options, DateTime now, DateTime? upcoming)
        {
            particles.SetEffect(options.Effect);
            widget.Visibility = options.HasWidgets ? Visibility.Visible : Visibility.Collapsed;
            SetLine(clock, options.Clock, now.ToString("HH:mm", Russian));
            SetLine(date, options.Date, now.ToString("dddd, d MMMM", Russian));
            var upcomingText = upcoming is not { } time ? "Нет запланированных смен"
                : time.Date == now.Date ? $"Следующая смена в {time:HH:mm}"
                : $"Следующая смена {time.ToString("d MMMM, HH:mm", Russian)}";
            SetLine(next, options.NextChange, upcomingText);
        }

        public void AdvanceParticles() => particles.InvalidateVisual();

        private static TextBlock Line(double size, FontWeight weight, Brush brush) => new()
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = size,
            FontWeight = weight,
            Foreground = brush,
            TextAlignment = TextAlignment.Right
        };

        private static void SetLine(TextBlock line, bool visible, string value)
        {
            line.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible && line.Text != value)
                line.Text = value;
        }
    }

    private sealed class Particles : FrameworkElement
    {
        private static readonly Brush Flake = Tint(215, 247, 252, 255);
        private static readonly Brush Glow = Tint(66, 194, 236, 91);
        private static readonly Brush Light = Tint(240, 232, 255, 157);
        private static readonly Pen Raindrop = new(Tint(135, 175, 217, 255), 1.15);
        private readonly (double X, double Y, double Phase)[] seeds = Enumerable.Range(0, 135)
            .Select(_ => (Random.Shared.NextDouble(), Random.Shared.NextDouble(), Random.Shared.NextDouble())).ToArray();
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private DecorationEffect effect;

        public void SetEffect(DecorationEffect value)
        {
            if (value == effect)
                return;
            effect = value;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext context)
        {
            if (effect == DecorationEffect.None || ActualWidth <= 0 || ActualHeight <= 0)
                return;
            var seconds = elapsed.Elapsed.TotalSeconds;
            var count = Math.Min(seeds.Length, (int)Math.Clamp(ActualWidth * ActualHeight / 16_000, 16, seeds.Length));
            if (effect == DecorationEffect.Fireflies)
                count = Math.Max(9, count / 3);

            for (var i = 0; i < count; i++)
            {
                var (x, y, phase) = seeds[i];
                var startX = x * ActualWidth;
                var startY = y * (ActualHeight + 36);
                var wave = phase * Math.Tau + seconds * (0.6 + phase);
                switch (effect)
                {
                    case DecorationEffect.Snow:
                        var size = 1 + phase * 2.2;
                        var center = new Point(startX + Math.Sin(wave) * 12,
                            (startY + seconds * (18 + phase * 46)) % (ActualHeight + 36) - 18);
                        context.DrawEllipse(Flake, null, center, size, size);
                        break;
                    case DecorationEffect.Rain:
                        var head = new Point(startX, (startY + seconds * (365 + phase * 260)) % (ActualHeight + 36) - 18);
                        context.DrawLine(Raindrop, head, new Point(head.X + 3 + phase * 5, head.Y - 8 - phase * 13));
                        break;
                    case DecorationEffect.Fireflies:
                        var light = new Point(startX + Math.Sin(wave) * 19,
                            y * ActualHeight + Math.Cos(wave * 0.58) * 13);
                        var radius = 1.1 + phase * 1.4;
                        context.PushOpacity(0.25 + (1 + Math.Sin(wave * 1.5)) * 0.37);
                        context.DrawEllipse(Glow, null, light, radius * 2.6, radius * 2.6);
                        context.DrawEllipse(Light, null, light, radius, radius);
                        context.Pop();
                        break;
                }
            }
        }
    }

    private static SolidColorBrush Tint(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }
}
