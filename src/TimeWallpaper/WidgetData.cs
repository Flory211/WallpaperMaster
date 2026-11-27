using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TimeWallpaper.Core;

namespace TimeWallpaper;

internal sealed record WidgetReading(string Value, string Detail, double? Progress = null,
    IReadOnlyList<double>? Samples = null, IReadOnlyList<string>? Lines = null, string? ImagePath = null,
    IReadOnlyList<string>? ImagePaths = null);

internal sealed class WidgetData : IDisposable
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly char[] NewLine = ['\r', '\n'];
    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"
    };
    private static readonly Dictionary<string, string> CityZones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Новосибирск"] = "Asia/Novosibirsk", ["Москва"] = "Europe/Moscow",
        ["Лондон"] = "Europe/London", ["Париж"] = "Europe/Paris", ["Токио"] = "Asia/Tokyo",
        ["Пекин"] = "Asia/Shanghai", ["Нью-Йорк"] = "America/New_York",
        ["Екатеринбург"] = "Asia/Yekaterinburg", ["Владивосток"] = "Asia/Vladivostok"
    };

    private readonly Queue<double> cpuHistory = new();
    private readonly Queue<double> networkHistory = new();
    private readonly Queue<double> batteryHistory = new();
    private readonly Queue<double> memoryHistory = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, TimeZoneInfo?> timeZones = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long ReadAt, WidgetReading Reading)> drives = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long ReadAt, string[] Paths)> photoFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long ReadAt, string[] Paths)> sceneFolders = new(StringComparer.OrdinalIgnoreCase);
    private (ulong Idle, ulong Total)? cpuPrevious;
    private (long Received, long Sent, long Time)? networkPrevious;
    private long cpuAt = -1000;
    private long batteryAt = -1000;
    private long memoryAt = -1000;
    private long networkAt = -1000;
    private long mediaAt = -8000;
    private WidgetReading cpu = new("—", "Собираем данные");
    private WidgetReading battery = new("—", "Показания недоступны");
    private WidgetReading memory = new("—", "Показания недоступны");
    private WidgetReading network = new("—", "Собираем данные");
    private WidgetReading media = new("—", "Ищем активный плеер");
    private Task<WidgetReading>? mediaTask;
    private bool disposed;

    public WidgetReading Read(WidgetItem item, DateTime now, string? wallpaperPath)
    {
        var content = item.Content?.Trim() ?? string.Empty;
        var ticks = Environment.TickCount64;
        return item.Kind switch
        {
            WidgetKind.Calendar => Calendar(now),
            WidgetKind.Countdown => Countdown(content, now),
            WidgetKind.FocusTimer => FocusTimer(item, content, now),
            WidgetKind.Stopwatch => StopwatchReading(item, now),
            WidgetKind.Note => TextReading(content, "Добавь текст заметки"),
            WidgetKind.Todo => Checklist(content, "Добавь дела"),
            WidgetKind.Habit => Checklist(content, "Добавь привычки"),
            WidgetKind.WorldTime => WorldTime(content, now),
            WidgetKind.Battery => Battery(ticks),
            WidgetKind.Cpu => Cpu(ticks),
            WidgetKind.Memory => Memory(ticks),
            WidgetKind.Storage => Storage(content, ticks),
            WidgetKind.Network => Network(ticks),
            WidgetKind.NowPlaying => Media(ticks),
            WidgetKind.Photos => Photos(content, now, ticks, wallpaperPath),
            WidgetKind.Quote => TextReading(content, "Добавь свою цитату"),
            WidgetKind.Scene => Scene(wallpaperPath, ticks),
            WidgetKind.YearProgress => YearProgress(now),
            WidgetKind.WeekPlan => WeekPlan(content, now),
            WidgetKind.Uptime => Uptime(ticks),
            _ => new("—", string.Empty)
        };
    }

    private static WidgetReading Calendar(DateTime now)
    {
        var first = new DateTime(now.Year, now.Month, 1);
        var leftPadding = ((int)first.DayOfWeek + 6) % 7;
        var days = DateTime.DaysInMonth(now.Year, now.Month);
        var lines = new List<string> { "Пн Вт Ср Чт Пт Сб Вс" };
        for (var day = 1 - leftPadding; day <= days; day += 7)
        {
            lines.Add(string.Join(" ", Enumerable.Range(day, 7)
                .Select(index => index >= 1 && index <= days ? index.ToString("00") : "  ")));
        }
        return new(now.ToString("dd MMMM", Russian), now.ToString("dddd", Russian), (now.Day - 1d) / days, Lines: lines);
    }

    private static WidgetReading Countdown(string content, DateTime now)
    {
        var fields = content.Split('|', 3, StringSplitOptions.TrimEntries);
        if (!DateTimeOffset.TryParse(fields[0], Russian, DateTimeStyles.AllowWhiteSpaces, out var target))
            return new("—", content.Length == 0 ? "Укажи дату события" : "Проверь дату события");
        var label = fields.Length > 1 && fields[1].Length > 0
            ? fields[1]
            : target.ToString("d MMMM yyyy", Russian);
        var remaining = target - new DateTimeOffset(now);
        if (remaining <= TimeSpan.Zero)
            return new("Событие наступило", label, 1);
        var value = remaining.TotalDays >= 1
            ? $"{remaining.Days} д. {remaining.Hours:00} ч."
            : Duration(Math.Ceiling(remaining.TotalSeconds));
        double? progress = null;
        if (fields.Length == 3 && DateTimeOffset.TryParse(fields[2], Russian, DateTimeStyles.AllowWhiteSpaces, out var start))
        {
            var total = target - start;
            if (total > TimeSpan.Zero)
                progress = Math.Clamp(1 - remaining.TotalSeconds / total.TotalSeconds, 0, 1);
        }
        return new(value, label, progress);
    }

    private static WidgetReading FocusTimer(WidgetItem item, string content, DateTime now)
    {
        var minutes = int.TryParse(content, out var entered) ? Math.Clamp(entered, 1, 180) : 25;
        var total = minutes * 60d;
        var elapsed = Elapsed(item, now);
        var remaining = Math.Max(0, total - elapsed);
        var detail = remaining == 0 ? "Время вышло" : item.TimerStarted.HasValue ? "Фокус" : $"{minutes} мин";
        return new(Duration(Math.Ceiling(remaining)), detail, Math.Min(1, elapsed / total));
    }

    private static WidgetReading StopwatchReading(WidgetItem item, DateTime now)
    {
        var elapsed = Elapsed(item, now);
        return new(Duration(elapsed), item.TimerStarted.HasValue ? "Идёт" : "На паузе", elapsed % 60 / 60);
    }

    private static double Elapsed(WidgetItem item, DateTime now)
    {
        var saved = double.IsFinite(item.TimerElapsedSeconds) ? Math.Max(0, item.TimerElapsedSeconds) : 0;
        return item.TimerStarted is { } started
            ? saved + Math.Max(0, (new DateTimeOffset(now) - started).TotalSeconds)
            : saved;
    }

    private static string Duration(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TimeSpan.MaxValue.TotalSeconds - 1));
        var hours = (long)time.TotalHours;
        return hours > 0 ? $"{hours:00}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes:00}:{time.Seconds:00}";
    }

    private static string[] SplitLines(string value) =>
        value.Split(NewLine, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static WidgetReading TextReading(string content, string placeholder)
    {
        var lines = SplitLines(content);
        return lines.Length == 0
            ? new(placeholder, string.Empty)
            : new(lines[0], lines.Length > 1 ? lines[1] : string.Empty, Lines: lines);
    }

    private static WidgetReading Checklist(string content, string placeholder)
    {
        var done = 0;
        var lines = new List<string>();
        var samples = new List<double>();
        foreach (var line in SplitLines(content))
        {
            var text = line.StartsWith("- ", StringComparison.Ordinal) ? line[2..].TrimStart() : line;
            var completed = text.StartsWith("[x]", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("☑", StringComparison.Ordinal);
            if (text.StartsWith("[ ]", StringComparison.Ordinal) || text.StartsWith("[x]", StringComparison.OrdinalIgnoreCase))
                text = text[3..].TrimStart();
            else if (text.StartsWith("☑", StringComparison.Ordinal) || text.StartsWith("☐", StringComparison.Ordinal))
                text = text[1..].TrimStart();
            if (text.Length == 0)
                continue;
            if (completed)
                done++;
            lines.Add((completed ? "☑ " : "☐ ") + text);
            samples.Add(completed ? 1 : 0);
        }

        return lines.Count == 0
            ? new(placeholder, string.Empty)
            : new($"{done} / {lines.Count}", "Выполнено", (double)done / lines.Count, Samples: samples, Lines: lines);
    }

    private WidgetReading WorldTime(string content, DateTime now)
    {
        var lines = new List<string>();
        var moment = new DateTimeOffset(now);
        double? clockProgress = null;
        foreach (var line in SplitLines(content.Length > 0 ? content : WidgetCatalog.DefaultContent(WidgetKind.WorldTime)))
        {
            var fields = line.Split('|', 2, StringSplitOptions.TrimEntries);
            var id = fields.Length == 2 ? fields[1] : CityZones.GetValueOrDefault(fields[0], fields[0]);
            var title = fields[0].Length > 0 ? fields[0] : id;
            if (!timeZones.TryGetValue(id, out var zone))
            {
                TimeZoneInfo.TryFindSystemTimeZoneById(id, out zone);
                timeZones[id] = zone;
            }
            if (zone == null)
            {
                lines.Add(title + " · пояс не найден");
                continue;
            }
            var local = TimeZoneInfo.ConvertTime(moment, zone);
            clockProgress ??= local.Minute / 60d;
            lines.Add($"{local:HH:mm}  {title}");
        }
        return new(lines.FirstOrDefault() ?? "—", lines.Count > 1 ? lines[1] : string.Empty, clockProgress, Lines: lines);
    }

    private WidgetReading Battery(long ticks)
    {
        if (ticks - batteryAt < 1000)
            return battery;
        batteryAt = ticks;
        var status = SystemInformation.PowerStatus;
        var chargeStatus = status.BatteryChargeStatus;
        if (chargeStatus == BatteryChargeStatus.Unknown)
            return battery = new("—", "Заряд недоступен");
        if (chargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery))
            return battery = new("От сети", "Батареи нет");
        var charge = status.BatteryLifePercent;
        if (charge is < 0 or > 1 || !float.IsFinite(charge))
            return battery = new("—", "Заряд недоступен");
        var detail = chargeStatus.HasFlag(BatteryChargeStatus.Charging) ? "Заряжается"
            : status.PowerLineStatus == PowerLineStatus.Online ? "От сети" : "От батареи";
        return battery = new(Percent(charge), detail, charge, Track(batteryHistory, charge));
    }

    private WidgetReading Cpu(long ticks)
    {
        if (ticks - cpuAt < 1000)
            return cpu;
        cpuAt = ticks;
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return cpu = new("—", "Показания недоступны");

        var total = kernel + user;
        if (cpuPrevious is { } previous && total > previous.Total && idle >= previous.Idle)
        {
            var load = Math.Clamp(1 - (double)(idle - previous.Idle) / (total - previous.Total), 0, 1);
            cpu = new(Percent(load), $"Логических ядер · {Environment.ProcessorCount}", load, Track(cpuHistory, load));
        }
        cpuPrevious = (idle, total);
        return cpu;
    }

    private WidgetReading Memory(long ticks)
    {
        if (ticks - memoryAt < 1000)
            return memory;
        memoryAt = ticks;
        var info = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref info) || info.TotalPhysical == 0)
            return memory = new("—", "Показания недоступны");

        var used = info.TotalPhysical - Math.Min(info.AvailablePhysical, info.TotalPhysical);
        var fraction = (double)used / info.TotalPhysical;
        return memory = new(Percent(fraction), $"{Bytes(used)} / {Bytes(info.TotalPhysical)}", fraction,
            Track(memoryHistory, fraction));
    }

    private WidgetReading Storage(string content, long ticks)
    {
        var letter = content.TrimEnd(':', '\\', '/');
        if (letter.Length > 0 && (letter.Length != 1 || !char.IsAsciiLetter(letter[0])))
            return new("—", "Укажи букву диска");
        var root = letter.Length > 0 ? char.ToUpperInvariant(letter[0]) + @":\" : Path.GetPathRoot(Environment.SystemDirectory);
        if (string.IsNullOrEmpty(root))
            return new("—", "Системный диск недоступен");
        if (drives.TryGetValue(root, out var cached) && ticks - cached.ReadAt < 15_000)
            return cached.Reading;

        WidgetReading reading;
        try
        {
            var drive = new DriveInfo(root);
            reading = drive.DriveType == DriveType.Network || !drive.IsReady
                ? new("—", $"Диск {root} недоступен")
                : DriveReading(drive);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            reading = new("—", $"Диск {root} недоступен");
        }
        drives[root] = (ticks, reading);
        return reading;
    }

    private static WidgetReading DriveReading(DriveInfo drive)
    {
        var total = drive.TotalSize;
        var free = Math.Clamp(drive.TotalFreeSpace, 0, total);
        var fraction = total > 0 ? 1 - (double)free / total : 0;
        return new(Percent(fraction), $"{drive.Name} · Свободно {Bytes(free)} из {Bytes(total)}", fraction,
            Samples: [fraction, 1 - fraction]);
    }

    private WidgetReading Network(long ticks)
    {
        if (ticks - networkAt < 1000)
            return network;
        networkAt = ticks;
        try
        {
            long received = 0, sent = 0;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var counters = adapter.GetIPStatistics();
                received += counters.BytesReceived;
                sent += counters.BytesSent;
            }
            if (networkPrevious is { } previous)
            {
                var interval = (ticks - previous.Time) / 1000d;
                var download = Math.Max(0, received - previous.Received) / interval;
                var upload = Math.Max(0, sent - previous.Sent) / interval;
                var level = Math.Clamp(Math.Log10(1 + download + upload) / 9, 0, 1);
                network = new($"↓ {Bytes(download)}/с", $"↑ {Bytes(upload)}/с", Samples: Track(networkHistory, level));
            }
            networkPrevious = (received, sent, ticks);
        }
        catch (NetworkInformationException)
        {
            network = new("—", "Сеть недоступна");
            networkPrevious = null;
        }
        return network;
    }

    private static double[] Track(Queue<double> history, double value)
    {
        if (history.Count == 32)
            history.Dequeue();
        history.Enqueue(value);
        return history.ToArray();
    }

    private static string Percent(double fraction) => $"{fraction * 100:0}%";

    private static string Bytes(double bytes)
    {
        const double KiB = 1024;
        const double MiB = KiB * KiB;
        const double GiB = MiB * KiB;
        const double TiB = GiB * KiB;
        return bytes switch
        {
            >= TiB => $"{bytes / TiB:0.#} ТБ",
            >= GiB => $"{bytes / GiB:0.#} ГБ",
            >= MiB => $"{bytes / MiB:0.#} МБ",
            >= KiB => $"{bytes / KiB:0.#} КБ",
            _ => $"{bytes:0} Б"
        };
    }

    private WidgetReading Photos(string content, DateTime now, long ticks, string? wallpaperPath)
    {
        if (content.Length == 0)
            return StaticPhoto(wallpaperPath) is { } current
                ? new(Path.GetFileNameWithoutExtension(current), "Из текущих обоев", ImagePath: current, ImagePaths: [current])
                : new("Фото", "Укажи путь в настройках");

        var path = content.Trim('"');
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            return new("Фото недоступно", "Укажи полный локальный путь");

        if (!photoFolders.TryGetValue(path, out var cached) || ticks - cached.ReadAt >= 15_000)
        {
            cached = (ticks, FindPhotos(path));
            photoFolders[path] = cached;
        }
        if (cached.Paths.Length == 0)
            return new("Фото недоступно", "Проверь путь или формат файла");

        var index = (int)(now.Ticks / TimeSpan.FromSeconds(30).Ticks % cached.Paths.Length);
        var photo = cached.Paths[index];
        var gallery = Enumerable.Range(index, Math.Min(cached.Paths.Length, 5))
            .Select(i => cached.Paths[i % cached.Paths.Length]).ToArray();
        return new(Path.GetFileNameWithoutExtension(photo), $"{index + 1} / {cached.Paths.Length}", ImagePath: photo,
            ImagePaths: gallery);
    }

    private static string[] FindPhotos(string path)
    {
        try
        {
            if (new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network)
                return [];
            if (File.Exists(path))
                return StaticPhoto(path) != null ? [path] : [];
            return Directory.Exists(path)
                ? Directory.EnumerateFiles(path).Where(file => StaticPhoto(file) != null)
                    .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ToArray()
                : [];
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string? StaticPhoto(string? path) =>
        path != null && PhotoExtensions.Contains(Path.GetExtension(path)) ? path : null;

    private WidgetReading Scene(string? path, long ticks)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new("Нет активных обоев", string.Empty);

        var folder = Path.GetDirectoryName(path);
        var photo = StaticPhoto(path);
        var scenes = photo != null ? new[] { photo } : [];
        if (folder != null && Enum.GetValues<SceneFrame>().Any(frame => Path.GetFileName(path).StartsWith(
            ((int)frame).ToString("00", CultureInfo.InvariantCulture) + "-", StringComparison.Ordinal)))
        {
            if (!sceneFolders.TryGetValue(folder, out var cached) || ticks - cached.ReadAt >= 15_000)
            {
                string[] paths;
                try
                {
                    paths = Enum.GetValues<SceneFrame>().Select(frame => SceneCatalog.FramePath(folder, frame))
                        .OfType<string>().ToArray();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    paths = [];
                }
                cached = (ticks, paths);
                sceneFolders[folder] = cached;
            }
            if (cached.Paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                scenes = cached.Paths.Where(frame => StaticPhoto(frame) != null).ToArray();
        }
        return new(Path.GetFileNameWithoutExtension(path), Path.GetFileName(folder) ?? string.Empty,
            ImagePath: photo, ImagePaths: scenes);
    }

    private static WidgetReading YearProgress(DateTime now)
    {
        var days = DateTime.IsLeapYear(now.Year) ? 366 : 365;
        var progress = (now.DayOfYear - 1 + now.TimeOfDay.TotalDays) / days;
        return new(Percent(progress), $"{now.DayOfYear} / {days} дней · {now.Year}", progress);
    }

    private static WidgetReading WeekPlan(string content, DateTime now)
    {
        var lines = SplitLines(content);
        var days = new double[7];
        for (var index = 0; index < lines.Length; index++)
        {
            var fields = lines[index].Split('|', 2, StringSplitOptions.TrimEntries);
            if (fields.Length != 2 || fields[0].Length == 0 || fields[1].Length == 0)
                continue;
            lines[index] = fields[0] + " · " + fields[1];
            if (WeekdayIndex(fields[0]) is { } day)
                days[day] = 1;
        }
        var progress = (((int)now.DayOfWeek + 6) % 7 + now.TimeOfDay.TotalDays) / 7;
        return lines.Length == 0
            ? new("План недели пуст", "Добавь свои дела")
            : new(lines[0], lines.Length > 1 ? lines[1] : string.Empty, progress, days, lines);
    }

    private static int? WeekdayIndex(string day) => day.ToLowerInvariant().TrimEnd('.') switch
    {
        "пн" or "понедельник" or "mon" or "monday" => 0,
        "вт" or "вторник" or "tue" or "tuesday" => 1,
        "ср" or "среда" or "wed" or "wednesday" => 2,
        "чт" or "четверг" or "thu" or "thursday" => 3,
        "пт" or "пятница" or "fri" or "friday" => 4,
        "сб" or "суббота" or "sat" or "saturday" => 5,
        "вс" or "воскресенье" or "sun" or "sunday" => 6,
        _ => null
    };

    private static WidgetReading Uptime(long ticks)
    {
        var elapsed = TimeSpan.FromMilliseconds(ticks);
        var value = elapsed.TotalDays >= 1
            ? $"{elapsed.Days} д. {elapsed.Hours:00} ч."
            : Duration(elapsed.TotalSeconds);
        return new(value, "С момента запуска Windows", elapsed.TotalDays % 1);
    }

    private WidgetReading Media(long ticks)
    {
        if (mediaTask is { IsCompleted: true })
        {
            if (mediaTask.IsCompletedSuccessfully)
                media = mediaTask.Result;
            else
            {
                _ = mediaTask.Exception;
                media = new("—", "Показания плеера недоступны");
            }
            mediaTask = null;
        }
        if (!disposed && mediaTask == null && ticks - mediaAt >= 8000)
        {
            mediaAt = ticks;
            var cancellation = lifetime.Token;
            mediaTask = Task.Run(() => ReadMedia(cancellation));
        }
        return media;
    }

    private static readonly string MediaCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes("""
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        Add-Type -AssemblyName System.Runtime.WindowsRuntime
        $managerType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager,Windows.Media.Control,ContentType=WindowsRuntime]
        $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() |
            Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
                $_.GetParameters().Length -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } |
            Select-Object -First 1
        function Receive($operation, [Type] $resultType) {
            $task = $asTask.MakeGenericMethod($resultType).Invoke($null, @($operation))
            $task.GetAwaiter().GetResult()
        }
        $manager = Receive ($managerType::RequestAsync()) $managerType
        $session = $manager.GetCurrentSession()
        if ($null -eq $session) { exit }
        $propertiesType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties,Windows.Media.Control,ContentType=WindowsRuntime]
        $properties = Receive ($session.TryGetMediaPropertiesAsync()) $propertiesType
        $status = $session.GetPlaybackInfo().PlaybackStatus.ToString()
        $timeline = $session.GetTimelineProperties()
        $duration = ($timeline.EndTime - $timeline.StartTime).TotalSeconds
        $progress = $null
        if ($duration -gt 0) {
            $position = ($timeline.Position - $timeline.StartTime).TotalSeconds
            if ($status -eq 'Playing') {
                $position += [Math]::Max(0, ([DateTimeOffset]::Now - $timeline.LastUpdatedTime).TotalSeconds)
            }
            $progress = [Math]::Max(0, [Math]::Min(1, $position / $duration))
        }
        @{ Title = $properties.Title; Artist = $properties.Artist; Status = $status; Progress = $progress } |
            ConvertTo-Json -Compress
        """));

    private static async Task<WidgetReading> ReadMedia(CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " + MediaCommand,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            }
        };
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            var json = await output.ConfigureAwait(false);
            if (process.ExitCode != 0)
                return new("—", "Windows не передала данные плеера");
            if (string.IsNullOrWhiteSpace(json))
                return new("Тишина", "Нет активного плеера");
            var media = JsonSerializer.Deserialize<MediaInfo>(json.TrimStart('\uFEFF'));
            if (string.IsNullOrWhiteSpace(media?.Title))
                return new("—", "Плеер без названия трека");
            var status = media.Status == "Paused" ? "На паузе" : "Активный плеер";
            return new(media.Title, string.IsNullOrWhiteSpace(media.Artist) ? status : media.Artist, media.Progress);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException) { }
            return new("—", "Плеер не ответил");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or JsonException or InvalidOperationException)
        {
            return new("—", "Показания плеера недоступны");
        }
    }

    private sealed record MediaInfo(string? Title, string? Artist, string? Status, double? Progress);

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
