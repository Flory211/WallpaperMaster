using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace TimeWallpaper;

internal sealed class RemapWindow : Window
{
    public string? TargetId { get; private set; }

    public RemapWindow(Display original, IReadOnlyList<Display> targets, Func<Display, string?> commit)
    {
        Title = "Переназначить правила";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 500;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height;

        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = $"Выбери подключённый монитор для всех правил «{original.Label}».",
            Margin = new Thickness(0, 0, 0, 10) });

        var list = new ComboBox { ItemsSource = targets, DisplayMemberPath = nameof(Display.Label) };
        System.Windows.Automation.AutomationProperties.SetName(list, "Новый монитор");
        panel.Children.Add(list);
        var error = new TextBlock { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0) };
        panel.Children.Add(buttons);
        buttons.Children.Add(new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var move = new Button { Content = "Переназначить", IsDefault = true, IsEnabled = false,
            Style = (Style)FindResource("PrimaryButton") };
        buttons.Children.Add(move);
        list.SelectionChanged += (_, _) => move.IsEnabled = list.SelectedItem is Display;
        move.Click += (_, _) =>
        {
            if (list.SelectedItem is not Display target)
                return;
            var problem = commit(target);
            if (problem != null)
            {
                error.Text = problem;
                error.Visibility = Visibility.Visible;
                error.BringIntoView();
                return;
            }

            TargetId = target.Id;
            DialogResult = true;
        };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}
