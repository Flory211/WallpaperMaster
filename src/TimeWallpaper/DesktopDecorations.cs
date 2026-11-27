using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TimeWallpaper.Core;

namespace TimeWallpaper;

internal enum DecorationEffect
{
    None, Snow, Rain, Fireflies, Leaves, Sakura, Meteors, Embers, Bubbles, Fog, Aurora,
    Stardust, WaterRipples, DigitalRain
}

internal sealed record DecorationOptions(bool Clock = false, bool Date = false, bool NextChange = false,
    DecorationEffect Effect = DecorationEffect.None, string? MonitorId = null)
{
    public List<WidgetItem> Widgets { get; init; } = [];
    public string? EffectColor { get; init; }
    public double EffectDensity { get; init; } = 1;
    public double EffectSpeed { get; init; } = 1;
    public bool HasLegacyWidgets => Clock || Date || NextChange;
    public bool Enabled => HasLegacyWidgets || Widgets.Count != 0 || Effect != DecorationEffect.None;
}

internal sealed class DesktopDecorations : IDisposable
{
    private sealed record Overlay(DisplayBounds Bounds, HwndSource Window, DecorationView View);
    private readonly Dictionary<string, Overlay> overlays = new(Schedule.MonitorIds);
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer widgetTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly WidgetData data = new();
    private nint parent;
    private long retryShellAt;

    public string? Problem { get; private set; }

    public DesktopDecorations()
    {
        timer.Tick += AdvanceParticles;
        widgetTimer.Tick += UpdateLiveWidgets;
    }

    public void Update(DecorationOptions options, IReadOnlyList<Display> displays, IReadOnlyList<Rule> rules,
        DateTime now, Func<Display, bool, WallpaperBackdropInfo?>? backdrop = null)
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

        var desktop = Rect.Empty;
        foreach (var display in displays.Where(item => item.Connected && item.Bounds.Width > 0 && item.Bounds.Height > 0))
            desktop.Union(new Rect(display.Bounds.Left, display.Bounds.Top, display.Bounds.Width, display.Bounds.Height));

        var usesAutoTone = options.Widgets.Any(item => item.Tone == WidgetTone.Auto);
        var usesWallpaper = usesAutoTone || options.Widgets.Any(item => item.Kind is WidgetKind.Scene or WidgetKind.Photos);
        foreach (var display in selected)
        {
            if (!overlays.TryGetValue(display.Id, out var overlay))
            {
                HwndSource? window = null;
                try
                {
                    var view = new DecorationView(data);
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
            overlay.View.Update(options, now, next, display,
                usesWallpaper ? backdrop?.Invoke(display, usesAutoTone) : null, desktop, usesAutoTone);
        }

        timer.IsEnabled = overlays.Count > 0 && options.Effect != DecorationEffect.None;
        widgetTimer.IsEnabled = overlays.Count > 0 && options.Widgets.Any(item => DecorationView.IsLive(item.Kind));
    }

    private void AdvanceParticles(object? sender, EventArgs e)
    {
        foreach (var overlay in overlays.Values)
            overlay.View.AdvanceParticles();
    }

    private void UpdateLiveWidgets(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        foreach (var overlay in overlays.Values)
            overlay.View.DrawWidgets(now, liveOnly: true);
    }

    private void Clear()
    {
        timer.Stop();
        widgetTimer.Stop();
        foreach (var overlay in overlays.Values)
            overlay.Window.Dispose();
        overlays.Clear();
    }

    public void Dispose()
    {
        Clear();
        timer.Tick -= AdvanceParticles;
        widgetTimer.Tick -= UpdateLiveWidgets;
        data.Dispose();
    }

    private sealed class DecorationView : Grid
    {
        private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
        private readonly DesktopParticles particles = new();
        private readonly Canvas cards = new();
        private readonly Dictionary<Guid, WidgetCard> cardViews = [];
        private readonly WidgetBackdrop wallpaper = new();
        private readonly WidgetData data;
        private List<WidgetItem> items = [];
        private string? wallpaperPath;
        private readonly Border widget;
        private readonly TextBlock clock = Line(38, FontWeights.SemiBold, Brushes.White);
        private readonly TextBlock date = Line(15, FontWeights.Normal, Brushes.White);
        private readonly TextBlock next = Line(13, FontWeights.Normal, Brushes.Gainsboro);

        public DecorationView(WidgetData data)
        {
            this.data = data;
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
            Children.Add(cards);
            cards.SizeChanged += (_, _) => DrawWidgets(DateTime.Now);
        }

        public void Update(DecorationOptions options, DateTime now, DateTime? upcoming,
            Display display, WallpaperBackdropInfo? backdrop, Rect desktop, bool usesAutoTone)
        {
            particles.SetEffect(options.Effect, options.EffectColor, options.EffectDensity, options.EffectSpeed);
            widget.Visibility = options.HasLegacyWidgets ? Visibility.Visible : Visibility.Collapsed;
            SetLine(clock, options.Clock, now.ToString("HH:mm", Russian));
            SetLine(date, options.Date, now.ToString("dddd, d MMMM", Russian));
            var upcomingText = upcoming is not { } time ? "Нет запланированных смен"
                : time.Date == now.Date ? $"Следующая смена в {time:HH:mm}"
                : $"Следующая смена {time.ToString("d MMMM, HH:mm", Russian)}";
            SetLine(next, options.NextChange, upcomingText);
            items = options.Widgets;
            wallpaperPath = backdrop?.Path;
            if (usesAutoTone)
                wallpaper.Prepare(backdrop, display.Bounds, desktop);

            var desired = items.Select(item => item.Id).ToHashSet();
            foreach (var id in cardViews.Keys.Except(desired).ToArray())
            {
                cards.Children.Remove(cardViews[id]);
                cardViews.Remove(id);
            }
            DrawWidgets(now);
        }

        public void AdvanceParticles() => particles.InvalidateVisual();

        public static bool IsLive(WidgetKind kind) => kind is WidgetKind.Stopwatch or WidgetKind.FocusTimer
            or WidgetKind.Countdown or WidgetKind.Quote or WidgetKind.NowPlaying;

        public void DrawWidgets(DateTime now, bool liveOnly = false)
        {
            var width = cards.ActualWidth;
            var height = cards.ActualHeight;
            if (width <= 0 || height <= 0)
                return;
            foreach (var item in items)
            {
                if (liveOnly && !IsLive(item.Kind))
                    continue;
                if (!cardViews.TryGetValue(item.Id, out var card))
                {
                    card = new WidgetCard();
                    cardViews.Add(item.Id, card);
                    cards.Children.Add(card);
                }

                var scale = Math.Min(item.Scale, Math.Min(width / WidgetCard.BaseWidth, height / WidgetCard.BaseHeight));
                var w = WidgetCard.BaseWidth * scale;
                var h = WidgetCard.BaseHeight * scale;
                var x = item.X * (width - w);
                var y = item.Y * (height - h);
                card.Width = w;
                card.Height = h;
                Canvas.SetLeft(card, x);
                Canvas.SetTop(card, y);
                var luma = item.Tone == WidgetTone.Auto
                    ? wallpaper.Luminance(new Rect(x / width, y / height, w / width, h / height)) : 0;
                card.Update(item, data.Read(item, now, wallpaperPath), luma, now);
            }
        }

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

    private static SolidColorBrush Tint(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }
}
