using Jellyfin.Plugin.Bazarr.Tests.Helpers;

namespace Jellyfin.Plugin.Bazarr.Tests;

/// <summary>
/// Bazarr answers a search with every language it found, so the service has to pick the requested one.
/// </summary>
public class BazarrServiceLanguageTests : BazarrServiceTest
{
    [Fact]
    public async Task SearchSubtitles_ReturnsOnlyTheRequestedLanguage()
    {
        QueueJson("""{ "data": [{ "language": "en" }, { "language": "sv" }] }""");
        QueueJson("""{ "data": [{ "language": "en" }, { "language": "sv" }] }""");

        var movie = await Service.SearchMovieSubtitlesAsync(1, "sv", cancellationToken: Token);
        var episode = await Service.SearchEpisodeSubtitlesAsync(1, "sv", cancellationToken: Token);

        Assert.Equal("sv", Assert.Single(movie.Subtitles).Language);
        Assert.Equal("sv", Assert.Single(episode.Subtitles).Language);
    }
}
