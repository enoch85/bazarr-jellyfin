using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;

namespace Jellyfin.Plugin.Bazarr.E2E;

/// <summary>
/// Bazarr writes the subtitle into the media folder itself, so the plugin has nothing to stream
/// back and deliberately fails Jellyfin's own save (see AGENTS.md). Jellyfin runs the download
/// behind a 204 and only logs the failure, so what counts is Bazarr's request, the file, the
/// refresh and what Jellyfin logged.
/// </summary>
public class DownloadTests : JellyfinUiTest
{
    private const string MovieDir = "movies/Charlie Movie (2003) [imdbid-tt90000003]";

    [Fact]
    public async Task Movie_DownloadIsRequestedFromBazarr_SavedBesideTheFile_AndPickedUpByJellyfin()
    {
        var itemId = Env("JF_ITEM_DOWNLOAD");
        var folder = await FreshFolderAsync(itemId, MovieDir);

        var log = LogMark();
        await DownloadFromDialogAsync(itemId, "Charlie.Movie.2003.1080p.BluRay.x264.OK");

        await AssertDownloadedAsync(itemId, folder, "Charlie.Movie.2003.1080p.BluRay.x264.en.srt", log);
        var post = Assert.Single(Bazarr.Requests, r => r.Method == "POST");
        Assert.Equal("/api/providers/movies", post.PathAndQuery);
        Assert.Equal(FakeBazarr.ApiKey, post.ApiKey);
        using var body = JsonDocument.Parse(post.Body);
        Assert.Equal(3, body.RootElement.GetProperty("radarrid").GetInt32());
        Assert.Equal("opensubtitlescom", body.RootElement.GetProperty("provider").GetString());
        Assert.Equal("pickled-download", body.RootElement.GetProperty("subtitle").GetString());
    }

    [Theory]
    [InlineData("Hotel Show [tvdbid-8008]/Season 02", "Hotel.Reference.S02E05.WEB.OK", "Hotel Show S02E05.en.srt", 85, 8)]
    // Other shows have an S01E01 too, so only the searched episode may be refreshed.
    [InlineData("Foxtrot Show/Season 01", "Foxtrot.Show.S01E01.WEB.OK", "Foxtrot Show S01E01.en.srt", 61, 6)]
    public async Task Episode_DownloadIsRequestedFromBazarr_SavedBesideTheFile_AndPickedUpByJellyfin(
        string dir, string release, string file, int episodeId, int seriesId)
    {
        var itemId = await FindEpisodeAsync(dir);
        var folder = await FreshFolderAsync(itemId, $"shows/{dir}");

        var log = LogMark();
        await DownloadFromDialogAsync(itemId, release);

        await AssertDownloadedAsync(itemId, folder, file, log);
        var post = Assert.Single(Bazarr.Requests, r => r.Method == "POST");
        Assert.Equal("/api/providers/episodes", post.PathAndQuery);
        using var body = JsonDocument.Parse(post.Body);
        Assert.Equal(episodeId, body.RootElement.GetProperty("episodeid").GetInt32());
        Assert.Equal(seriesId, body.RootElement.GetProperty("seriesid").GetInt32());
        Assert.Equal("pickled-download", body.RootElement.GetProperty("subtitle").GetString());
    }

    [Fact]
    public async Task Episode_DownloadThroughThePluginApi_SendsTheSeriesId()
    {
        var itemId = await FindEpisodeAsync("Hotel Show [tvdbid-8008]");

        using var response = await Api.PostAsJsonAsync($"Bazarr/Download/{itemId}", new { provider = "opensubtitlescom", subtitle = "pickled-download" }, cancellationToken: TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var post = Assert.Single(Bazarr.Requests, r => r.Method == "POST");
        using var body = JsonDocument.Parse(post.Body);
        Assert.Equal(8, body.RootElement.GetProperty("seriesid").GetInt32());
    }

    [Fact]
    public async Task BazarrFailingTheDownload_SavesNothing()
    {
        var itemId = Env("JF_ITEM_DOWNLOAD");
        var folder = await FreshFolderAsync(itemId, MovieDir);

        await DownloadFromDialogAsync(itemId, "Charlie.Movie.2003.1080p.BluRay.x264.REFUSED");

        await WaitForAsync(() => Task.FromResult(Bazarr.FinishedJobs == 1), "Bazarr to finish the download job");
        Assert.Single(Bazarr.Requests, r => r.Method == "POST");
        Assert.Empty(Directory.GetFiles(folder, "*.srt"));
        Assert.Empty(await ExternalSubtitlesAsync(itemId));
    }

    [Fact]
    public async Task StatusRows_CannotBeDownloaded()
    {
        // The throttled movie is answered with a status row; its id is the one Jellyfin hands the plugin.
        var itemId = Env("JF_ITEM_THROTTLED");
        var folder = Path.Combine(Env("JF_MEDIA"), "movies/Alpha Movie (2001) [imdbid-tt90000001]");
        using var search = await GetJsonAsync($"Items/{itemId}/RemoteSearch/Subtitles/eng");
        var row = Assert.Single(search.RootElement.EnumerateArray());
        Assert.StartsWith("Search failed", row.GetProperty("Name").GetString(), StringComparison.Ordinal);

        var log = LogMark();
        using var response = await Api.PostAsync($"Items/{itemId}/RemoteSearch/Subtitles/{row.GetProperty("Id").GetString()}", null, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();

        await WaitForLogAsync(log, "This entry is a status message, not a subtitle");
        Assert.DoesNotContain(Bazarr.Requests, r => r.Method == "POST");
        Assert.Empty(Directory.GetFiles(folder, "*.srt"));
    }

    /// <summary>Removes any subtitle an earlier run left, and waits until Jellyfin has forgotten it too.</summary>
    private static async Task<string> FreshFolderAsync(string itemId, string relativeDir)
    {
        var folder = Path.Combine(Env("JF_MEDIA"), relativeDir);
        foreach (var file in Directory.GetFiles(folder, "*.srt"))
        {
            File.Delete(file);
        }

        using var refresh = await Api.PostAsync($"Items/{itemId}/Refresh?MetadataRefreshMode=Default", null);
        refresh.EnsureSuccessStatusCode();
        await WaitForAsync(async () => (await ExternalSubtitlesAsync(itemId)).Count == 0, "Jellyfin to drop the old subtitle");
        return folder;
    }

    /// <summary>Clicks the row's download button in the real dialog and waits for Jellyfin to accept it.</summary>
    private async Task DownloadFromDialogAsync(string itemId, string release)
    {
        var page = await SearchSubtitlesAsync(itemId);

        var download = page.Locator(".subtitleResults .listItem", new() { HasText = release }).Locator("button.btnDownload");
        var response = await page.RunAndWaitForResponseAsync(
            () => download.ClickAsync(),
            r => r.Url.Contains("/RemoteSearch/Subtitles/", StringComparison.Ordinal) && r.Request.Method == "POST");

        Assert.True(response.Ok);
    }

    private async Task AssertDownloadedAsync(string itemId, string folder, string expectedFile, long log)
    {
        // The plugin fails Jellyfin's save on purpose, as Bazarr saves the subtitle itself.
        await WaitForLogAsync(log, "Bazarr is downloading the subtitle");

        // The post-download refresh is what makes the file show up without a library scan.
        await WaitForAsync(async () => (await ExternalSubtitlesAsync(itemId)).Count == 1, "Jellyfin to pick up the subtitle");

        // Only Bazarr's file may exist: Jellyfin would have saved an empty one had the plugin returned a stream.
        var saved = Assert.Single(Directory.GetFiles(folder, "*.srt"));
        Assert.Equal(expectedFile, Path.GetFileName(saved));
        Assert.Contains("Hello from Bazarr", await File.ReadAllTextAsync(saved), StringComparison.Ordinal);
        Assert.Equal(saved, Assert.Single(await ExternalSubtitlesAsync(itemId)));
    }

    private static long LogMark() => new FileInfo(Env("JF_LOG")).Length;

    private static Task WaitForLogAsync(long mark, string text) => WaitForAsync(async () =>
    {
        using var stream = new FileStream(Env("JF_LOG"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(mark, SeekOrigin.Begin);
        return (await new StreamReader(stream).ReadToEndAsync()).Contains(text, StringComparison.Ordinal);
    }, $"Jellyfin to log '{text}'");

    private static async Task WaitForAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {what}");
            await Task.Delay(500);
        }
    }
}
