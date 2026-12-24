using System.Net;
using System.Text;

namespace Jellyfin.Plugin.Bazarr.Tests.Helpers;

/// <summary>
/// Records the requests and answers them with the queued responses.
/// </summary>
public class MockHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _responses = new();
    private readonly List<HttpRequestMessage> _requests = [];

    public IReadOnlyList<HttpRequestMessage> Requests => _requests;

    /// <summary>
    /// Gets or sets the delay before each response, to simulate Bazarr's slow provider searches.
    /// </summary>
    public TimeSpan ResponseDelay { get; set; }

    public void QueueResponse(HttpStatusCode statusCode, string content, string mediaType = "application/json")
        => _responses.Enqueue(() => new HttpResponseMessage(statusCode) { Content = new StringContent(content, Encoding.UTF8, mediaType) });

    public void QueueException(Exception exception)
        => _responses.Enqueue(() => throw exception);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _requests.Add(request);
        await Task.Delay(ResponseDelay, cancellationToken);

        return _responses.Dequeue()();
    }
}
