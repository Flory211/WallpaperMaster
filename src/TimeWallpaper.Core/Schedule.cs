namespace TimeWallpaper.Core;

public sealed record Occurrence(Rule Rule, DateTime Start);

public static class Schedule
{
    private const int Week = 7;
    public static StringComparer MonitorIds { get; } = StringComparer.OrdinalIgnoreCase;

    public static Occurrence? Active(IEnumerable<Rule> rules, string monitorId, DateTime now)
    {
        var latest = Occurrences(rules, monitorId, now)
            .Where(item => item.Start <= now)
            .MaxBy(item => item.Start);
        if (latest is null || latest.Rule.End is not { } end)
            return latest;

        var endDate = latest.Start.Date.AddDays(end < latest.Rule.Start ? 1 : 0);
        return now < endDate.Add(end.ToTimeSpan()) ? latest : null;
    }

    public static DateTime? Next(IEnumerable<Rule> rules, string monitorId, DateTime now) =>
        Occurrences(rules, monitorId, now)
            .Select(item => (DateTime?)(item.Start > now ? item.Start : item.Start.AddDays(Week)))
            .Min();

    private static IEnumerable<Occurrence> Occurrences(IEnumerable<Rule> rules, string monitorId, DateTime now)
    {
        var today = DayIndex(now.DayOfWeek);
        var monday = now.Date.AddDays(-today);
        foreach (var rule in rules.Where(rule => MonitorIds.Equals(rule.MonitorId, monitorId)))
        {
            var start = monday.AddDays(DayIndex(rule.Day)).Add(rule.Start.ToTimeSpan());
            // Include both this week's start and the previous one when this week's start is still ahead.
            yield return new Occurrence(rule, start);
            if (start > now)
                yield return new Occurrence(rule, start.AddDays(-Week));
        }
    }

    public static List<(Rule First, Rule Second)> Conflicts(IEnumerable<Rule> rules)
    {
        var conflicts = new List<(Rule, Rule)>();
        foreach (var monitor in rules.GroupBy(rule => rule.MonitorId, MonitorIds))
        {
            var ordered = monitor.OrderBy(StartInWeek).ToArray();
            for (var first = 0; first < ordered.Length; first++)
            {
                for (var second = first + 1; second < ordered.Length; second++)
                {
                    var a = ordered[first];
                    var b = ordered[second];
                    var distance = StartInWeek(b) - StartInWeek(a);
                    if (distance == TimeSpan.Zero || distance < PeriodLength(a)
                        || TimeSpan.FromDays(Week) - distance < PeriodLength(b))
                        conflicts.Add((a, b));
                }
            }
        }
        return conflicts;
    }

    private static int DayIndex(DayOfWeek day) => ((int)day + 6) % Week;
    private static TimeSpan StartInWeek(Rule rule) => TimeSpan.FromDays(DayIndex(rule.Day)) + rule.Start.ToTimeSpan();
    private static TimeSpan PeriodLength(Rule rule) =>
        rule.End is { } end ? end - rule.Start : TimeSpan.Zero;
}
