using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TimeWallpaper.Core;
using Forms = System.Windows.Forms;

namespace TimeWallpaper;

internal sealed class DecorationWindow : Window
{
    private sealed record Monitor(string? Id, string Label, DisplayBounds Bounds = default);
    private sealed record EffectChoice(DecorationEffect Value, string Label);
    private sealed record DialogOwner(nint Handle) : Forms.IWin32Window;

    public DecorationOptions Result { get; private set; }

    public DecorationWindow(DecorationOptions options, IReadOnlyList<Display> displays,
        Func<Display, string?>? wallpaperPath = null)
    {
        Result = options;
        Title = "Виджеты и эффекты";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        Width = Math.Min(940, MaxWidth);
        Height = Math.Min(735, MaxHeight);
        MinWidth = Math.Min(680, MaxWidth);
        MinHeight = Math.Min(465, MaxHeight);

        var surface = new DockPanel { Margin = new Thickness(18, 14, 18, 14) };
        var connected = displays.Where(display => display.Connected).ToArray();
        var primary = connected.FirstOrDefault(display => display.Bounds is { Left: 0, Top: 0 })
            ?? connected.FirstOrDefault();
        var monitors = new List<Monitor> { new(null, "Все мониторы", primary?.Bounds ?? default) };
        monitors.AddRange(connected.Select(display => new Monitor(display.Id, display.Label, display.Bounds)));
        var monitor = monitors.FirstOrDefault(choice => Schedule.MonitorIds.Equals(choice.Id, options.MonitorId));
        if (monitor is null)
        {
            monitor = new Monitor(options.MonitorId, "Отключённый монитор");
            monitors.Add(monitor);
        }
        var monitorPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var screen = new ComboBox { ItemsSource = monitors, DisplayMemberPath = nameof(Monitor.Label), SelectedItem = monitor };
        AddField(monitorPanel, "Показывать на", screen);
        DockPanel.SetDock(monitorPanel, Dock.Top);
        surface.Children.Add(monitorPanel);

        var tabs = new TabControl();
        tabs.SetResourceReference(Control.BackgroundProperty, "PageBrush");
        tabs.SetResourceReference(Control.BorderBrushProperty, "LineBrush");
        tabs.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        var widgetEditor = new WidgetEditor(options.Widgets);
        Closed += (_, _) => widgetEditor.Dispose();
        void SetPreviewDisplay(Monitor choice)
        {
            var display = choice.Id is null ? primary : connected.FirstOrDefault(item => Schedule.MonitorIds.Equals(item.Id, choice.Id));
            widgetEditor.SetDisplay(choice.Bounds, display is null ? null : wallpaperPath?.Invoke(display));
        }
        SetPreviewDisplay(monitor);
        screen.SelectionChanged += (_, _) =>
        {
            if (screen.SelectedItem is Monitor choice)
                SetPreviewDisplay(choice);
        };
        var widgets = new DockPanel { Margin = new Thickness(12) };
        var legacy = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var clock = AddToggle(legacy, "Часы", options.Clock);
        var date = AddToggle(legacy, "Дата", options.Date);
        var next = AddToggle(legacy, "Следующая смена обоев", options.NextChange);
        void UpdateLegacy() => widgetEditor.SetLegacy(clock.IsChecked == true, date.IsChecked == true, next.IsChecked == true);
        clock.Click += (_, _) => UpdateLegacy();
        date.Click += (_, _) => UpdateLegacy();
        next.Click += (_, _) => UpdateLegacy();
        UpdateLegacy();
        DockPanel.SetDock(legacy, Dock.Top);
        widgets.Children.Add(legacy);
        widgets.Children.Add(widgetEditor);
        tabs.Items.Add(new TabItem { Header = "Виджеты", Content = widgets });

        EffectChoice[] effects =
        [
            new(DecorationEffect.None, "Без эффекта"),
            new(DecorationEffect.Snow, "Снег"),
            new(DecorationEffect.Rain, "Дождь"),
            new(DecorationEffect.Fireflies, "Светлячки"),
            new(DecorationEffect.Leaves, "Листопад"),
            new(DecorationEffect.Sakura, "Лепестки сакуры"),
            new(DecorationEffect.Meteors, "Метеоры"),
            new(DecorationEffect.Embers, "Искры"),
            new(DecorationEffect.Bubbles, "Пузырьки"),
            new(DecorationEffect.Fog, "Туман"),
            new(DecorationEffect.Aurora, "Северное сияние"),
            new(DecorationEffect.Stardust, "Звёздная пыль"),
            new(DecorationEffect.WaterRipples, "Круги на воде"),
            new(DecorationEffect.DigitalRain, "Цифровой дождь")
        ];
        var effectPanel = new StackPanel { Width = 280, Margin = new Thickness(14) };
        var effect = new ComboBox
        {
            ItemsSource = effects,
            DisplayMemberPath = nameof(EffectChoice.Label),
            SelectedItem = effects.FirstOrDefault(choice => choice.Value == options.Effect) ?? effects[0]
        };
        AddField(effectPanel, "Эффект", effect);
        var effectSettings = new StackPanel();
        var effectColor = new TextBox { Text = options.EffectColor ?? "", MaxLength = 7 };
        var effectColorError = AddColor(effectSettings, "Цвет эффекта · пустое поле использует цвет эффекта по умолчанию",
            effectColor, allowEmpty: true);
        var effectSpeed = AddSlider(effectSettings, "Скорость", 0.25, 2, options.EffectSpeed, times: true);
        var effectDensity = AddSlider(effectSettings, "Плотность", 0.25, 2, options.EffectDensity, times: true);
        var effectPreview = new DesktopParticles { IsHitTestVisible = false, ClipToBounds = true };
        var effectFrame = new Border
        {
            Child = effectPreview, Background = new SolidColorBrush(Color.FromRgb(23, 39, 48)),
            CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 14, 14, 14)
        };
        var previewAnimation = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
        previewAnimation.Tick += (_, _) => effectPreview.InvalidateVisual();
        void UpdateEffect()
        {
            var value = ((EffectChoice)effect.SelectedItem).Value;
            effectSettings.IsEnabled = value != DecorationEffect.None;
            effectPreview.SetEffect(value, WidgetColors.IsHex(effectColor.Text) ? effectColor.Text : null,
                effectDensity.Value, effectSpeed.Value);
            previewAnimation.IsEnabled = effectFrame.IsVisible && effectSettings.IsEnabled;
        }
        effect.SelectionChanged += (_, _) => UpdateEffect();
        effectColor.TextChanged += (_, _) => UpdateEffect();
        effectSpeed.ValueChanged += (_, _) => UpdateEffect();
        effectDensity.ValueChanged += (_, _) => UpdateEffect();
        effectFrame.IsVisibleChanged += (_, _) => UpdateEffect();
        Closed += (_, _) => previewAnimation.Stop();
        UpdateEffect();
        effectPanel.Children.Add(effectSettings);
        var effectsPage = new DockPanel();
        var effectScroller = new ScrollViewer { Content = effectPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(effectScroller, Dock.Left);
        effectsPage.Children.Add(effectScroller);
        effectsPage.Children.Add(effectFrame);
        tabs.Items.Add(new TabItem { Header = "Эффекты", Content = effectsPage });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var apply = new Button { Content = "Применить", IsDefault = true, Style = TryFindResource("PrimaryButton") as Style };
        apply.Click += (_, _) =>
        {
            if (!widgetEditor.Validate())
            {
                tabs.SelectedIndex = 0;
                widgetEditor.FocusColor();
                return;
            }
            if (effectSettings.IsEnabled && effectColorError.Visibility == Visibility.Visible)
            {
                tabs.SelectedIndex = 1;
                effectColor.Focus();
                return;
            }

            Result = new DecorationOptions(clock.IsChecked == true, date.IsChecked == true, next.IsChecked == true,
                ((EffectChoice)effect.SelectedItem).Value, ((Monitor)screen.SelectedItem).Id)
            {
                Widgets = widgetEditor.GetWidgets(),
                EffectColor = WidgetColors.IsHex(effectColor.Text) ? effectColor.Text.ToUpperInvariant() : null,
                EffectSpeed = effectSpeed.Value,
                EffectDensity = effectDensity.Value
            };
            DialogResult = true;
        };
        buttons.Children.Add(apply);
        DockPanel.SetDock(buttons, Dock.Bottom);
        surface.Children.Add(buttons);
        surface.Children.Add(tabs);
        Content = surface;
    }

    internal static void AddField(Panel panel, string label, FrameworkElement control)
    {
        var title = new Label
        {
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            Target = control, Padding = new Thickness(0, 0, 0, 4)
        };
        title.SetResourceReference(ForegroundProperty, "TextBrush");
        AutomationProperties.SetName(control, label);
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        row.Children.Add(title);
        row.Children.Add(control);
        panel.Children.Add(row);
    }

    internal static Slider AddSlider(Panel panel, string label, double minimum, double maximum, double value, bool times = false)
    {
        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : 1,
            TickFrequency = 0.05,
            IsSnapToTickEnabled = true,
            SmallChange = 0.05,
            LargeChange = 0.15,
            VerticalAlignment = VerticalAlignment.Center
        };
        var number = new TextBlock { Width = 56, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        void UpdateNumber() => number.Text = times ? $"{slider.Value:0.##}×" : $"{slider.Value:P0}";
        slider.ValueChanged += (_, _) => UpdateNumber();
        UpdateNumber();
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(number, Dock.Right);
        row.Children.Add(number);
        row.Children.Add(slider);
        AddField(panel, label, row);
        AutomationProperties.SetName(slider, label);
        return slider;
    }

    internal static TextBlock AddColor(Panel panel, string label, TextBox field, bool allowEmpty = false)
    {
        var pick = new Button { Content = "Выбрать…", Margin = new Thickness(6, 0, 0, 0) };
        pick.Click += (_, _) =>
        {
            var owner = Window.GetWindow(field);
            if (owner is null)
                return;
            using var picker = new Forms.ColorDialog { FullOpen = true };
            if (WidgetColors.IsHex(field.Text))
                picker.Color = System.Drawing.ColorTranslator.FromHtml(field.Text);
            if (picker.ShowDialog(new DialogOwner(new WindowInteropHelper(owner).Handle)) == Forms.DialogResult.OK)
                field.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
        };
        var row = new DockPanel();
        DockPanel.SetDock(pick, Dock.Right);
        row.Children.Add(pick);
        row.Children.Add(field);
        AddField(panel, label, row);
        AutomationProperties.SetName(field, label);

        var error = new TextBlock
        {
            Text = "Введите цвет в формате #RRGGBB, например #006B60.",
            Foreground = Brushes.IndianRed,
            Margin = new Thickness(0, -6, 0, 10)
        };
        void ShowError() => error.Visibility = WidgetColors.IsHex(field.Text) || (allowEmpty && field.Text.Length == 0)
            ? Visibility.Collapsed : Visibility.Visible;
        field.TextChanged += (_, _) => ShowError();
        ShowError();
        panel.Children.Add(error);
        return error;
    }

    private static CheckBox AddToggle(Panel panel, string label, bool enabled)
    {
        var toggle = new CheckBox { Content = label, IsChecked = enabled, MinHeight = 28, Margin = new Thickness(0, 0, 16, 0) };
        panel.Children.Add(toggle);
        return toggle;
    }
}
