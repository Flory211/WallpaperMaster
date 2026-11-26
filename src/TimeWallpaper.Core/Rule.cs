using System.Globalization;

namespace TimeWallpaper.Core;

public enum SourceKind { File, Folder, DailyScene }

public enum SceneFrame { Morning = 1, Day, LateAfternoon, Evening, Night }

public static class SceneFrames
{
    public static string Label(this SceneFrame frame) => frame switch
    {
        SceneFrame.Morning => "Утро",
        SceneFrame.Day => "День",
        SceneFrame.LateAfternoon => "К вечеру",
        SceneFrame.Evening => "Вечер",
        SceneFrame.Night => "Ночь",
        _ => throw new ArgumentOutOfRangeException(nameof(frame))
    };
}

public sealed record Rule(Guid Id, string MonitorId, DayOfWeek Day, TimeOnly Start, TimeOnly? End,
    SourceKind SourceKind, string Path)
{
    public SceneFrame? Frame { get; init; }

    public string? ValidationError()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(MonitorId) || !Enum.IsDefined(Day) || !Enum.IsDefined(SourceKind))
            return "Проверь день, монитор и тип источника.";
        if (End == Start)
            return "Время окончания должно отличаться от времени начала.";
        if (string.IsNullOrWhiteSpace(Path) || !System.IO.Path.IsPathFullyQualified(Path))
            return "Выбери файл или папку.";
        if (SourceKind == SourceKind.File && !WallpaperFiles.IsSupported(Path))
            return "Выбери файл JPG, JPEG, PNG, GIF или MP4.";
        if (SourceKind == SourceKind.DailyScene && (Frame is not { } frame || !Enum.IsDefined(frame)))
            return "Выбери время суток для случайного места.";
        return null;
    }

    public static string DayName(DayOfWeek day) =>
        CultureInfo.GetCultureInfo("ru-RU").DateTimeFormat.GetDayName(day);

    public string TimeText => End is { } end
        ? $"{Start:HH:mm}–{end:HH:mm}{(end < Start ? " (+1 день)" : "")}"
        : $"{Start:HH:mm}";

    public string Description => $"{DayName(Day)}, {TimeText} · {System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'))}";
}

public static class WallpaperFiles
{
    public static bool IsSupported(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".mp4";

    public static bool IsVideo(string path) =>
        string.Equals(System.IO.Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase);

    public static bool IsAnimated(string path) =>
        IsVideo(path) || string.Equals(System.IO.Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);
}
