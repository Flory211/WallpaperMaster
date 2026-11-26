using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using TimeWallpaper;

internal static class ReleaseUpdateTests
{
    private const string AssetUrl = "https://github.com/Flory211/WallpaperMaster/releases/download/v2.2.0/WallpaperMaster-2.2.0-win-x64.msi";
    private const string Digest = "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

    internal static async Task Run()
    {
        using var api = Respond(_ => Response(HttpStatusCode.OK, ReleaseJson()));
        var release = await GitHubReleases.CheckAsync(api, new Version(2, 1, 0));
        Check(release?.Version == new Version(2, 2, 0), "A valid newer stable release is offered.");
        Check(await GitHubReleases.CheckAsync(api, new Version(2, 2, 0)) == null, "The installed release is skipped.");

        using var changing = Respond(_ => Response(HttpStatusCode.OK, ReleaseJson(prerelease: true)));
        Check(await GitHubReleases.CheckAsync(changing, new Version(2, 1, 0)) == null, "Prereleases are skipped.");
        using var empty = Respond(_ => Response(HttpStatusCode.NotFound));
        Check(await GitHubReleases.CheckAsync(empty, new Version(2, 1, 0)) == null, "A repo without releases has no update.");

        foreach (var invalid in new[]
        {
            ReleaseJson(url: AssetUrl.Replace("Flory211/", "someone-else/")),
            ReleaseJson(url: AssetUrl.Replace("https://", "http://")),
            ReleaseJson(digest: ""),
            ReleaseJson(size: 0),
            ReleaseJson(size: int.MaxValue)
        })
        {
            using var bad = Respond(_ => Response(HttpStatusCode.OK, invalid));
            await Reject(() => GitHubReleases.CheckAsync(bad, new Version(2, 1, 0)));
        }

        using var delivery = Respond(uri => uri.Host == "github.com"
            ? Redirect("https://release-assets.githubusercontent.com/signed?sig=example")
            : Response(HttpStatusCode.OK, "abc"));
        string staged;
        using (var download = await GitHubReleases.DownloadAsync(delivery, release!))
        {
            staged = download.Path;
            Check(Path.GetFileName(staged) == "TimeWallpaper-1.0.0-win-x64.msi", "The staging name remains compatible with Windows Installer.");
            Check(File.ReadAllText(staged) == "abc", "The verified bytes are staged verbatim.");
        }
        Check(!Directory.Exists(Path.GetDirectoryName(staged)), "Discarding a staged update clears its directory.");

        using var corrupt = Respond(_ => Response(HttpStatusCode.OK, "bad"));
        await Reject(() => GitHubReleases.DownloadAsync(corrupt, release!));
        using var oversized = Respond(_ => Response(HttpStatusCode.OK, "abcd"));
        await Reject(() => GitHubReleases.DownloadAsync(oversized, release!));
        using var untrusted = Respond(uri => uri.Host == "github.com"
            ? Redirect("https://release-assets.githubusercontent.com.example.com/signed")
            : throw new Exception("An untrusted redirect was followed."));
        await Reject(() => GitHubReleases.DownloadAsync(untrusted, release!));
    }

    private static string ReleaseJson(string url = AssetUrl, string digest = Digest, int size = 3, bool prerelease = false) => $$"""
        {"tag_name":"v2.2.0","draft":false,"prerelease":{{(prerelease ? "true" : "false")}},"assets":[
          {"name":"WallpaperMaster-2.2.0-win-x64.msi","state":"uploaded","size":{{size}},"browser_download_url":"{{url}}","digest":"{{digest}}"}
        ]}
        """;

    private static async Task Reject(Func<Task> operation)
    {
        try { await operation(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid release or download was accepted.");
    }

    private static HttpClient Respond(Func<Uri, HttpResponseMessage> response) => new(new ResponseHandler(response));

    private static HttpResponseMessage Response(HttpStatusCode status, string body = "") => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8)
    };

    private static HttpResponseMessage Redirect(string url)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(url);
        return response;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private sealed class ResponseHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request.RequestUri!));
    }
}
