using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TimeWallpaper.Core;

namespace TimeWallpaper;

internal static class SceneCatalog
{
    public const string ExclusionMarker = ".wallpapermaster-ignore";
    private static readonly EnumerationOptions Files = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Directory
    };

    private static readonly EnumerationOptions Descendants = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public static string? FramePath(string folder, SceneFrame frame)
    {
        if (!Directory.Exists(folder))
            return null;

        var prefix = Prefix(frame);
        try
        {
            return Directory.EnumerateFiles(folder, prefix + "*", Files)
                .FirstOrDefault(path => WallpaperFiles.IsSupported(path)
                    && Path.GetFileName(path).StartsWith(prefix, StringComparison.Ordinal));
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static IEnumerable<string> CompleteFolders(string root)
    {
        return Directory.EnumerateDirectories(root, "*", Descendants)
            .Where(folder => IsIncluded(root, folder) && HasAllFrames(folder));
    }

    public static bool IsIncluded(string root, string folder)
    {
        var catalog = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        for (string? current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            current != null; current = Path.GetDirectoryName(current))
        {
            if (File.Exists(Path.Combine(current, ExclusionMarker)))
                return false;
            if (string.Equals(current, catalog, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool HasAllFrames(string directory)
    {
        try
        {
            var names = Directory.EnumerateFiles(directory, "*", Files).Where(WallpaperFiles.IsSupported)
                .Select(Path.GetFileName).ToArray();
            return Enum.GetValues<SceneFrame>().All(frame =>
                names.Any(name => name!.StartsWith(Prefix(frame), StringComparison.Ordinal)));
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static string Prefix(SceneFrame frame) =>
        ((int)frame).ToString("00", System.Globalization.CultureInfo.InvariantCulture) + "-";
}
