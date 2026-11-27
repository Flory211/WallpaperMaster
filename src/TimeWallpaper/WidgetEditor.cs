using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TimeWallpaper;

internal sealed class WidgetEditor : Grid, IDisposable
{
    private sealed record Choice<T>(T Value, string Label);

    private static readonly SolidColorBrush SelectionBrush = new(Color.FromRgb(117, 232, 210));
    private const double PreviewLuminance = 0.05;

    private readonly List<WidgetItem> widgets;
    private readonly WidgetData widgetData = new();
    private readonly Dictionary<Guid, Border> cards = new();
    private readonly ComboBox catalog = new() { DisplayMemberPath = nameof(Choice<WidgetKind>.Label), MaxDropDownHeight = 350 };
    private readonly ListBox list = new() { DisplayMemberPath = nameof(Choice<Guid>.Label), MaxHeight = 115, MinHeight = 38 };
    private readonly Button add = new() { Content = "Добавить", Margin = new Thickness(6, 0, 0, 0) };
    private readonly Button remove = new() { Content = "Убрать", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid previewArea = new();
    private readonly Border previewFrame;
    private readonly Canvas preview = new() { ClipToBounds = true };
    private readonly WidgetCard stylePreview = new() { Width = WidgetCard.BaseWidth, Height = WidgetCard.BaseHeight, IsHitTestVisible = false };
    private readonly Border detailFrame;
    private readonly DockPanel left = new();
    private readonly TextBlock emptyPreview = new()
    {
        Text = "Добавь виджет, чтобы разместить его на экране.",
        Foreground = Brushes.Gainsboro,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        Margin = new Thickness(14),
        IsHitTestVisible = false
    };
    private readonly TextBlock legacy = new()
    {
        Foreground = Brushes.WhiteSmoke,
        FontSize = 11,
        TextAlignment = TextAlignment.Right
    };
    private readonly Border legacyCard = new()
    {
        CornerRadius = new CornerRadius(7),
        Padding = new Thickness(8, 5, 8, 5),
        Background = new SolidColorBrush(Color.FromArgb(208, 15, 26, 36)),
        IsHitTestVisible = false
    };

    private readonly StackPanel inspector = new();
    private readonly ComboBox style = new();
    private readonly ComboBox tone;
    private readonly Slider scale;
    private readonly Slider opacity;
    private readonly TextBox color = new() { MaxLength = 7 };
    private readonly TextBlock colorError;
    private readonly TextBox content = new() { MaxLength = 12000, TextWrapping = TextWrapping.Wrap };
    private readonly Label contentLabel = new();
    private readonly StackPanel contentSection = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly StackPanel timerSection = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBlock timerValue = new() { Margin = new Thickness(0, 0, 0, 6), FontWeight = FontWeights.SemiBold };
    private readonly Button timerToggle = new() { Margin = new Thickness(0, 0, 6, 0) };
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private Guid? selectedId;
    private Point dragOffset;
    private bool updating;
    private double displayWidth = 1920;
    private string? wallpaperPath;
    private double displayHeight = 1080;

    public WidgetEditor(IEnumerable<WidgetItem> items)
    {
        widgets = items.ToList();
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300, GridUnitType.Pixel) });

        var previewTitle = new TextBlock { Text = "Расположение на экране", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) };
        DockPanel.SetDock(previewTitle, Dock.Top);
        left.Children.Add(previewTitle);
        var previewHint = new TextBlock { Text = "Перетащи виджет мышью. На схеме работают стрелки, в списке — Ctrl + стрелки.", Margin = new Thickness(0, 8, 0, 0) };
        previewHint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        DockPanel.SetDock(previewHint, Dock.Bottom);
        left.Children.Add(previewHint);
        detailFrame = new Border
        {
            Child = stylePreview, CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromRgb(28, 50, 60)),
            Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed
        };
        DockPanel.SetDock(detailFrame, Dock.Bottom);
        left.Children.Add(detailFrame);
        left.SizeChanged += (_, _) => UpdateDetailsVisibility();

        previewFrame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromRgb(76, 107, 116)),
            Background = new LinearGradientBrush(Color.FromRgb(19, 34, 45), Color.FromRgb(44, 79, 84), 35),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var previewLayers = new Grid();
        previewLayers.Children.Add(preview);
        previewLayers.Children.Add(emptyPreview);
        previewFrame.Child = previewLayers;
        previewArea.Children.Add(previewFrame);
        previewArea.SizeChanged += (_, _) => SizeSurface();
        left.Children.Add(previewArea);
        Children.Add(left);

        var sidebar = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        var sidebarScroll = new ScrollViewer { Content = sidebar, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        SetColumn(sidebarScroll, 2);
        Children.Add(sidebarScroll);

        catalog.ItemsSource = Enum.GetValues<WidgetKind>().Select(kind => new Choice<WidgetKind>(kind, WidgetCatalog.Title(kind)));
        catalog.SelectedIndex = 0;
        add.ToolTip = "Можно разместить до 30 виджетов.";
        var addRow = new DockPanel();
        DockPanel.SetDock(add, Dock.Right);
        addRow.Children.Add(add);
        addRow.Children.Add(catalog);
        DecorationWindow.AddField(sidebar, "Тип виджета", addRow);
        AutomationProperties.SetName(catalog, "Тип виджета");
        add.Click += (_, _) => AddWidget();

        var listRow = new DockPanel();
        DockPanel.SetDock(remove, Dock.Right);
        listRow.Children.Add(remove);
        listRow.Children.Add(list);
        DecorationWindow.AddField(sidebar, "На экране", listRow);
        AutomationProperties.SetName(list, "Виджеты на экране");
        AutomationProperties.SetName(remove, "Убрать выбранный виджет");
        remove.Click += (_, _) => RemoveWidget();
        list.SetResourceReference(Control.BackgroundProperty, "CardBrush");
        list.SetResourceReference(Control.BorderBrushProperty, "LineBrush");
        list.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        list.SelectionChanged += (_, _) =>
        {
            if (!updating)
                TrySelectWidget((list.SelectedItem as Choice<Guid>)?.Value);
        };
        list.PreviewKeyDown += (_, e) => MoveByArrows(e, useModifier: true);
        sidebar.Children.Add(inspector);

        contentLabel.Target = content;
        contentLabel.Padding = new Thickness(0, 0, 0, 4);
        contentLabel.SetResourceReference(Label.ForegroundProperty, "TextBrush");
        contentSection.Children.Add(contentLabel);
        contentSection.Children.Add(content);
        inspector.Children.Add(contentSection);

        var resetTimer = new Button { Content = "Сбросить" };
        var timerActions = new WrapPanel();
        timerActions.Children.Add(timerToggle);
        timerActions.Children.Add(resetTimer);
        timerSection.Children.Add(timerValue);
        timerSection.Children.Add(timerActions);
        inspector.Children.Add(timerSection);

        DecorationWindow.AddField(inspector, "Стиль", style);
        scale = DecorationWindow.AddSlider(inspector, "Размер", 0.65, 1.65, 1);
        opacity = DecorationWindow.AddSlider(inspector, "Непрозрачность", 0.35, 1, 1);
        colorError = DecorationWindow.AddColor(inspector, "Цвет оформления", color);
        tone = new ComboBox
        {
            ItemsSource = new Choice<WidgetTone>[]
            {
                new(WidgetTone.Auto, "Автоматически"),
                new(WidgetTone.Light, "Светлый"),
                new(WidgetTone.Dark, "Тёмный")
            },
            DisplayMemberPath = nameof(Choice<WidgetTone>.Label)
        };
        DecorationWindow.AddField(inspector, "Цвет текста", tone);

        style.SelectionChanged += (_, _) => ChangeWidget(item => item with { Variant = Math.Max(0, style.SelectedIndex) });
        scale.ValueChanged += (_, _) => ChangeWidget(item => item with { Scale = scale.Value });
        opacity.ValueChanged += (_, _) => ChangeWidget(item => item with { Opacity = opacity.Value });
        color.TextChanged += (_, _) =>
        {
            if (WidgetColors.IsHex(color.Text))
                ChangeWidget(item => item with { Color = color.Text.ToUpperInvariant() });
        };
        tone.SelectionChanged += (_, _) =>
        {
            if (tone.SelectedItem is Choice<WidgetTone> choice)
                ChangeWidget(item => item with { Tone = choice.Value });
        };
        content.TextChanged += (_, _) => ChangeWidget(item => item with { Content = content.Text });
        timerToggle.Click += (_, _) =>
        {
            var now = DateTimeOffset.UtcNow;
            ChangeWidget(item => TimerComplete(item, now)
                ? item with { TimerStarted = now, TimerElapsedSeconds = 0 }
                : item.TimerStarted.HasValue
                    ? item with { TimerStarted = null, TimerElapsedSeconds = ElapsedSeconds(item, now) }
                    : item with { TimerStarted = now });
        };
        resetTimer.Click += (_, _) => ChangeWidget(item => item with { TimerStarted = null, TimerElapsedSeconds = 0 });
        timer.Tick += (_, _) => RefreshPreview();
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();

        legacyCard.Child = legacy;
        preview.Children.Add(legacyCard);
        preview.SizeChanged += (_, _) => UpdatePreviewPositions();
        UpdateList(widgets.FirstOrDefault()?.Id);
    }

    public List<WidgetItem> GetWidgets() => widgets.ToList();

    public void Dispose()
    {
        timer.Stop();
        widgetData.Dispose();
    }

    public bool Validate() => !selectedId.HasValue || colorError.Visibility == Visibility.Collapsed;

    public void FocusColor() => color.Focus();

    public void SetDisplay(DisplayBounds bounds, string? path = null)
    {
        wallpaperPath = path;
        displayWidth = bounds.Width > 0 ? bounds.Width : 1920;
        displayHeight = bounds.Height > 0 ? bounds.Height : 1080;
        SizeSurface();
    }

    public void SetLegacy(bool clock, bool date, bool next)
    {
        var lines = new List<string>();
        var now = DateTime.Now;
        if (clock)
            lines.Add(now.ToString("HH:mm"));
        if (date)
            lines.Add(now.ToString("d MMMM", CultureInfo.GetCultureInfo("ru-RU")));
        if (next)
            lines.Add("Следующая смена обоев");
        legacy.Text = string.Join(Environment.NewLine, lines);
        legacyCard.Visibility = lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        emptyPreview.Visibility = widgets.Count == 0 && lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreviewPositions();
    }

    private void SizeSurface()
    {
        var ratio = displayWidth / displayHeight;
        previewFrame.Width = Math.Min(previewArea.ActualWidth, previewArea.ActualHeight * ratio);
        previewFrame.Height = previewFrame.Width / ratio;
        UpdatePreviewPositions();
    }

    private void UpdateList(Guid? id)
    {
        var choices = widgets.Select((item, index) => new Choice<Guid>(item.Id, ListLabel(item, index))).ToArray();
        updating = true;
        list.ItemsSource = choices;
        updating = false;
        RefreshCards();
        SelectWidget(id);
        add.IsEnabled = widgets.Count < 30;
    }

    private string ListLabel(WidgetItem item, int index) => widgets.Count(value => value.Kind == item.Kind) > 1
        ? $"{WidgetCatalog.Title(item.Kind)} {widgets.Take(index + 1).Count(value => value.Kind == item.Kind)}"
        : WidgetCatalog.Title(item.Kind);

    private void TrySelectWidget(Guid? id)
    {
        if (id == selectedId)
            return;
        if (Validate())
        {
            SelectWidget(id);
            return;
        }
        updating = true;
        list.SelectedItem = ((IEnumerable<Choice<Guid>>)list.ItemsSource).FirstOrDefault(choice => choice.Value == selectedId);
        updating = false;
        FocusColor();
    }

    private void SelectWidget(Guid? id)
    {
        if (updating)
            return;
        selectedId = id;
        updating = true;
        list.SelectedItem = ((IEnumerable<Choice<Guid>>)list.ItemsSource).FirstOrDefault(choice => choice.Value == id);
        var item = GetSelected();
        inspector.Visibility = item is null ? Visibility.Collapsed : Visibility.Visible;
        remove.IsEnabled = item is not null;
        if (item is not null)
        {
            var variants = WidgetCatalog.Variants(item.Kind);
            style.ItemsSource = variants;
            style.SelectedIndex = Math.Clamp(item.Variant, 0, variants.Count - 1);
            scale.Value = item.Scale;
            opacity.Value = item.Opacity;
            color.Text = item.Color;
            tone.SelectedItem = ((IEnumerable<Choice<WidgetTone>>)tone.ItemsSource).FirstOrDefault(choice => choice.Value == item.Tone);
            var hint = WidgetCatalog.InputHint(item.Kind);
            contentSection.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
            contentLabel.Content = new TextBlock { Text = hint ?? "" };
            AutomationProperties.SetName(content, hint ?? "Содержимое");
            content.Text = item.Content;
            content.AcceptsReturn = item.Kind is WidgetKind.Note or WidgetKind.Todo or WidgetKind.Habit
                or WidgetKind.WorldTime or WidgetKind.Quote or WidgetKind.WeekPlan;
            content.MinHeight = content.AcceptsReturn ? 72 : 34;
            content.VerticalScrollBarVisibility = content.AcceptsReturn ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            content.MaxHeight = content.AcceptsReturn ? 120 : 68;
            timerSection.Visibility = item.Kind is WidgetKind.FocusTimer or WidgetKind.Stopwatch ? Visibility.Visible : Visibility.Collapsed;
        }
        updating = false;
        UpdateDetailsVisibility();
        RefreshPreview();
    }

    private WidgetItem? GetSelected() => widgets.FirstOrDefault(item => item.Id == selectedId);

    private void ChangeWidget(Func<WidgetItem, WidgetItem> change, bool refreshAppearance = true)
    {
        if (updating || selectedId is null)
            return;
        var index = widgets.FindIndex(item => item.Id == selectedId);
        if (index < 0)
            return;
        var item = widgets[index] = change(widgets[index]);
        if (refreshAppearance)
            RefreshCard(item);
        UpdateCardPosition(item, cards[item.Id]);
    }

    private void AddWidget()
    {
        if (widgets.Count >= 30 || catalog.SelectedItem is not Choice<WidgetKind> choice || !Validate())
        {
            if (!Validate())
                FocusColor();
            return;
        }
        var position = Enumerable.Range(0, 30)
            .Select(index => new Point(0.10 + (index % 5) * 0.20, 0.10 + (index / 5) * 0.16))
            .FirstOrDefault(point => widgets.All(item => Math.Abs(item.X - point.X) >= 0.15 || Math.Abs(item.Y - point.Y) >= 0.12));
        var item = new WidgetItem(Guid.NewGuid(), choice.Value)
        {
            X = position.X,
            Y = position.Y,
            Content = WidgetCatalog.DefaultContent(choice.Value)
        };
        widgets.Add(item);
        UpdateList(item.Id);
        list.ScrollIntoView(list.SelectedItem);
    }

    private void RemoveWidget()
    {
        var index = widgets.FindIndex(item => item.Id == selectedId);
        if (index < 0)
            return;
        widgets.RemoveAt(index);
        UpdateList(widgets.Count == 0 ? null : widgets[Math.Min(index, widgets.Count - 1)].Id);
        if (widgets.Count == 0)
            catalog.Focus();
        else
            list.Focus();
    }

    private void RefreshCards()
    {
        foreach (var card in cards.Values)
            preview.Children.Remove(card);
        cards.Clear();
        foreach (var item in widgets)
        {
            var card = new Border
            {
                Cursor = Cursors.SizeAll,
                Focusable = true,
                CornerRadius = new CornerRadius(5),
                Background = Brushes.Transparent,
                Child = new WidgetCard { IsHitTestVisible = false }
            };
            AutomationProperties.SetName(card, WidgetCatalog.Title(item.Kind));
            card.GotKeyboardFocus += (_, _) => TrySelectWidget(item.Id);
            card.MouseLeftButtonDown += (_, e) =>
            {
                if (item.Id != selectedId && !Validate())
                {
                    FocusColor();
                    e.Handled = true;
                    return;
                }
                card.Focus();
                dragOffset = e.GetPosition(card);
                card.CaptureMouse();
                e.Handled = true;
            };
            card.MouseMove += (_, e) =>
            {
                if (!card.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed)
                    return;
                var point = e.GetPosition(preview) - dragOffset;
                ChangeWidget(value => value with
                {
                    X = PositionFraction(point.X, preview.ActualWidth - card.Width, value.X),
                    Y = PositionFraction(point.Y, preview.ActualHeight - card.Height, value.Y)
                }, refreshAppearance: false);
            };
            card.MouseLeftButtonUp += (_, _) => card.ReleaseMouseCapture();
            card.KeyDown += (_, e) => MoveByArrows(e);
            preview.Children.Add(card);
            cards.Add(item.Id, card);
        }
        emptyPreview.Visibility = widgets.Count == 0 && legacyCard.Visibility == Visibility.Collapsed
            ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreviewPositions();
    }

    private void UpdateDetailsVisibility() => detailFrame.Visibility = selectedId.HasValue && left.ActualHeight >= 345
        ? Visibility.Visible : Visibility.Collapsed;

    private void RefreshPreview()
    {
        foreach (var item in widgets)
            RefreshCard(item);
    }

    private void RefreshCard(WidgetItem item)
    {
        var card = cards[item.Id];
        var selected = item.Id == selectedId;
        var now = DateTime.Now;
        var reading = widgetData.Read(item, now, wallpaperPath);
        ((WidgetCard)card.Child).Update(item, reading, PreviewLuminance, now);
        if (selected)
        {
            stylePreview.Update(item, reading, PreviewLuminance, now);
            if (item.Kind is WidgetKind.FocusTimer or WidgetKind.Stopwatch)
            {
                timerValue.Text = reading.Value;
                timerToggle.Content = item.TimerStarted.HasValue && !TimerComplete(item, new DateTimeOffset(now)) ? "Пауза" : "Старт";
            }
        }
        card.BorderBrush = selected ? SelectionBrush : Brushes.Transparent;
        card.BorderThickness = new Thickness(1);
        Panel.SetZIndex(card, selected ? 1 : 0);
    }

    private void UpdatePreviewPositions()
    {
        foreach (var item in widgets)
            if (cards.TryGetValue(item.Id, out var card))
                UpdateCardPosition(item, card);
        legacyCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(legacyCard, Math.Max(0, preview.ActualWidth - legacyCard.DesiredSize.Width - 8));
        Canvas.SetTop(legacyCard, 8);
    }

    private void UpdateCardPosition(WidgetItem item, Border card)
    {
        var ratio = preview.ActualWidth / displayWidth;
        card.Width = Math.Min(preview.ActualWidth, Math.Max(38, WidgetCard.BaseWidth * ratio * item.Scale));
        card.Height = Math.Min(preview.ActualHeight, Math.Max(22, WidgetCard.BaseHeight * ratio * item.Scale));
        Canvas.SetLeft(card, item.X * (preview.ActualWidth - card.Width));
        Canvas.SetTop(card, item.Y * (preview.ActualHeight - card.Height));
    }

    private static double PositionFraction(double position, double travel, double previous) =>
        travel <= 0 ? previous : Math.Clamp(position / travel, 0, 1);

    private void MoveByArrows(KeyEventArgs e, bool useModifier = false)
    {
        if (useModifier && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            return;
        var movement = e.Key switch
        {
            Key.Left => new Vector(-0.02, 0),
            Key.Right => new Vector(0.02, 0),
            Key.Up => new Vector(0, -0.02),
            Key.Down => new Vector(0, 0.02),
            _ => default
        };
        if (movement.LengthSquared == 0)
            return;
        ChangeWidget(item => item with
        {
            X = Math.Clamp(item.X + movement.X, 0, 1),
            Y = Math.Clamp(item.Y + movement.Y, 0, 1)
        }, refreshAppearance: false);
        e.Handled = true;
    }

    private static bool TimerComplete(WidgetItem item, DateTimeOffset now) =>
        item.Kind == WidgetKind.FocusTimer && ElapsedSeconds(item, now) >= DurationSeconds(item);

    private static double DurationSeconds(WidgetItem item) =>
        (int.TryParse(item.Content, out var minutes) ? Math.Clamp(minutes, 1, 180) : 25) * 60;

    private static double ElapsedSeconds(WidgetItem item, DateTimeOffset now) =>
        item.TimerElapsedSeconds + (item.TimerStarted is { } started ? Math.Max(0, (now - started).TotalSeconds) : 0);
}
