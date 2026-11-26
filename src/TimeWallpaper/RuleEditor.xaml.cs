using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TimeWallpaper.Core;

namespace TimeWallpaper;

public partial class RuleEditor : Window
{
    private sealed record FrameOption(SceneFrame Frame, string Label);
    private readonly Guid id;
    private readonly Func<Rule, string?> commit;
    private bool initialized;

    internal Rule? Result { get; private set; }

    internal RuleEditor(IReadOnlyList<Display> monitors, Display display, DayOfWeek day, Rule? rule,
        Func<Rule, string?> commit)
    {
        id = rule?.Id ?? Guid.NewGuid();
        this.commit = commit;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Title = Heading.Text = rule is null ? "Новое правило" : "Изменить правило";
        MonitorBox.ItemsSource = monitors;
        MonitorBox.SelectedItem = display;
        DayBox.ItemsSource = MainWindow.Days;
        DayBox.SelectedItem = MainWindow.Days.Single(item => item.Day == (rule?.Day ?? day));
        TypeBox.SelectedIndex = rule?.End is null ? 0 : 1;
        SourceBox.SelectedIndex = (int)(rule?.SourceKind ?? SourceKind.File);
        FrameBox.ItemsSource = Enum.GetValues<SceneFrame>().Select(frame => new FrameOption(frame, frame.Label()));
        FrameBox.SelectedIndex = (int)(rule?.Frame ?? SceneFrame.Morning) - 1;
        StartBox.Text = (rule?.Start ?? new TimeOnly(8, 0)).ToString("HH:mm");
        EndBox.Text = (rule?.End ?? new TimeOnly(22, 0)).ToString("HH:mm");
        PathBox.Text = rule?.Path ?? "";
        PathBox.ToolTip = PathBox.Text;
        initialized = true;
        UpdateType();
        UpdateSource();
    }

    private bool IsPeriod => TypeBox.SelectedIndex == 1;
    private SourceKind Source => (SourceKind)SourceBox.SelectedIndex;

    private void UpdateType()
    {
        EndPanel.Visibility = IsPeriod ? Visibility.Visible : Visibility.Collapsed;
        StartLabel.Text = IsPeriod ? "Начало (ЧЧ:ММ)" : "Время смены (ЧЧ:ММ)";
        UpdateOvernight();
    }

    private void UpdateOvernight()
    {
        OvernightHint.Visibility = IsPeriod && ParseTime(StartBox.Text, out var start)
            && ParseTime(EndBox.Text, out var end) && end < start
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSource()
    {
        BrowseButton.Content = Source == SourceKind.File ? "Выбрать файл…" : "Выбрать папку…";
        FramePanel.Visibility = Source == SourceKind.DailyScene ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized)
            UpdateType();
    }

    private void TimeChanged(object sender, TextChangedEventArgs e)
    {
        if (initialized)
            UpdateOvernight();
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized)
            return;
        PathBox.Clear();
        PathBox.ToolTip = null;
        UpdateSource();
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        if (Source != SourceKind.File)
        {
            var picker = new OpenFolderDialog
            {
                Title = Source == SourceKind.DailyScene ? "Выбери общую папку с местами" : "Выбери папку с картинками",
                Multiselect = false
            };
            if (Directory.Exists(PathBox.Text))
                picker.InitialDirectory = PathBox.Text;
            if (picker.ShowDialog(this) == true)
                PathBox.Text = picker.FolderName;
        }
        else
        {
            var picker = new OpenFileDialog
            {
                Title = "Выбери файл обоев",
                Filter = "Файлы обоев|*.jpg;*.jpeg;*.png;*.gif;*.mp4|Видео MP4|*.mp4|GIF|*.gif",
                CheckFileExists = true
            };
            if (File.Exists(PathBox.Text))
                picker.InitialDirectory = Path.GetDirectoryName(PathBox.Text);
            if (picker.ShowDialog(this) == true)
                PathBox.Text = picker.FileName;
        }
        PathBox.ToolTip = PathBox.Text;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (MonitorBox.SelectedItem is not Display monitor || DayBox.SelectedItem is not MainWindow.DayOption day)
        {
            ShowError("Выбери монитор и день недели.");
            return;
        }
        if (!ParseTime(StartBox.Text, out var start))
        {
            ShowError("Введи время начала в формате ЧЧ:ММ, например 08:30.");
            StartBox.Focus();
            return;
        }
        TimeOnly? end = null;
        if (IsPeriod)
        {
            if (!ParseTime(EndBox.Text, out var endTime))
            {
                ShowError("Введи время окончания в формате ЧЧ:ММ, например 22:00.");
                EndBox.Focus();
                return;
            }
            end = endTime;
        }

        var candidate = new Rule(id, monitor.Id, day.Day, start, end, Source, PathBox.Text)
        {
            Frame = Source == SourceKind.DailyScene ? (FrameBox.SelectedItem as FrameOption)?.Frame : null
        };
        var error = candidate.ValidationError() ?? commit(candidate);
        if (error != null)
        {
            ShowError(error);
            return;
        }
        Result = candidate;
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        ErrorText.BringIntoView();
    }

    private static bool ParseTime(string value, out TimeOnly time) =>
        TimeOnly.TryParseExact(value.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
}
