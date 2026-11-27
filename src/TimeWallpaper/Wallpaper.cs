using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace TimeWallpaper;

internal readonly record struct DisplayBounds(int Left, int Top, int Width, int Height);
internal sealed record Display(string Id, string Label, bool Connected = true, DisplayBounds Bounds = default);

internal interface IWallpaper : IDisposable
{
    List<Display> Displays();
    void Set(string monitorId, string path);
}

internal sealed class Wallpaper : IWallpaper
{
    private readonly IDesktopWallpaper api = (IDesktopWallpaper)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!)!;

    public List<Display> Displays()
    {
        api.GetMonitorDevicePathCount(out var count);
        var displays = new List<Display>();
        for (uint i = 0; i < count; i++)
        {
            api.GetMonitorDevicePathAt(i, out var id);
            if (api.GetMonitorRECT(id, out var rect) != 0 || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
                continue;

            var bounds = new DisplayBounds(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
            displays.Add(new Display(id,
                $"Монитор {displays.Count + 1} · {bounds.Width} × {bounds.Height} · ({bounds.Left}, {bounds.Top})",
                Bounds: bounds));
        }

        return displays;
    }

    public void Set(string monitorId, string path) => api.SetWallpaper(monitorId, path);

    internal WallpaperBackdropInfo GetBackdrop(string monitorId)
    {
        api.GetWallpaper(monitorId, out var path);
        api.GetBackgroundColor(out var color);
        api.GetPosition(out var position);
        return new WallpaperBackdropInfo(string.IsNullOrEmpty(path) ? null : path, position,
            Color.FromRgb((byte)color, (byte)(color >> 8), (byte)(color >> 16)));
    }

    public void Dispose() => Marshal.FinalReleaseComObject(api);

    // Keep exactly the order of the first five entries of the Windows COM interface.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
        void GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorId);
        void GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out Rect displayRect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(WallpaperPosition position);
        void GetPosition(out WallpaperPosition position);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }
}
