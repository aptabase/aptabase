using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Aptabase.IntegrationTests;

// Stands in for the LemonSqueezy API, underneath the real LemonSqueezyClient. Tests put the
// status "LemonSqueezy has" for a subscription in Subscriptions.
public class FakeLemonSqueezyApi : HttpMessageHandler
{
    public ConcurrentDictionary<string, string> Subscriptions { get; } = new();
    // The subscriptions asked to be cancelled, and the status a cancel is refused with
    public ConcurrentQueue<string> Cancelled { get; } = new();
    public ConcurrentDictionary<string, HttpStatusCode> FailingCancels { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        const string prefix = "/v1/subscriptions/";
        if (!path.StartsWith(prefix))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        var id = path[prefix.Length..];
        if (!Subscriptions.TryGetValue(id, out var status))
            return Task.FromResult(Json(HttpStatusCode.NotFound, "{\"errors\":[]}"));

        if (request.Method == HttpMethod.Delete)
        {
            if (FailingCancels.TryGetValue(id, out var failure))
                return Task.FromResult(Json(failure, "{\"errors\":[]}"));

            Cancelled.Enqueue(id);
            Subscriptions[id] = status = "cancelled";
        }

        return Task.FromResult(Json(HttpStatusCode.OK,
            "{\"data\":{\"type\":\"subscriptions\",\"id\":\"" + id + "\",\"attributes\":{\"status\":\"" + status + "\",\"urls\":{\"customer_portal\":\"https://portal.lemonsqueezy.test\"}}}}"));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
