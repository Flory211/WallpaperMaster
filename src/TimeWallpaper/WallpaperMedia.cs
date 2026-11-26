using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TimeWallpaper.Core;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace TimeWallpaper;

internal sealed class WallpaperMedia : IDisposable
{
    private readonly MediaElement? video;
    private readonly GifFrames? gif;
    public FrameworkElement View { get; }
    public event Action? Failed;

    public WallpaperMedia(string path, Stretch stretch = Stretch.UniformToFill)
    {
        if (WallpaperFiles.IsVideo(path))
        {
            video = new MediaElement
            {
                Source = new Uri(path, UriKind.Absolute),
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Close,
                IsMuted = true,
                Volume = 0,
                Stretch = stretch,
                IsHitTestVisible = false
            };
            video.MediaOpened += OnOpened;
            video.MediaEnded += OnEnded;
            video.MediaFailed += OnFailed;
            View = video;
        }
        else
        {
            gif = new GifFrames(path, stretch, () => Failed?.Invoke());
            View = gif.View;
        }
    }

    public void Start()
    {
        video?.Play();
        gif?.Start();
    }

    private void OnOpened(object sender, RoutedEventArgs args)
    {
        if (video?.NaturalVideoWidth <= 0 || video?.NaturalVideoHeight <= 0)
            Failed?.Invoke();
    }

    private void OnEnded(object sender, RoutedEventArgs args)
    {
        video!.Position = TimeSpan.Zero;
        video.Play();
    }

    private void OnFailed(object? sender, ExceptionRoutedEventArgs args) => Failed?.Invoke();

    public void Dispose()
    {
        if (video != null)
        {
            video.MediaOpened -= OnOpened;
            video.MediaEnded -= OnEnded;
            video.MediaFailed -= OnFailed;
            video.Close();
        }
        gif?.Dispose();
    }

    private sealed class GifFrames : IDisposable
    {
        private readonly FileStream source;
        private readonly Drawing.Image original;
        private readonly Drawing.Bitmap buffer;
        private readonly WriteableBitmap bitmap;
        private readonly Action failed;
        private bool disposed;
        private int queued;
        public Image View { get; }

        public GifFrames(string path, Stretch stretch, Action failed)
        {
            this.failed = failed;
            source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Drawing.Image? decoded = null;
            try
            {
                original = decoded = Drawing.Image.FromStream(source);
                var scale = Math.Min(1, Math.Min(1920d / original.Width, 1080d / original.Height));
                var width = Math.Max(1, (int)(scale * original.Width));
                var height = Math.Max(1, (int)(scale * original.Height));
                bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
                buffer = new Drawing.Bitmap(width, height, DrawingImaging.PixelFormat.Format32bppPArgb);
                View = new Image { Source = bitmap, Stretch = stretch, IsHitTestVisible = false };
            }
            catch
            {
                decoded?.Dispose();
                source.Dispose();
                throw;
            }
        }

        public void Start()
        {
            Render();
            if (Drawing.ImageAnimator.CanAnimate(original))
                Drawing.ImageAnimator.Animate(original, FrameChanged);
        }

        private void FrameChanged(object? sender, EventArgs args)
        {
            if (Interlocked.Exchange(ref queued, 1) != 0)
                return;
            View.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                Interlocked.Exchange(ref queued, 0);
                if (disposed)
                    return;
                try
                {
                    Drawing.ImageAnimator.UpdateFrames(original);
                    Render();
                }
                catch (Exception ex) when (ex is ArgumentException or ExternalException or InvalidOperationException)
                {
                    failed();
                }
            }));
        }

        private void Render()
        {
            var area = new Drawing.Rectangle(0, 0, buffer.Width, buffer.Height);
            using (var graphics = Drawing.Graphics.FromImage(buffer))
            {
                graphics.Clear(Drawing.Color.Black);
                graphics.DrawImage(original, area);
            }
            var pixels = buffer.LockBits(area, DrawingImaging.ImageLockMode.ReadOnly, buffer.PixelFormat);
            try
            {
                bitmap.WritePixels(new Int32Rect(0, 0, area.Width, area.Height), pixels.Scan0,
                    pixels.Stride * area.Height, pixels.Stride);
            }
            finally
            {
                buffer.UnlockBits(pixels);
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            Drawing.ImageAnimator.StopAnimate(original, FrameChanged);
            original.Dispose();
            source.Dispose();
            buffer.Dispose();
        }
    }
}
