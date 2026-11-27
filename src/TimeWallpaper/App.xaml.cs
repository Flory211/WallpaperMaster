using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace TimeWallpaper;

public partial class App : Application
{
    public const string ProductName = "WallpaperMaster";
    private const string InstancePrefix = "Local\\TimeWallpaper-v1";
    private Mutex? instance;
    private bool ownsInstance;
    private EventWaitHandle? openRequested;
    private RegisteredWaitHandle? waitRegistration;
    private Forms.NotifyIcon? tray;
    private DispatcherTimer? timer;
    private readonly DesktopDecorations decorations = new();
    private SettingsStore? store;
    private WallpaperScheduler? scheduler;
    private MainWindow? window;
    private bool exiting;
    private string? lastProblem;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--clear-startup", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                StartupRegistration.Enabled = false;
                Shutdown();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                Shutdown(1);
            }
            return;
        }
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
        CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture;
        var background = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        openRequested = new EventWaitHandle(false, EventResetMode.AutoReset, InstancePrefix + "-open");
        instance = new Mutex(true, InstancePrefix, out ownsInstance);
        if (!ownsInstance)
        {
            if (!background)
                openRequested.Set();
            Shutdown();
            return;
        }

        waitRegistration = ThreadPool.RegisterWaitForSingleObject(openRequested, (_, _) =>
            Dispatcher.BeginInvoke(new Action(ShowWindow)), null, Timeout.Infinite, false);

        store = new SettingsStore();
        store.Load();
        SetTheme(store.Current.Dark);
        scheduler = new WallpaperScheduler(store);

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть", null, (_, _) => Dispatch(ShowWindow));
        menu.Items.Add("Применить сейчас", null, (_, _) => Dispatch(ApplyFromTray));
        menu.Items.Add("Проверить обновления", null, (_, _) => Dispatch(() => _ = CheckForUpdates(manual: true)));
        menu.Items.Add("Выход", null, (_, _) => Dispatch(Quit));
        tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = ProductName,
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.DoubleClick += (_, _) => Dispatch(ShowWindow);
        scheduler.Changed += NotifyProblem;
        scheduler.Changed += RefreshDecorations;
        SystemEvents.TimeChanged += TimeChanged;
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        SystemEvents.PowerModeChanged += PowerChanged;

        scheduler.Check();
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => scheduler.Check();
        timer.Start();
        StartUpdateChecks(e.Args.Contains("--skip-startup-update-check", StringComparer.OrdinalIgnoreCase));
        if (!background)
            ShowWindow();
    }

    private void DisplayChanged(object? sender, EventArgs e) => Dispatch(() => scheduler?.Check());
    private void TimeChanged(object? sender, EventArgs e) => Dispatch(RefreshClock);
    private void PowerChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatch(RefreshClock);
    }

    private void RefreshClock()
    {
        TimeZoneInfo.ClearCachedData();
        scheduler?.Check();
    }

    internal void RefreshDecorations()
    {
        if (store is null || scheduler is null)
            return;
        decorations.Update(store.Current.Decorations, scheduler.Displays, store.Current.Rules, DateTime.Now, scheduler.Backdrop);
        window?.ShowDecorationProblem(decorations.Problem);
    }

    private void Dispatch(Action action)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!exiting)
                action();
        }));
    }

    private void NotifyProblem()
    {
        if (tray is null || store is null || scheduler is null)
            return;
        var problem = store.Problem ?? scheduler.Problem;
        if (problem == lastProblem)
            return;
        lastProblem = problem;
        if (problem is null || window?.IsVisible == true)
            return;
        tray.ShowBalloonTip(4500, ProductName, problem.Length > 220 ? problem[..217] + "…" : problem,
            Forms.ToolTipIcon.Warning);
    }

    private void ApplyFromTray()
    {
        if (scheduler is null || tray is null)
            return;
        var previousProblem = lastProblem;
        scheduler.Check(force: true);
        var message = store?.Problem ?? scheduler.Status;
        var alreadyNotified = lastProblem != null && lastProblem != previousProblem;
        if (window?.IsVisible != true && !alreadyNotified)
            tray.ShowBalloonTip(4500, ProductName, message.Length > 220 ? message[..217] + "…" : message,
                store?.Problem != null || scheduler.Problem != null ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    private void ShowWindow()
    {
        if (exiting || store is null || scheduler is null)
            return;
        if (window == null)
        {
            window = new MainWindow(store, scheduler);
            window.IsVisibleChanged += (_, _) => CheckPendingUpdate();
            window.StateChanged += (_, _) => CheckPendingUpdate();
        }
        MainWindow = window;
        window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
        window.ShowDecorationProblem(decorations.Problem);
    }

    private void Quit()
    {
        exiting = true;
        if (window != null)
            window.AllowClose = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.TimeChanged -= TimeChanged;
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        SystemEvents.PowerModeChanged -= PowerChanged;
        timer?.Stop();
        StopUpdateChecks();
        decorations.Dispose();
        scheduler?.Dispose();
        if (tray != null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        waitRegistration?.Unregister(null);
        openRequested?.Dispose();
        if (ownsInstance)
            instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }

    internal static void SetTheme(bool dark)
    {
        Set("PageBrush", dark ? "#101C21" : "#EEF3F4");
        Set("CardBrush", dark ? "#192A31" : "#FFFFFF");
        Set("TextBrush", dark ? "#ECF5F4" : "#16292F");
        Set("MutedBrush", dark ? "#ACC3C7" : "#485E65");
        Set("LineBrush", dark ? "#39525B" : "#C8D9DD");
        Set("AccentBrush", dark ? "#08796B" : "#006B60");
        Set("HoverBrush", dark ? "#25484B" : "#D7EAE7");
        Set("SelectedBrush", dark ? "#2A5254" : "#C5E5DF");

        static void Set(string key, string value)
        {
            var brush = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(value)!;
            brush.Freeze();
            Current.Resources[key] = brush;
        }
    }
}
