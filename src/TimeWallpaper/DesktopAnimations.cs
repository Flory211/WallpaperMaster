using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TimeWallpaper.Core;

namespace TimeWallpaper;

internal interface IAnimatedWallpaper : IDisposable
{
    bool IsPlaying(Display display, string path);
    void Play(Display display, string path, Action failed);
    void Stop(string id);
    BitmapSource? SampleFrame(string id) => null;
}

internal sealed class DesktopAnimations : IAnimatedWallpaper
{
    private sealed record Playback(DisplayBounds Bounds, string Path, nint Parent, HwndSource Window, WallpaperMedia Media);
    private readonly Dictionary<string, Playback> players = new(Schedule.MonitorIds);

    public bool IsPlaying(Display display, string path) =>
        players.TryGetValue(display.Id, out var playback) && playback.Bounds == display.Bounds
        && string.Equals(playback.Path, path, StringComparison.OrdinalIgnoreCase)
        && !playback.Window.IsDisposed && DesktopLayer.IsWindowVisible(playback.Window.Handle)
        && DesktopLayer.Find(createIfMissing: false) == playback.Parent;

    public void Play(Display display, string path, Action failed)
    {
        Stop(display.Id);
        var parent = DesktopLayer.Find();
        if (parent == 0)
            throw new IOException("Не удалось подключить анимированные обои к рабочему столу Windows.");

        var media = new WallpaperMedia(path);
        HwndSource? window = null;
        try
        {
            window = DesktopLayer.CreateSurface(parent, display.Bounds, "WallpaperMaster · Обои");
            window.RootVisual = media.View;
            var playback = new Playback(display.Bounds, path, parent, window, media);
            players.Add(display.Id, playback);
            media.Failed += () =>
            {
                if (!ReferenceEquals(players.GetValueOrDefault(display.Id), playback))
                    return;
                Stop(display.Id);
                failed();
            };
            media.Start();
        }
        catch
        {
            if (players.ContainsKey(display.Id))
                Stop(display.Id);
            else
            {
                media.Dispose();
                window?.Dispose();
            }
            throw;
        }
    }

    public void Stop(string id)
    {
        if (!players.Remove(id, out var player))
            return;
        try
        {
            player.Media.Dispose();
        }
        finally
        {
            player.Window.Dispose();
        }
    }

    public BitmapSource? SampleFrame(string id)
    {
        if (!players.TryGetValue(id, out var player) || player.Window.IsDisposed || !player.Media.View.IsVisible)
            return null;
        var view = player.Media.View;
        if (view.ActualWidth <= 0 || view.ActualHeight <= 0)
            return null;
        try
        {
            if (WallpaperFiles.IsVideo(player.Path))
            {
                var width = player.Bounds.Width;
                var height = player.Bounds.Height;
                using var image = new System.Drawing.Bitmap(width, height);
                using var graphics = System.Drawing.Graphics.FromImage(image);
                var dc = graphics.GetHdc();
                bool printed;
                // WPF's off-screen renderer omits MediaElement; ask Windows to render our own video window.
                try { printed = PrintWindow(player.Window.Handle, dc, 3); } // PW_CLIENTONLY | PW_RENDERFULLCONTENT
                finally { graphics.ReleaseHdc(dc); }
                if (!printed)
                    return null;
                using var small = new System.Drawing.Bitmap(image, 96, 54);
                using var stream = new MemoryStream();
                small.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                stream.Position = 0;
                return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
                context.DrawRectangle(new VisualBrush(view), null, new Rect(0, 0, 96, 54));
            var bitmap = new RenderTargetBitmap(96, 54, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            return bitmap;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ExternalException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        foreach (var id in new List<string>(players.Keys))
            Stop(id);
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint window, nint dc, uint flags);
}

internal static class DesktopLayer
{
    private const uint CreateWallpaperLayer = 0x052C;

    public static HwndSource CreateSurface(nint parent, DisplayBounds bounds, string name, bool transparent = false)
    {
        var position = new Point(bounds.Left, bounds.Top);
        MapWindowPoints(0, parent, ref position, 1);
        var parameters = new HwndSourceParameters(name, bounds.Width, bounds.Height)
        {
            ParentWindow = parent,
            PositionX = position.X,
            PositionY = position.Y,
            // WS_CHILD | WS_VISIBLE | WS_DISABLED. Do not clip siblings through the transparent overlay.
            WindowStyle = 0x58000000,
            ExtendedWindowStyle = 0x08000020, // WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
            UsesPerPixelTransparency = transparent,
            AcquireHwndFocusInMenuMode = false
        };
        var source = new HwndSource(parameters);
        if (!transparent)
        {
            // HWND_BOTTOM; leave the wallpaper under the widgets when playback changes.
            SetWindowPos(source.Handle, 1, 0, 0, 0, 0, 0x13); // SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE
        }
        return source;
    }

    public static nint Find(bool createIfMissing = true)
    {
        var programManager = FindWindow("Progman", null);
        if (programManager == 0)
            return 0;
        var host = Locate(programManager);
        if (host != 0 || !createIfMissing)
            return host;

        // Explorer's wallpaper layer has no public creation API. Leave the regular
        // wallpaper visible if this shell layout cannot be confirmed.
        SendMessageTimeout(programManager, CreateWallpaperLayer, 0xD, 1, 2, 400, out _);
        host = Locate(programManager);
        if (host == 0)
        {
            SendMessageTimeout(programManager, CreateWallpaperLayer, 0, 0, 2, 400, out _);
            host = Locate(programManager);
        }
        return host;
    }

    private static nint Locate(nint programManager)
    {
        var icons = FindWindowEx(programManager, 0, "SHELLDLL_DefView", null);
        if (icons != 0)
        {
            var child = FindWindowEx(programManager, icons, "WorkerW", null);
            if (IsWallpaperLayer(child))
                return child;
        }

        nint host = 0;
        EnumWindows((window, _) =>
        {
            if (FindWindowEx(window, 0, "SHELLDLL_DefView", null) == 0)
                return true;
            var behindIcons = FindWindowEx(0, window, "WorkerW", null);
            if (!IsWallpaperLayer(behindIcons))
                return true;
            host = behindIcons;
            return false;
        }, 0);
        return host;
    }

    private static bool IsWallpaperLayer(nint handle) =>
        handle != 0 && IsWindowVisible(handle) && FindWindowEx(handle, 0, "SHELLDLL_DefView", null) == 0;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    private delegate bool EnumWindowsCallback(nint window, nint argument);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint argument);

    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    internal static extern int MapWindowPoints(nint from, nint to, ref Point point, uint points);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint below, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(nint window, uint message, nuint wParam, nint lParam,
        uint flags, uint timeout, out nuint result);
}
