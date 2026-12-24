using Jellyfin.Plugin.Bazarr.Services;

namespace Jellyfin.Plugin.Bazarr.Tests.Helpers;

public class MockConfigProvider : IBazarrConfigProvider
{
    public string BazarrUrl => "http://bazarr.test:6767";

    public string BazarrApiKey => "test-api-key";
}
