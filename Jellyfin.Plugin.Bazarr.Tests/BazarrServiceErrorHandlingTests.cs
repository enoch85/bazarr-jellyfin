using System.Net;
using Jellyfin.Plugin.Bazarr.Api.Models;
using Jellyfin.Plugin.Bazarr.Tests.Helpers;

namespace Jellyfin.Plugin.Bazarr.Tests;

/// <summary>
/// What a caller gets when Bazarr is unreachable, answers with an error or sends nothing usable.
/// </summary>
public class BazarrServiceErrorHandlingTests : BazarrServiceTest
{
    /// <summary>
    /// The settings page shows this result, so the exception must not escape.
    /// </summary>
    [Fact]
    public async Task TestConnectionAsync_WhenBazarrUnreachable_ReturnsFriendlyError()
    {
        Bazarr.QueueException(new HttpRequestException("Connection refused"));

        var result = await Service.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Contains("Connection failed", result.Message);
    }

    [Fact]
    public async Task TestConnectionAsync_WhenUnexpectedError_ReturnsErrorResult()
    {
        Bazarr.QueueException(new InvalidOperationException("Something unexpected"));

        var result = await Service.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Contains("Unexpected error", result.Message);
    }

    [Fact]
    public async Task GetMoviesAsync_WhenUnauthorized_ThrowsWithStatusCode()
    {
        Bazarr.QueueResponse(HttpStatusCode.Unauthorized, "");

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Service.GetMoviesAsync(Token));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
    }

    /// <summary>
    /// Bazarr answers a throttled manual search with 500 and a JSON-encoded string body (issue #9).
    /// </summary>
    [Fact]
    public async Task SearchMovieSubtitlesAsync_WhenProvidersThrottled_ThrowsWithBazarrMessage()
    {
        Bazarr.QueueResponse(HttpStatusCode.InternalServerError, "\"All providers are throttled\"\n");

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => Service.SearchMovieSubtitlesAsync(1, "en", cancellationToken: Token));

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Contains("All providers are throttled", exception.Message);
    }

    [Theory]
    [InlineData("""{ "data": [] }""")]
    [InlineData("{ }")]
    public async Task GetMoviesAsync_WithoutMovies_ReturnsEmptyList(string json)
    {
        QueueJson(json);

        Assert.Empty(await Service.GetMoviesAsync(Token));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task DownloadMovieSubtitleAsync_ReturnsWhetherBazarrAccepted(HttpStatusCode statusCode, bool expected)
    {
        Bazarr.QueueResponse(statusCode, "");

        var result = await Service.DownloadMovieSubtitleAsync(
            new DownloadRequest { RadarrId = 1, Provider = "p", Subtitle = "s", Hi = "False", Forced = "False" },
            Token);

        Assert.Equal(expected, result);
    }
}
