using System.Net;
using Jellyfin.Plugin.Bazarr.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.Bazarr.Tests.Helpers;

/// <summary>
/// Gives each test a <see cref="BazarrService"/> with an empty cache and a mocked Bazarr.
/// </summary>
public abstract class BazarrServiceTest : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    protected BazarrServiceTest()
    {
        _httpClient = new HttpClient(Bazarr);
        Service = new BazarrService(_httpClient, _cache, NullLogger<BazarrService>.Instance, new MockConfigProvider());
    }

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    protected MockHttpMessageHandler Bazarr { get; } = new();

    protected BazarrService Service { get; }

    public void Dispose()
    {
        _httpClient.Dispose();
        _cache.Dispose();
        GC.SuppressFinalize(this);
    }

    protected void QueueJson(string json) => Bazarr.QueueResponse(HttpStatusCode.OK, json);
}
