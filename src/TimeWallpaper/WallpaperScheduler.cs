using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using TimeWallpaper.Core;

namespace TimeWallpaper;

internal sealed class WallpaperScheduler(SettingsStore store, Func<IWallpaper>? createWallpaper = null,
    Func<DateTime>? clock = null, IAnimatedWallpaper? animatedWallpaper = null) : IDisposable
{
    private sealed record Applied(Occurrence Occurrence, string Path);
    private sealed record PlaybackFailures(Occurrence Occurrence, HashSet<string> Paths);
    private readonly Dictionary<string, Applied> applied = new(Schedule.MonitorIds);
    private readonly Dictionary<string, PlaybackFailures> playbackFailures = new(Schedule.MonitorIds);
    private readonly IAnimatedWallpaper animations = animatedWallpaper ?? new DesktopAnimations();
    private List<Display> displays = [];
    public IReadOnlyList<Display> Displays => displays;
    public string Status { get; private set; } = "Проверка расписания…";
    public string? Problem { get; private set; }
    public event Action? Changed;

    internal WallpaperBackdropInfo? Backdrop(Display display, bool sampleFrame)
    {
        if (applied.TryGetValue(display.Id, out var current) && WallpaperFiles.IsAnimated(current.Path)
            && animations.IsPlaying(display, current.Path))
            return new WallpaperBackdropInfo(current.Path, WallpaperPosition.Stretch, System.Windows.Media.Colors.Black,
                sampleFrame ? animations.SampleFrame(display.Id) : null);

        try
        {
            using var wallpaper = new Wallpaper();
            return wallpaper.GetBackdrop(display.Id);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Check(bool force = false)
    {
        var now = clock?.Invoke() ?? DateTime.Now;
        string? displayError = null;
        var problems = new List<string>();
        var activeCount = 0;
        var appliedCount = 0;

        try
        {
            using var wallpaper = createWallpaper?.Invoke() ?? new Wallpaper();
            displays = wallpaper.Displays();
            foreach (var id in applied.Keys.Concat(playbackFailures.Keys).Distinct(Schedule.MonitorIds)
                .Except(displays.Select(display => display.Id), Schedule.MonitorIds).ToArray())
                ClearDisplay(id);

            var active = displays.Select(display =>
                (Display: display, Occurrence: Schedule.Active(store.Current.Rules, display.Id, now))).ToArray();
            foreach (var (display, occurrence) in active)
            {
                if (playbackFailures.TryGetValue(display.Id, out var failed)
                    && (force || failed.Occurrence != occurrence))
                    playbackFailures.Remove(display.Id);
            }
            var sceneGroups = active.Select(item => item.Occurrence)
                .OfType<Occurrence>().Where(item => item.Rule.SourceKind == SourceKind.DailyScene)
                .ToLookup(item => SceneRoot(item.Rule), StringComparer.OrdinalIgnoreCase);
            foreach (var (display, occurrence) in active)
            {
                if (occurrence is null)
                {
                    ClearDisplay(display.Id);
                    continue;
                }

                activeCount++;
                try
                {
                    var path = occurrence.Rule.SourceKind == SourceKind.DailyScene
                        ? ResolveScene(occurrence, now, sceneGroups[SceneRoot(occurrence.Rule)])
                        : Resolve(occurrence);
                    var current = new Applied(occurrence, path);
                    var animated = WallpaperFiles.IsAnimated(path);
                    if (PlaybackFailed(occurrence, path))
                        throw new IOException(PlaybackError(path));
                    if (!force && applied.GetValueOrDefault(display.Id) == current
                        && (!animated || animations.IsPlaying(display, path)))
                        continue;

                    if (animated)
                        animations.Play(display, path, () =>
                        {
                            if (!playbackFailures.TryGetValue(display.Id, out var failed))
                            {
                                failed = new PlaybackFailures(occurrence, new(StringComparer.OrdinalIgnoreCase));
                                playbackFailures[display.Id] = failed;
                            }
                            failed.Paths.Add(path);
                            applied.Remove(display.Id);
                            Status = Problem = $"{display.Label} · {PlaybackError(path)}";
                            Changed?.Invoke();
                        });
                    else
                    {
                        wallpaper.Set(display.Id, path);
                        animations.Stop(display.Id);
                    }
                    applied[display.Id] = current;
                    appliedCount++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
                {
                    applied.Remove(display.Id);
                    animations.Stop(display.Id);
                    var reason = ex is COMException ? "Windows не смогла установить изображение. Проверь файл и настройки Windows." : ex.Message;
                    problems.Add($"{display.Label} · {reason}");
                }
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
        {
            displayError = $"Не удалось получить список мониторов Windows (код 0x{ex.HResult:X8}). Программа попробует снова.";
        }

        Problem = displayError ?? (problems.Count != 0 ? string.Join(Environment.NewLine, problems) : null);
        var status = Problem ?? (
            activeCount == 0 ? "Сейчас нет активных правил."
            : appliedCount != 0 ? $"Обои применены · {appliedCount} из {activeCount}"
            : $"Расписание действует · мониторов: {activeCount}");
        Status = status;
        Changed?.Invoke();
    }

    private string Resolve(Occurrence occurrence)
    {
        var rule = occurrence.Rule;
        if (rule.SourceKind == SourceKind.File)
        {
            if (!File.Exists(rule.Path))
                throw new IOException($"Файл недоступен: {rule.Path}");
            if (!applied.TryGetValue(rule.MonitorId, out var last) || last.Occurrence != occurrence)
                if (!CanOpenWallpaper(rule.Path))
                    throw new IOException($"Не удалось открыть файл обоев: {rule.Path}");
            return rule.Path;
        }

        store.Current.Choices.TryGetValue(rule.Id, out var previous);
        if (previous is not null && previous.Start == occurrence.Start && SamePath(previous.Folder, rule.Path)
            && !PlaybackFailed(occurrence, previous.Path) && File.Exists(previous.Path) && (applied.TryGetValue(rule.MonitorId, out var lastChoice)
                && lastChoice.Occurrence == occurrence && SamePath(lastChoice.Path, previous.Path)
                || CanOpenWallpaper(previous.Path)))
            return previous.Path;

        List<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(rule.Path).Where(WallpaperFiles.IsSupported).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Папка недоступна: {rule.Path}", ex);
        }

        Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(candidates));
        if (previous is not null)
            candidates = candidates.OrderBy(path => SamePath(path, previous.Path)).ToList();
        var path = candidates.FirstOrDefault(candidate => !PlaybackFailed(occurrence, candidate) && CanOpenWallpaper(candidate));
        if (path is null)
            throw new IOException($"В папке нет доступных изображений или видео: {rule.Path}");

        var choices = new Dictionary<Guid, ImageChoice>(store.Current.Choices)
        {
            [rule.Id] = new(occurrence.Start, rule.Path, path)
        };
        try
        {
            store.Save(store.Current with { Choices = choices });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("Не удалось сохранить случайный выбор. Проверь доступ к папке настроек.", ex);
        }

        return path;
    }

    private string ResolveScene(Occurrence occurrence, DateTime now, IEnumerable<Occurrence> group)
    {
        var rule = occurrence.Rule;
        var root = SceneRoot(rule);
        var frame = rule.Frame!.Value;
        var day = SceneDay(rule, now);
        var previous = SceneChoice(rule);
        if (previous is not null && previous.Day == day && ReadScene(previous.Folder) is { } selected)
            return selected[frame];

        var candidates = SceneCatalog.CompleteFolders(root).ToArray();
        Random.Shared.Shuffle(candidates);
        foreach (var folder in candidates.OrderBy(folder => previous != null && SamePath(folder, previous.Folder)))
        {
            if (ReadScene(folder) is not { } paths)
                continue;
            if (Enum.GetValues<SceneFrame>().Except(paths.Keys).Any(other =>
                SceneCatalog.FramePath(folder, other) is not { } path || !CanOpenWallpaper(path)))
                continue;

            var choices = new Dictionary<string, DailySceneChoice>(store.Current.DailyScenes, StringComparer.OrdinalIgnoreCase)
            {
                [root] = new(day, folder)
            };
            try
            {
                store.Save(store.Current with { DailyScenes = choices });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("Не удалось сохранить выбранное место. Проверь доступ к папке настроек.", ex);
            }
            return paths[frame];
        }
        throw new IOException($"Не найдено доступное место с пятью кадрами в папке {root}.");

        Dictionary<SceneFrame, string>? ReadScene(string folder)
        {
            var paths = new Dictionary<SceneFrame, string>();
            foreach (var item in group)
            {
                var required = item.Rule.Frame!.Value;
                if (paths.TryGetValue(required, out var shared))
                {
                    if (PlaybackFailed(item, shared))
                        return null;
                    continue;
                }
                var path = SceneCatalog.FramePath(folder, required);
                if (path is null || PlaybackFailed(item, path))
                    return null;
                var alreadyShown = applied.TryGetValue(item.Rule.MonitorId, out var last)
                    && last.Occurrence == item && SamePath(last.Path, path);
                if (!alreadyShown && !CanOpenWallpaper(path))
                    return null;
                paths[required] = path;
            }
            return paths;
        }
    }

    public DailySceneChoice? SceneChoice(Rule rule)
    {
        var root = SceneRoot(rule);
        var choice = store.Current.DailyScenes.GetValueOrDefault(root);
        return choice != null && SceneCatalog.IsIncluded(root, choice.Folder) ? choice : null;
    }

    private DateOnly SceneDay(Rule rule, DateTime now)
    {
        var root = SceneRoot(rule);
        // Monitors sharing a catalog use the earliest morning change on each weekday.
        var morningRules = store.Current.Rules.Where(item => item.SourceKind == SourceKind.DailyScene
                && item.Frame == SceneFrame.Morning && SamePath(SceneRoot(item), root))
            .GroupBy(item => item.Day)
            .Select(group => group.MinBy(item => item.Start)! with { MonitorId = rule.MonitorId });
        return DateOnly.FromDateTime(Schedule.Active(morningRules, rule.MonitorId, now)?.Start ?? now);
    }

    private static string SceneRoot(Rule rule) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(rule.Path));

    public string? Preview(Rule rule, out bool example)
    {
        example = false;
        if (rule.SourceKind == SourceKind.File)
            return rule.Path;
        var now = clock?.Invoke() ?? DateTime.Now;
        var active = Schedule.Active(store.Current.Rules, rule.MonitorId, now);
        if (rule.SourceKind == SourceKind.DailyScene)
        {
            try
            {
                var frame = rule.Frame!.Value;
                if (SceneChoice(rule) is { } scene && SceneCatalog.FramePath(scene.Folder, frame) is { } path)
                {
                    example = active?.Rule.Id != rule.Id || scene.Day != SceneDay(rule, now);
                    return path;
                }
                example = true;
                return SceneCatalog.CompleteFolders(rule.Path).Select(folder => SceneCatalog.FramePath(folder, frame))
                    .FirstOrDefault(path => path != null && CanOpenWallpaper(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        if (active?.Rule.Id == rule.Id && store.Current.Choices.TryGetValue(rule.Id, out var choice)
            && choice.Start == active.Start && SamePath(choice.Folder, rule.Path) && File.Exists(choice.Path))
            return choice.Path;

        example = true;
        try
        {
            return Directory.EnumerateFiles(rule.Path).Where(WallpaperFiles.IsSupported).FirstOrDefault(CanOpenWallpaper);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static BitmapImage LoadPreview(string path)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 800;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static bool CanOpenWallpaper(string path)
    {
        try
        {
            if (WallpaperFiles.IsVideo(path))
            {
                using var stream = File.OpenRead(path);
                Span<byte> header = stackalloc byte[8];
                return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                    && header[4..].SequenceEqual("ftyp"u8);
            }
            LoadPreview(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or InvalidOperationException or FormatException or COMException)
        {
            return false;
        }
    }

    private static bool SamePath(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private bool PlaybackFailed(Occurrence occurrence, string path) =>
        playbackFailures.TryGetValue(occurrence.Rule.MonitorId, out var failed)
        && failed.Occurrence == occurrence && failed.Paths.Contains(path);

    private void ClearDisplay(string id)
    {
        animations.Stop(id);
        applied.Remove(id);
        playbackFailures.Remove(id);
    }

    private static string PlaybackError(string path) => WallpaperFiles.IsVideo(path)
        ? $"Не удалось воспроизвести «{Path.GetFileName(path)}». Попробуй MP4 с кодеком H.264."
        : $"Не удалось воспроизвести GIF «{Path.GetFileName(path)}». Проверь файл.";

    public void Dispose() => animations.Dispose();
}
