using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TimeWallpaper.Core;

namespace TimeWallpaper;

public partial class MainWindow : Window
{
    internal sealed record DayOption(DayOfWeek Day)
    {
        public string Name => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(Rule.DayName(Day));
    }
    private sealed record RuleRow(Rule Rule)
    {
        public string Time => $"{Rule.TimeText} · {(Rule.End is null ? "Смена" : "Период")}";
        public string Source => Rule.SourceKind == SourceKind.DailyScene
            ? $"Место дня · {Rule.Frame!.Value.Label()}"
            : $"{(Rule.SourceKind == SourceKind.File ? "Файл" : "Папка")} · {Rule.Path}";
    }

    internal static readonly DayOption[] Days = Enumerable.Range(1, 7)
        .Select(i => new DayOption((DayOfWeek)(i % 7))).ToArray();

    private readonly SettingsStore store;
    private readonly WallpaperScheduler scheduler;
    private readonly DispatcherTimer saveWindowSizeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private Display[] monitors = [];
    private bool refreshing;
    private bool restoringOptions = true;
    private Rule? previewRule;
    private string? previewPath;
    private bool previewExample;
    private bool previewAvailable;
    private object? previewChoice;
    private bool previewActive;
    private WallpaperMedia? previewMedia;

    internal bool AllowClose { get; set; }

    internal MainWindow(SettingsStore store, WallpaperScheduler scheduler)
    {
        this.store = store;
        this.scheduler = scheduler;
        InitializeComponent();
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height);
        MaxWidth = Math.Max(MinWidth, SystemParameters.WorkArea.Width);
        if (store.Current.MainWindowSize is { IsValid: true } saved)
        {
            Width = Math.Clamp(saved.Width, MinWidth, MaxWidth);
            Height = Math.Clamp(saved.Height, MinHeight, MaxHeight);
            if (saved.Maximized)
                WindowState = WindowState.Maximized;
        }
        DayBox.ItemsSource = Days;
        DayBox.SelectedItem = Days.Single(day => day.Day == DateTime.Today.DayOfWeek);
        ThemeBox.IsChecked = store.Current.Dark;
        AutoUpdateBox.IsChecked = store.Current.AutoUpdates;
        try
        {
            StartupBox.IsChecked = StartupRegistration.Enabled;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            StartupBox.IsEnabled = false;
            StartupBox.ToolTip = "Нет доступа к настройкам автозапуска Windows.";
        }
        restoringOptions = false;

        scheduler.Changed += Refresh;
        IsVisibleChanged += (_, _) => PreviewVisibilityChanged();
        StateChanged += (_, _) =>
        {
            PreviewVisibilityChanged();
            QueueWindowSizeSave();
        };
        SizeChanged += (_, _) => QueueWindowSizeSave();
        saveWindowSizeTimer.Tick += (_, _) => SaveWindowSize();
        Refresh();
    }

    private bool CanPreview => IsVisible && WindowState != WindowState.Minimized;

    private void PreviewVisibilityChanged()
    {
        if (!CanPreview)
        {
            ClearPreviewMedia();
            previewAvailable = false;
        }
        Refresh();
    }

    private Display? SelectedDisplay => MonitorBox.SelectedItem as Display;
    private DayOfWeek SelectedDay => (DayBox.SelectedItem as DayOption)?.Day ?? DateTime.Today.DayOfWeek;
    private Rule? SelectedRule => (RuleList.SelectedItem as RuleRow)?.Rule;

    private void Refresh()
    {
        var disconnected = store.Current.Rules.Select(rule => rule.MonitorId).Distinct(Schedule.MonitorIds)
            .Where(id => !scheduler.Displays.Any(display => Schedule.MonitorIds.Equals(id, display.Id)))
            .Select(id => new Display(id, $"Отключён · {store.Current.DisplayNames.GetValueOrDefault(id, id)}", false));
        var current = scheduler.Displays.Concat(disconnected).ToArray();
        if (!monitors.SequenceEqual(current) || MonitorBox.ItemsSource is null)
        {
            var id = SelectedDisplay?.Id;
            refreshing = true;
            monitors = current;
            MonitorBox.ItemsSource = monitors;
            MonitorBox.SelectedItem = monitors.FirstOrDefault(display => Schedule.MonitorIds.Equals(display.Id, id))
                ?? monitors.FirstOrDefault();
            refreshing = false;
            RefreshRules();
        }
        RefreshStatus();
        if (IsVisible)
            RefreshPreview();
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!refreshing && IsInitialized && RuleList != null)
            RefreshRules();
    }

    private void RefreshRules(Guid? select = null)
    {
        var selected = select ?? SelectedRule?.Id;
        var rows = store.Current.Rules.Where(rule => Schedule.MonitorIds.Equals(rule.MonitorId, SelectedDisplay?.Id)
            && rule.Day == SelectedDay).OrderBy(rule => rule.Start).Select(rule => new RuleRow(rule)).ToArray();
        RuleList.ItemsSource = rows;
        RuleList.SelectedItem = rows.FirstOrDefault(row => row.Rule.Id == selected) ?? rows.FirstOrDefault();
        EmptyRules.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshStatus();
        RefreshPreview(force: true);
    }

    private void RefreshStatus()
    {
        var selected = SelectedDisplay;
        var next = selected == null ? null : Schedule.Next(store.Current.Rules, selected.Id, DateTime.Now);
        NextText.Text = next is DateTime time
            ? $"Следующая смена · {time:dddd, d MMMM, HH:mm}"
            : "Смены не запланированы";
        StatusText.Text = store.Problem ?? (monitors.Length == 0 && scheduler.Problem is null
            ? "Windows пока не обнаружила подключённые мониторы."
            : scheduler.Status);
        RecoverButton.Visibility = store.CanRecover ? Visibility.Visible : Visibility.Collapsed;
        var canWrite = store.Problem is null;
        AddButton.IsEnabled = canWrite && selected != null;
        EditButton.IsEnabled = canWrite && SelectedRule != null;
        DeleteButton.IsEnabled = EditButton.IsEnabled;
        RemapButton.IsEnabled = canWrite && selected is { Connected: false } && scheduler.Displays.Count > 0;
        ThemeBox.IsEnabled = canWrite;
    }

    private void RuleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || PreviewImage is null)
            return;
        RefreshStatus();
        if (IsVisible)
            RefreshPreview(force: true);
    }

    private void RefreshPreview(bool force = false)
    {
        if (!CanPreview)
            return;
        var rule = SelectedRule;
        object? choice = null;
        var active = false;
        if (rule is not null && rule.SourceKind != SourceKind.File)
        {
            choice = rule.SourceKind == SourceKind.DailyScene
                ? scheduler.SceneChoice(rule)
                : store.Current.Choices.GetValueOrDefault(rule.Id);
            active = Schedule.Active(store.Current.Rules, rule.MonitorId, DateTime.Now)?.Rule.Id == rule.Id;
        }
        if (!force && previewRule == rule && Equals(previewChoice, choice) && previewActive == active
            && previewAvailable && (previewPath == null || File.Exists(previewPath)))
            return;

        var example = false;
        var path = rule is null ? null : scheduler.Preview(rule, out example);
        var available = path != null && File.Exists(path);
        if (!force && previewRule == rule && previewPath == path && previewExample == example && previewAvailable == available)
        {
            previewChoice = choice;
            previewActive = active;
            return;
        }

        previewRule = rule;
        previewPath = path;
        previewExample = example;
        previewAvailable = available;
        previewChoice = choice;
        previewActive = active;
        PreviewImage.Source = null;
        ClearPreviewMedia();
        if (available)
        {
            try
            {
                if (WallpaperFiles.IsAnimated(path!))
                {
                    previewMedia = new WallpaperMedia(path!, System.Windows.Media.Stretch.Uniform);
                    previewMedia.Failed += () =>
                    {
                        ClearPreviewMedia();
                        PreviewPlaceholder.Text = "Предпросмотр недоступен";
                        PreviewPlaceholder.Visibility = Visibility.Visible;
                    };
                    PreviewMediaView.Children.Add(previewMedia.View);
                    previewMedia.Start();
                }
                else
                {
                    PreviewImage.Source = WallpaperScheduler.LoadPreview(path!);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException or InvalidOperationException or FormatException
                or System.Runtime.InteropServices.ExternalException) { ClearPreviewMedia(); }
        }

        var shown = PreviewImage.Source != null || previewMedia != null;
        PreviewPlaceholder.Text = rule is null ? "Выбери правило" : "Изображение недоступно";
        PreviewPlaceholder.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
        var label = rule?.SourceKind == SourceKind.DailyScene && path != null
            ? Path.GetRelativePath(rule.Path, Path.GetDirectoryName(path)!)
            : Path.GetFileName(path);
        PreviewLabel.Text = shown ? $"{(example ? "Пример · " : "")}{label}" : "";
        PreviewLabel.ToolTip = shown ? path : null;
    }

    private void ClearPreviewMedia()
    {
        previewMedia?.Dispose();
        previewMedia = null;
        PreviewMediaView.Children.Clear();
    }

    private void AddRule(object sender, RoutedEventArgs e) => OpenEditor(null);
    private void EditRule(object sender, RoutedEventArgs e) => OpenEditor(SelectedRule);
    private void RuleDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EditButton.IsEnabled && ItemsControl.ContainerFromElement(RuleList, (DependencyObject)e.OriginalSource) != null)
            OpenEditor(SelectedRule);
    }

    private void OpenEditor(Rule? rule)
    {
        if (SelectedDisplay is not { } display || store.Problem != null)
            return;
        var editor = new RuleEditor(monitors, display, SelectedDay, rule, candidate =>
        {
            var revised = store.Current.Rules.Where(item => item.Id != candidate.Id).Append(candidate).ToList();
            return SaveRules(revised);
        }) { Owner = this };
        if (editor.ShowDialog() == true && editor.Result is { } saved)
        {
            refreshing = true;
            MonitorBox.SelectedItem = monitors.FirstOrDefault(item => Schedule.MonitorIds.Equals(item.Id, saved.MonitorId));
            DayBox.SelectedItem = Days.Single(item => item.Day == saved.Day);
            refreshing = false;
            RefreshRules(saved.Id);
        }
    }

    private void DeleteRule(object sender, RoutedEventArgs e)
    {
        if (SelectedRule is not { } rule || MessageBox.Show(this, $"Удалить правило «{rule.Description}»?",
            "Удаление правила", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var error = SaveRules(store.Current.Rules.Where(item => item.Id != rule.Id).ToList());
        if (error != null)
            ShowError(error);
        Refresh();
        RefreshRules();
    }

    private void Remap(object sender, RoutedEventArgs e)
    {
        if (SelectedDisplay is not { Connected: false } from || scheduler.Displays.Count == 0)
            return;
        var dialog = new RemapWindow(from, scheduler.Displays, to =>
        {
            return SaveRules(store.Current.Rules
                .Select(rule => Schedule.MonitorIds.Equals(rule.MonitorId, from.Id) ? rule with { MonitorId = to.Id } : rule)
                .ToList());
        }) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            Refresh();
            MonitorBox.SelectedItem = monitors.FirstOrDefault(display => Schedule.MonitorIds.Equals(display.Id, dialog.TargetId));
            RefreshRules();
        }
    }

    private string? SaveRules(List<Rule> rules)
    {
        var conflicts = Schedule.Conflicts(rules);
        if (conflicts.Count != 0)
            return "Исправь пересечение правил перед сохранением.\n\n" +
                string.Join("\n\n", conflicts.Select(pair =>
                    $"• {Rule.DayName(pair.First.Day)}, {pair.First.TimeText} · {pair.First.Path}\n" +
                    $"  {Rule.DayName(pair.Second.Day)}, {pair.Second.TimeText} · {pair.Second.Path}"));

        var oldRules = store.Current.Rules.ToDictionary(rule => rule.Id);
        var choices = new Dictionary<Guid, ImageChoice>();
        var labels = new Dictionary<string, string>(store.Current.DisplayNames, Schedule.MonitorIds);
        foreach (var display in scheduler.Displays)
            labels[display.Id] = display.Label;
        foreach (var rule in rules)
        {
            if (rule.SourceKind == SourceKind.Folder && oldRules.TryGetValue(rule.Id, out var previous)
                && previous.Day == rule.Day && previous.Start == rule.Start && Schedule.MonitorIds.Equals(previous.MonitorId, rule.MonitorId)
                && store.Current.Choices.TryGetValue(rule.Id, out var choice)
                && string.Equals(choice.Folder, rule.Path, StringComparison.OrdinalIgnoreCase))
                choices[rule.Id] = choice;
        }

        try
        {
            store.Save(store.Current with { Rules = rules, Choices = choices, DisplayNames = labels });
            scheduler.Check();
            return null;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            return $"Не удалось сохранить расписание. Проверь доступ к папке {SettingsStore.DirectoryPath}.";
        }
    }

    private void ThemeChanged(object sender, RoutedEventArgs e)
    {
        if (restoringOptions)
            return;
        var dark = ThemeBox.IsChecked == true;
        try
        {
            store.Save(store.Current with { Dark = dark });
            App.SetTheme(dark);
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            restoringOptions = true;
            ThemeBox.IsChecked = store.Current.Dark;
            restoringOptions = false;
            ShowError($"Не удалось сохранить тему. Проверь доступ к папке {SettingsStore.DirectoryPath}.");
        }
    }

    private void StartupChanged(object sender, RoutedEventArgs e)
    {
        if (restoringOptions)
            return;
        var enabled = StartupBox.IsChecked == true;
        try
        {
            StartupRegistration.Enabled = enabled;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            restoringOptions = true;
            StartupBox.IsChecked = !enabled;
            restoringOptions = false;
            ShowError("Не удалось изменить автозапуск. Проверь доступ к настройкам Windows.");
        }
    }

    private void EditDecorations(object sender, RoutedEventArgs e)
    {
        var dialog = new DecorationWindow(store.Current.Decorations, scheduler.Displays,
            display => scheduler.Backdrop(display, sampleFrame: false)?.Path) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            store.Save(store.Current with { Decorations = dialog.Result });
            ((App)Application.Current).RefreshDecorations();
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            ShowError("Не удалось сохранить виджеты. Проверь доступ к папке настроек.");
        }
    }

    internal void ShowDecorationProblem(string? message)
    {
        DecorationsProblem.Text = message;
        DecorationsProblem.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        try { await ((App)Application.Current).CheckForUpdates(manual: true); }
        finally { UpdateButton.IsEnabled = true; }
    }

    private void AutoUpdatesChanged(object sender, RoutedEventArgs e)
    {
        if (restoringOptions)
            return;
        try
        {
            store.Save(store.Current with { AutoUpdates = AutoUpdateBox.IsChecked == true });
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            restoringOptions = true;
            AutoUpdateBox.IsChecked = store.Current.AutoUpdates;
            restoringOptions = false;
            ShowError("Не удалось сохранить настройку автообновления.");
        }
    }

    private void Recover(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Создать новые пустые настройки? Копия старого файла останется в папке данных.",
            "Восстановление настроек", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            store.Save(Settings.Empty(), recover: true);
            App.SetTheme(false);
            restoringOptions = true;
            ThemeBox.IsChecked = false;
            restoringOptions = false;
            scheduler.Check();
            RefreshRules();
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            ShowError("Не удалось создать новые настройки. Проверь доступ к папке данных.");
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        SaveWindowSize();
        if (AllowClose)
            return;
        e.Cancel = true;
        Hide();
    }

    private void QueueWindowSizeSave()
    {
        if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized)
            return;
        saveWindowSizeTimer.Stop();
        saveWindowSizeTimer.Start();
    }

    private void SaveWindowSize()
    {
        saveWindowSizeTimer.Stop();
        if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized || store.Problem != null)
            return;

        var maximized = WindowState == WindowState.Maximized;
        var size = maximized
            ? new WindowSize(RestoreBounds.Width, RestoreBounds.Height, Maximized: true)
            : new WindowSize(ActualWidth, ActualHeight);
        if (!size.IsValid || store.Current.MainWindowSize == size)
            return;

        try
        {
            store.Save(store.Current with { MainWindowSize = size });
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            StatusText.Text = "Не удалось сохранить размер окна.";
        }
    }

    private void ApplyNow(object sender, RoutedEventArgs e)
    {
        scheduler.Check(force: true);
        RefreshPreview(force: true);
    }

    private void ShowError(string message) => MessageBox.Show(this, message, App.ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);
    private static bool IsStorageError(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException;
}
