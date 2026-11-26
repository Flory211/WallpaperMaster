using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace TimeWallpaper;

public partial class App
{
    private DispatcherTimer? updateTimer;
    private readonly CancellationTokenSource updateCancellation = new();
    private bool checkingUpdates;
    private bool updateWaiting;

    private bool WindowIsOpen => window?.IsVisible == true && window.WindowState != WindowState.Minimized;

    private void StartUpdateChecks(bool defer)
    {
        updateTimer = new DispatcherTimer { Interval = defer ? TimeSpan.FromHours(6) : TimeSpan.FromSeconds(20) };
        updateTimer.Tick += (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(6);
            _ = CheckForUpdates(manual: false);
        };
        updateTimer.Start();
    }

    private void CheckPendingUpdate()
    {
        if (updateWaiting && !WindowIsOpen)
            _ = CheckForUpdates(manual: false);
    }

    private void StopUpdateChecks()
    {
        updateTimer?.Stop();
        updateCancellation.Cancel();
        updateCancellation.Dispose();
    }

    internal async Task CheckForUpdates(bool manual)
    {
        if (exiting || checkingUpdates || store is null || (!manual && !store.Current.AutoUpdates))
            return;

        checkingUpdates = true;
        try
        {
            if (!UpdateInstaller.IsInstalled)
            {
                if (manual)
                    ShowUpdateMessage("Обновление доступно для установленной версии WallpaperMaster.");
                return;
            }

            var token = updateCancellation.Token;
            var update = await GitHubReleases.CheckAsync(token);
            if (exiting || (!manual && !store.Current.AutoUpdates))
                return;
            updateWaiting = update != null;
            if (update is null)
            {
                if (manual)
                    ShowUpdateMessage("У тебя установлена последняя версия WallpaperMaster.");
                return;
            }

            if (!manual && WindowIsOpen)
                return;
            if (manual && ShowUpdateMessage($"Доступна версия {update.Version}. Скачать, установить и перезапустить WallpaperMaster?",
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;

            using var package = await GitHubReleases.DownloadAsync(update, token);
            if (exiting || (!manual && (WindowIsOpen || !store.Current.AutoUpdates)))
                return;

            UpdateInstaller.Start(package, background: !manual || !WindowIsOpen);
            Quit();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
            or InvalidOperationException or InvalidDataException or JsonException or KeyNotFoundException
            or Win32Exception or OperationCanceledException)
        {
            if (manual && !exiting)
                ShowUpdateMessage($"Не удалось обновить WallpaperMaster. {ex.Message}");
        }
        finally
        {
            checkingUpdates = false;
        }
    }

    private MessageBoxResult ShowUpdateMessage(string message, MessageBoxButton buttons = MessageBoxButton.OK) =>
        WindowIsOpen ? MessageBox.Show(window!, message, ProductName, buttons, MessageBoxImage.Information)
            : MessageBox.Show(message, ProductName, buttons, MessageBoxImage.Information);
}
