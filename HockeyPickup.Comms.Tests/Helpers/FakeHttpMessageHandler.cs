using System.Net;

namespace HockeyPickup.Comms.Tests.Helpers;

// Answers HTTP requests in-process so no test ever reaches a real service.
public class FakeHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];
    public List<string> RequestBodies { get; } = [];

    public FakeHttpMessageHandler(HttpStatusCode statusCode, string body)
        : this(_ => Task.FromResult(new HttpResponseMessage(statusCode) { Content = new StringContent(body) }))
    {
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add(request);
        }
        var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (RequestBodies)
        {
            RequestBodies.Add(body);
        }
        return await responder(request);
    }
}
