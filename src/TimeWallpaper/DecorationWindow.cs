using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TimeWallpaper.Core;

namespace TimeWallpaper;

internal sealed class DecorationWindow : Window
{
    private sealed record Monitor(string? Id, string Label);
    private sealed record EffectChoice(DecorationEffect Value, string Label);

    public DecorationOptions Result { get; private set; }

    public DecorationWindow(DecorationOptions options, IReadOnlyList<Display> displays)
    {
        Result = options;
        Title = "Виджеты и эффекты";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height;
        ResizeMode = ResizeMode.NoResize;

        var panel = new StackPanel { Margin = new Thickness(22) };
        var monitors = new List<Monitor> { new(null, "Все мониторы") };
        monitors.AddRange(displays.Where(display => display.Connected)
            .Select(display => new Monitor(display.Id, display.Label)));
        var monitor = monitors.FirstOrDefault(choice => Schedule.MonitorIds.Equals(choice.Id, options.MonitorId));
        if (monitor is null)
        {
            monitor = new Monitor(options.MonitorId, "Отключённый монитор");
            monitors.Add(monitor);
        }
        var screen = new ComboBox { ItemsSource = monitors, DisplayMemberPath = nameof(Monitor.Label), SelectedItem = monitor };
        AddChoice(panel, "Показывать на", screen);

        panel.Children.Add(new TextBlock { Text = "Виджеты", Margin = new Thickness(0, 16, 0, 4) });
        var clock = AddToggle(panel, "Часы", options.Clock);
        var date = AddToggle(panel, "Дата", options.Date);
        var next = AddToggle(panel, "Время следующей смены обоев", options.NextChange);

        EffectChoice[] effects =
        [
            new(DecorationEffect.None, "Без эффекта"),
            new(DecorationEffect.Snow, "Снег"),
            new(DecorationEffect.Rain, "Дождь"),
            new(DecorationEffect.Fireflies, "Светлячки")
        ];
        var effect = new ComboBox
        {
            ItemsSource = effects,
            DisplayMemberPath = nameof(EffectChoice.Label),
            SelectedItem = effects.FirstOrDefault(choice => choice.Value == options.Effect) ?? effects[0]
        };
        AddChoice(panel, "Эффект", effect, topMargin: 14);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var apply = new Button { Content = "Применить", IsDefault = true, Style = TryFindResource("PrimaryButton") as Style };
        apply.Click += (_, _) =>
        {
            Result = new DecorationOptions(clock.IsChecked == true, date.IsChecked == true, next.IsChecked == true,
                ((EffectChoice)effect.SelectedItem).Value, ((Monitor)screen.SelectedItem).Id);
            DialogResult = true;
        };
        buttons.Children.Add(apply);
        panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static void AddChoice(Panel panel, string label, ComboBox control, double topMargin = 0)
    {
        var title = new Label { Content = label, Target = control, Padding = new Thickness(0, topMargin, 0, 5) };
        title.SetResourceReference(ForegroundProperty, "TextBrush");
        panel.Children.Add(title);
        panel.Children.Add(control);
    }

    private static CheckBox AddToggle(Panel panel, string label, bool enabled)
    {
        var toggle = new CheckBox { Content = label, IsChecked = enabled, MinHeight = 28, Margin = new Thickness(0) };
        panel.Children.Add(toggle);
        return toggle;
    }
}
