using System;
using System.Linq;

namespace TimeWallpaper;

internal enum WidgetKind
{
    Calendar, Countdown, FocusTimer, Stopwatch, Note, Todo, Habit, WorldTime,
    Battery, Cpu, Memory, Storage, Network, NowPlaying, Photos, Quote, Scene,
    YearProgress, WeekPlan, Uptime
}

internal enum WidgetTone { Auto, Light, Dark }

internal sealed record WidgetItem(Guid Id, WidgetKind Kind)
{
    public int Variant { get; init; }
    public double X { get; init; } = 0.85;
    public double Y { get; init; } = 0.15;
    public double Scale { get; init; } = 1;
    public double Opacity { get; init; } = 0.9;
    public string Color { get; init; } = "#71B8FF";
    public WidgetTone Tone { get; init; }
    public string Content { get; init; } = "";
    public DateTimeOffset? TimerStarted { get; init; }
    public double TimerElapsedSeconds { get; init; }

    public bool IsValid => Id != Guid.Empty && Enum.IsDefined(Kind) && Variant is >= 0 and < 5
        && X is >= 0 and <= 1 && Y is >= 0 and <= 1 && Scale is >= 0.65 and <= 1.65
        && Opacity is >= 0.35 and <= 1 && WidgetColors.IsHex(Color) && Enum.IsDefined(Tone)
        && Content is { Length: <= 12000 } && double.IsFinite(TimerElapsedSeconds) && TimerElapsedSeconds >= 0;
}

internal static class WidgetColors
{
    public static bool IsHex(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(Uri.IsHexDigit);
}
