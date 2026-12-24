using System.Net;
using Jellyfin.Plugin.Bazarr.Tests.Helpers;

namespace Jellyfin.Plugin.Bazarr.Tests;

/// <summary>
/// The answers of a login page, a proxy or a wrong URL must end in a message that names the cause.
/// </summary>
public class BazarrServiceResponseValidationTests : BazarrServiceTest
{
    private const string LoginPage =
        "<!DOCTYPE html><html><head><title>Login</title></head><body><h1>Please log in</h1><form action='/login'></form></body></html>";

    [Theory]
    [InlineData("""[{ "code2": "en" }, { "code2": "fr" }]""", 2)]
    [InlineData("""[{ "code2": "en", "enabled": true }, { "code2": "fr", "enabled": true }, { "code2": "de", "enabled": false }]""", 3)]
    public async Task TestConnectionAsync_WithLanguages_ReturnsTheirCount(string json, int count)
    {
        QueueJson(json);

        var result = await Service.TestConnectionAsync();

        Assert.True(result.Success);
        Assert.Contains("Connected successfully", result.Message);
        Assert.Contains($"{count} languages available", result.Message);
        Assert.Equal("/api/system/languages", Assert.Single(Bazarr.Requests).RequestUri?.PathAndQuery);
    }

    [Fact]
    public async Task GetMoviesAsync_WithMovies_ReturnsThem()
    {
        QueueJson("""{ "data": [{ "title": "Test Movie", "radarrId": 1 }] }""");

        Assert.Equal("Test Movie", Assert.Single(await Service.GetMoviesAsync(Token)).Title);
    }

    [Fact]
    public async Task TestConnectionAsync_WithHtmlResponse_ReturnsHelpfulError()
    {
        Bazarr.QueueResponse(HttpStatusCode.OK, LoginPage, "text/html");

        var result = await Service.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Contains("HTML instead of JSON", result.Message);
        Assert.Contains("intercepting", result.Message);
    }

    [Theory]
    [InlineData("<html>Not Found</html>", "<html>Not Found</html>")]
    [InlineData(LoginPage, "<!DOCTYPE html><html><head><title>Login</title></head><body><h1>Please log in</h1><form action='/log...")]
    public async Task GetMoviesAsync_WithHtmlResponse_ThrowsWithHelpfulMessage(string html, string preview)
    {
        Bazarr.QueueResponse(HttpStatusCode.OK, html, "text/html");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Service.GetMoviesAsync(Token));

        Assert.Contains("HTML instead of JSON", exception.Message);
        Assert.Contains("Incorrect Bazarr URL", exception.Message);
        Assert.EndsWith("Response preview: " + preview, exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently, "")]
    [InlineData(HttpStatusCode.Found, "Redirecting...")]
    [InlineData(HttpStatusCode.TemporaryRedirect, "")]
    public async Task TestConnectionAsync_WithRedirect_ReturnsHelpfulError(HttpStatusCode statusCode, string body)
    {
        Bazarr.QueueResponse(statusCode, body, "text/plain");

        var result = await Service.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Contains("redirect", result.Message);
        Assert.Contains("authentication", result.Message);
        Assert.Contains("intercepting", result.Message);
    }

    [Fact]
    public async Task GetSeriesAsync_WithRedirect_ThrowsWithHelpfulMessage()
    {
        Bazarr.QueueResponse(HttpStatusCode.Found, "", "text/html");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Service.GetSeriesAsync(Token));

        Assert.Contains("redirect", exception.Message);
        Assert.Contains("intercepting", exception.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task TestConnectionAsync_WithErrorStatus_ReturnsTheStatus(HttpStatusCode statusCode)
    {
        Bazarr.QueueResponse(statusCode, statusCode.ToString(), "text/plain");

        var result = await Service.TestConnectionAsync();

        Assert.False(result.Success);
        Assert.Contains(((int)statusCode).ToString(), result.Message);
    }
}
