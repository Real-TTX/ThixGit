using System.Net;
using System.Text;

namespace ThixGit.Tests;

/// <summary>
/// A hoster in memory (GitHub, GitLab, Gitea/MatGit) for <c>HttpClients.HandlerForTests</c>: every request is kept (method, address, headers,
/// body) and answered by <see cref="Respond"/> with canned JSON. Never the network.
/// </summary>
internal sealed class FakeHoster : HttpMessageHandler
{
    public sealed record Request(HttpMethod Method, Uri Uri, string? Authorization, string? Accept, string Body);

    public List<Request> Requests { get; } = [];

    /// <summary>The answer to a request (default: 404).</summary>
    public Func<Request, HttpResponseMessage> Respond { get; set; } = _ => Json(HttpStatusCode.NotFound, """{"message":"Not Found"}""");

    public static HttpResponseMessage Json(HttpStatusCode status, string json, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    public static HttpResponseMessage Ok(string json) => Json(HttpStatusCode.OK, json);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new Request(request.Method, request.RequestUri!, request.Headers.TryGetValues("Authorization", out var authorization) ? authorization.First() : null,
            string.Join(", ", request.Headers.Accept.Select(value => value.ToString())), body);
        lock (Requests)
        {
            Requests.Add(recorded);
        }

        return Respond(recorded);
    }
}
