using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using TimeWallpaper.Core;

namespace TimeWallpaper;

internal sealed record ImageChoice(DateTime Start, string Folder, string Path);
internal sealed record DailySceneChoice(DateOnly Day, string Folder);
internal sealed record WindowSize(double Width, double Height, bool Maximized = false)
{
    public bool IsValid => double.IsFinite(Width) && double.IsFinite(Height) && Width > 0 && Height > 0;
}
internal sealed record Settings(
    List<Rule> Rules,
    bool Dark,
    Dictionary<Guid, ImageChoice> Choices,
    Dictionary<string, string> DisplayNames)
{
    public Dictionary<string, DailySceneChoice> DailyScenes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public DecorationOptions Decorations { get; init; } = new();
    public bool AutoUpdates { get; init; } = true;
    public WindowSize? MainWindowSize { get; init; }

    public static Settings Empty() => new([], false, [], new(Schedule.MonitorIds));
}

internal sealed class SettingsStore(string? directory = null)
{
    public static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TimeWallpaper");

    private string DataDirectory => directory ?? DirectoryPath;
    private string FilePath => Path.Combine(DataDirectory, "settings.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        IgnoreReadOnlyProperties = true
    };

    public Settings Current { get; private set; } = Settings.Empty();
    public string? Problem { get; private set; }
    public bool CanRecover { get; private set; }

    public void Load()
    {
        try
        {
            var data = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json);
            if (data?.Rules is null || data.Choices is null || data.DisplayNames is null
                || data.Rules.Any(rule => rule is null || rule.ValidationError() != null)
                || data.Rules.Select(rule => rule.Id).Distinct().Count() != data.Rules.Count
                || Schedule.Conflicts(data.Rules).Count != 0
                || data.Decorations is null || !Enum.IsDefined(data.Decorations.Effect)
                || data.Decorations.Widgets is not { Count: <= 30 } widgets
                || widgets.Any(widget => widget == null || !widget.IsValid)
                || widgets.Select(widget => widget.Id).Distinct().Count() != widgets.Count
                || (data.Decorations.EffectColor != null && !WidgetColors.IsHex(data.Decorations.EffectColor))
                || !(data.Decorations.EffectDensity is >= 0.25 and <= 2)
                || !(data.Decorations.EffectSpeed is >= 0.25 and <= 2)
                || data.DailyScenes is null || data.DailyScenes.Any(pair => !Path.IsPathFullyQualified(pair.Key)
                    || pair.Value is null || string.IsNullOrWhiteSpace(pair.Value.Folder)
                    || !Path.IsPathFullyQualified(pair.Value.Folder))
                || data.Choices.Values.Any(choice => choice is null
                    || string.IsNullOrWhiteSpace(choice.Folder) || string.IsNullOrWhiteSpace(choice.Path)
                    || !Path.IsPathFullyQualified(choice.Folder) || !Path.IsPathFullyQualified(choice.Path)))
                throw new JsonException();

            Current = data with
            {
                DisplayNames = new(data.DisplayNames, Schedule.MonitorIds),
                DailyScenes = new(data.DailyScenes, StringComparer.OrdinalIgnoreCase)
            };
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            var backup = Path.Combine(DataDirectory, $"settings-damaged-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
            try
            {
                File.Copy(FilePath, backup);
                CanRecover = true;
                Problem = $"Файл настроек повреждён. Копия сохранена в {backup}";
            }
            catch (Exception copyError) when (copyError is IOException or UnauthorizedAccessException)
            {
                Problem = $"Файл настроек повреждён. Исходный файл сохранён по пути {FilePath}. Не удалось сделать копию.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = $"Не удалось прочитать {FilePath}. Проверь доступ к файлу и перезапусти программу.";
        }
    }

    public void Save(Settings data, bool recover = false)
    {
        if (Problem != null && !(recover && CanRecover))
            throw new IOException(Problem);

        Directory.CreateDirectory(DataDirectory);
        var temp = FilePath + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, data, Json);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, FilePath, overwrite: true);
        Current = data;
        Problem = null;
        CanRecover = false;
    }
}

internal static class StartupRegistration
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "TimeWallpaper";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var key = value ? Registry.CurrentUser.CreateSubKey(Key) : Registry.CurrentUser.OpenSubKey(Key, writable: true);
            if (value)
                key!.SetValue(Name, Command);
            else if (string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase))
                key!.DeleteValue(Name, false);
        }
    }

    private static string Command => $"\"{Environment.ProcessPath}\" --background";
}
