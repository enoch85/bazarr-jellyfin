using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.Bazarr.E2E;

/// <summary>
/// The plugin's own API asks for the same permissions as Jellyfin's subtitle dialog.
/// </summary>
public class PluginApiTests : JellyfinUiTest
{
    private string? _userId;

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();

        if (_userId is not null)
        {
            (await Api.DeleteAsync($"Users/{_userId}")).EnsureSuccessStatusCode();
        }
    }

    [Theory]
    [InlineData(true, true, HttpStatusCode.OK)]
    [InlineData(false, true, HttpStatusCode.Forbidden)]
    // Without access to the library, the item does not exist for the user.
    [InlineData(true, false, HttpStatusCode.NotFound)]
    public async Task User_NeedsTheSubtitlePermissionAndAccessToTheItem(bool subtitles, bool library, HttpStatusCode expected)
    {
        using var client = await LoginAsync(subtitles, library);
        var itemId = Env("JF_ITEM_DOWNLOAD");
        var token = TestContext.Current.CancellationToken;
        var subtitle = new { provider = "opensubtitlescom", subtitle = "pickled-unavailable" };

        Assert.Equal(expected, (await client.GetAsync($"Bazarr/Search/{itemId}", token)).StatusCode);
        Assert.Equal(expected, (await client.PostAsJsonAsync($"Bazarr/Download/{itemId}", subtitle, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("Bazarr/TestConnection", null, token)).StatusCode);
    }

    private async Task<HttpClient> LoginAsync(bool subtitles, bool library)
    {
        var credentials = new { Name = "viewer", Username = "viewer", Password = "viewer-pass", Pw = "viewer-pass" };
        var user = await PostAsync(Api, "Users/New", credentials);
        _userId = user["Id"]!.GetValue<string>();

        var policy = user["Policy"]!;
        policy["EnableSubtitleManagement"] = subtitles;
        policy["EnableAllFolders"] = library;
        (await Api.PostAsJsonAsync($"Users/{_userId}/Policy", policy)).EnsureSuccessStatusCode();

        using var login = CreateApiClient("Client=\"e2e\", Device=\"cli\", DeviceId=\"e2e-viewer\", Version=\"1.0\"");
        var session = await PostAsync(login, "Users/AuthenticateByName", credentials);
        return CreateApiClient($"Token=\"{session["AccessToken"]!.GetValue<string>()}\"");
    }

    private static async Task<JsonNode> PostAsync(HttpClient client, string url, object body)
    {
        using var response = await client.PostAsJsonAsync(url, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonNode>())!;
    }
}
