using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TimeWallpaper;

internal sealed record ReleaseUpdate(Version Version, Uri AssetUrl, long Size, string Sha256);

internal sealed class DownloadedUpdate(string path, string sha256) : IDisposable
{
    internal string Path { get; } = path;
    internal string Sha256 { get; } = sha256;
    internal bool HandedOff { get; set; }

    public void Dispose()
    {
        if (HandedOff)
            return;
        try
        {
            File.Delete(Path);
            Directory.Delete(System.IO.Path.GetDirectoryName(Path)!);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal static class GitHubReleases
{
    private const string Repository = "Flory211/WallpaperMaster";
    private const string LatestUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private const int MaximumInstallerSize = 256 * 1024 * 1024;
    private const int MaximumReleaseMetadataSize = 1024 * 1024;
    private const string StagingFileName = "TimeWallpaper-1.0.0-win-x64.msi";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = MaximumReleaseMetadataSize
    };

    internal static Version CurrentVersion { get; } = typeof(GitHubReleases).Assembly.GetName().Version!;

    internal static Task<ReleaseUpdate?> CheckAsync(CancellationToken cancellationToken = default) =>
        CheckAsync(Client, CurrentVersion, cancellationToken);

    internal static async Task<ReleaseUpdate?> CheckAsync(HttpClient client, Version currentVersion, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.UserAgent.ParseAdd("WallpaperMaster/" + CurrentVersion);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        var release = body.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            return null;

        var tag = release.GetProperty("tag_name").GetString();
        if (tag == null || !tag.StartsWith('v') || !Version.TryParse(tag.AsSpan(1), out var version)
            || version.Build < 0 || version.Revision >= 0 || tag != "v" + version)
            throw new InvalidDataException("Тег релиза должен иметь вид v2.2.0.");

        var installed = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
        if (version <= installed)
            return null;

        var expectedName = $"WallpaperMaster-{version}-win-x64.msi";
        var expectedUrl = $"https://github.com/{Repository}/releases/download/{tag}/{expectedName}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != expectedName)
                continue;

            var size = asset.GetProperty("size").GetInt64();
            var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
            if (asset.GetProperty("state").GetString() != "uploaded" || size is <= 0 or > MaximumInstallerSize
                || asset.GetProperty("browser_download_url").GetString() != expectedUrl
                || digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal)
                || !digest[7..].All(Uri.IsHexDigit))
                throw new InvalidDataException("Установщик релиза не прошёл проверку данных GitHub.");

            return new ReleaseUpdate(version, new Uri(expectedUrl), size, digest[7..].ToUpperInvariant());
        }

        throw new InvalidDataException("В релизе нет установщика WallpaperMaster для Windows x64.");
    }

    internal static Task<DownloadedUpdate> DownloadAsync(ReleaseUpdate release, CancellationToken cancellationToken = default) =>
        DownloadAsync(Client, release, cancellationToken);

    internal static async Task<DownloadedUpdate> DownloadAsync(HttpClient client, ReleaseUpdate release, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        var url = release.AssetUrl;
        for (var redirects = 0; redirects <= 3; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("WallpaperMaster/" + CurrentVersion);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var redirect = response.Headers.Location;
                if (redirect is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 }
                    || redirect.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("GitHub перенаправил загрузку на неподдерживаемый адрес.");
                url = redirect;
                continue;
            }

            response.EnsureSuccessStatusCode();
            return await StageAsync(response.Content, release, token).ConfigureAwait(false);
        }

        throw new InvalidDataException("GitHub слишком много раз перенаправил загрузку.");
    }

    private static async Task<DownloadedUpdate> StageAsync(HttpContent content, ReleaseUpdate release, CancellationToken token)
    {
        if (content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException("Размер установщика отличается от указанного в релизе.");

        var directory = Directory.CreateTempSubdirectory("WallpaperMaster-update-");
        var download = new DownloadedUpdate(Path.Combine(directory.FullName, StagingFileName), release.Sha256);
        try
        {
            await using var source = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var destination = new FileStream(download.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += count;
                if (total > release.Size)
                    throw new InvalidDataException("Размер установщика больше указанного в релизе.");
                sha.AppendData(buffer, 0, count);
                await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }

            if (total != release.Size || Convert.ToHexString(sha.GetHashAndReset()) != release.Sha256)
                throw new InvalidDataException("Проверка SHA-256 установщика не пройдена.");
            return download;
        }
        catch
        {
            download.Dispose();
            throw;
        }
    }
}
