using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ThixGit.Core.Models;

namespace ThixGit.Core.Infrastructure.Hosting;

/// <summary>What ThixGit asks a hoster (GitHub, GitLab, Gitea/MatGit) – one client per account and call.</summary>
internal interface IHostingClient
{
    Task<HostingUser> CurrentUserAsync(CancellationToken cancellationToken);

    /// <summary>The repositories of the user (paged up to <see cref="HostingClient.MaxPages"/>), filtered by <paramref name="search"/> (name, description).</summary>
    Task<IReadOnlyList<RemoteRepository>> RepositoriesAsync(string? search, CancellationToken cancellationToken);

    /// <summary>The open pull requests / merge requests of a repository.</summary>
    Task<IReadOnlyList<PullRequestInfo>> PullRequestsAsync(string owner, string name, CancellationToken cancellationToken);

    Task<PullRequestInfo> CreatePullRequestAsync(string owner, string name, PullRequestInput input, CancellationToken cancellationToken);
}

/// <summary>A hoster said no or could not be reached; the message is German for the person.</summary>
internal sealed class HostingException(string message, HttpStatusCode? statusCode = null) : Exception(message)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;

    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;

    public bool IsNotFound => StatusCode == HttpStatusCode.NotFound;
}

/// <summary>Creates the client of an account and knows the API address of each kind.</summary>
internal static class HostingClients
{
    public static IHostingClient Create(HostingAccount account, string? token)
    {
        var api = ApiBaseUrl(account);
        return account.Kind switch
        {
            HostingKind.GitHub => new GitHubClient(api, token),
            HostingKind.GitLab => new GitLabClient(api, token),
            _ => new GiteaClient(api, token),
        };
    }

    /// <summary>
    /// GitHub: https://api.github.com (GitHub Enterprise: &lt;base&gt;/api/v3); GitLab: &lt;base&gt;/api/v4; Gitea and MatGit: &lt;base&gt;/api/v1.
    /// </summary>
    public static string ApiBaseUrl(HostingAccount account)
    {
        var baseUrl = account.BaseUrl.TrimEnd('/');
        return account.Kind switch
        {
            HostingKind.GitHub when baseUrl.Length == 0 || IsGitHubCom(baseUrl) => "https://api.github.com",
            HostingKind.GitHub => baseUrl + "/api/v3",
            HostingKind.GitLab => (baseUrl.Length == 0 ? "https://gitlab.com" : baseUrl) + "/api/v4",
            _ => baseUrl + "/api/v1",
        };
    }

    private static bool IsGitHubCom(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The HTTP part all hosters share: the token only in the Authorization header (never in a URL, never in the log), JSON read with JsonDocument
/// and written with Utf8JsonWriter (no reflection: the app is trimmed), the timeout of <see cref="HttpClients"/>, German errors.
/// </summary>
internal abstract class HostingClient(string apiBaseUrl, string? token) : IHostingClient
{
    /// <summary>The most pages of repositories one list loads.</summary>
    public const int MaxPages = 10;

    protected string ApiBaseUrl { get; } = apiBaseUrl.TrimEnd('/');

    protected string? Token { get; } = string.IsNullOrEmpty(token) ? null : token;

    public abstract Task<HostingUser> CurrentUserAsync(CancellationToken cancellationToken);

    public abstract Task<IReadOnlyList<RemoteRepository>> RepositoriesAsync(string? search, CancellationToken cancellationToken);

    public abstract Task<IReadOnlyList<PullRequestInfo>> PullRequestsAsync(string owner, string name, CancellationToken cancellationToken);

    public abstract Task<PullRequestInfo> CreatePullRequestAsync(string owner, string name, PullRequestInput input, CancellationToken cancellationToken);

    /// <summary>Sets the token on a request (each hoster its own scheme).</summary>
    protected abstract void Authorize(HttpRequestMessage request, string token);

    protected virtual void AddHeaders(HttpRequestMessage request)
    {
    }

    protected Task<JsonDocument> GetAsync(string pathAndQuery, string notFound, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, pathAndQuery, null, notFound, cancellationToken);

    protected Task<JsonDocument> PostAsync(string path, IReadOnlyList<(string Name, object Value)> body, string notFound, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, path, WriteJson(body), notFound, cancellationToken);

    /// <summary>Loads page after page (1, 2 …) until a page is not full or <see cref="MaxPages"/> is reached.</summary>
    protected async Task<List<T>> PagedAsync<T>(Func<int, string> pathOfPage, int pageSize, Func<JsonElement, T> read, string notFound,
        CancellationToken cancellationToken)
    {
        var items = new List<T>();
        for (var page = 1; page <= MaxPages; page++)
        {
            using var document = await GetAsync(pathOfPage(page), notFound, cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new HostingException(CoreLanguage.T("Die Antwort des Hosters ist nicht lesbar.", "The hoster's answer cannot be read."));
            }

            var count = 0;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                items.Add(read(element));
                count++;
            }

            if (count < pageSize)
            {
                break;
            }
        }

        return items;
    }

    protected static bool Matches(RemoteRepository repository, string? search) =>
        string.IsNullOrWhiteSpace(search) ||
        repository.FullName.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase) ||
        repository.Description.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase);

    protected static string Segment(string value) => Uri.EscapeDataString(value);

    // ---- reading JSON ----------------------------------------------------------------------------------------------

    protected static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    protected static string Text(JsonElement element, string parent, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(parent, out var child) ? Text(child, name) : "";

    protected static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    protected static int Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : 0;

    protected static DateTimeOffset? Date(JsonElement element, string name) =>
        DateTimeOffset.TryParse(Text(element, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    // ---- plumbing --------------------------------------------------------------------------------------------------

    private async Task<JsonDocument> SendAsync(HttpMethod method, string pathAndQuery, string? json, string notFound, CancellationToken cancellationToken)
    {
        var uri = new Uri(ApiBaseUrl + pathAndQuery);
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        AddHeaders(request);
        if (Token is not null)
        {
            Authorize(request, Token);
        }

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        var watch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await HttpClients.Shared(allowInvalidCertificate: false).SendAsync(request, cancellationToken);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log.Warning($"Hosting: {method} {uri.Host}{uri.AbsolutePath} timed out");
            throw new HostingException(F("{0} antwortet nicht (Zeitüberschreitung).", "{0} does not answer (timeout).", uri.Host));
        }
        catch (HttpRequestException exception)
        {
            Log.Warning($"Hosting: {method} {uri.Host}{uri.AbsolutePath} failed ({exception.HttpRequestError})");
            throw new HostingException(F("{0} ist nicht erreichbar.", "{0} cannot be reached.", uri.Host));
        }

        using (response)
        {
            Log.Info($"Hosting: {method} {uri.Host}{uri.AbsolutePath} → {(int)response.StatusCode} ({watch.ElapsedMilliseconds} ms)");
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw Failure(response, body, notFound);
            }

            try
            {
                return JsonDocument.Parse(body.Length == 0 ? "null" : body);
            }
            catch (JsonException)
            {
                throw new HostingException(F("Die Antwort von {0} ist nicht lesbar (ist die Adresse richtig?).", "The answer of {0} cannot be read (is the address right?).", uri.Host));
            }
        }
    }

    private HostingException Failure(HttpResponseMessage response, string body, string notFound)
    {
        var status = response.StatusCode;
        if (status == HttpStatusCode.TooManyRequests || (status == HttpStatusCode.Forbidden && Header(response, "X-RateLimit-Remaining") == "0"))
        {
            return new HostingException(RateLimitMessage(response), status);
        }

        return status switch
        {
            HttpStatusCode.Unauthorized => new HostingException(Token is null ? T("Dafür braucht es einen Token.", "This needs a token.") : T("Der Token wurde abgelehnt.", "The token was refused."), status),
            HttpStatusCode.Forbidden => new HostingException(T("Der Token hat dafür keine Berechtigung.", "The token has no permission for this."), status),
            HttpStatusCode.NotFound => new HostingException(notFound, status),
            HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity =>
                new HostingException(ErrorText(body) is { Length: > 0 } text ? F("Der Hoster hat die Anfrage abgelehnt: {0}", "The hoster refused the request: {0}", text) : T("Der Hoster hat die Anfrage abgelehnt.", "The hoster refused the request."), status),
            _ => new HostingException(F("Der Hoster antwortet mit einem Fehler (HTTP {0}).", "The hoster answers with an error (HTTP {0}).", (int)status), status),
        };
    }

    private static string RateLimitMessage(HttpResponseMessage response)
    {
        DateTimeOffset? until = null;
        var reset = Header(response, "X-RateLimit-Reset") ?? Header(response, "RateLimit-Reset");
        if (long.TryParse(reset, out var seconds) && seconds > 1_000_000_000)
        {
            until = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        else if (response.Headers.RetryAfter?.Delta is { } delta)
        {
            until = AppClock.UtcNow + delta;
        }

        return until is { } time
            ? F("Das Abfragelimit des Hosters ist erreicht – bitte ab {0:HH:mm} Uhr noch einmal versuchen.", "The hoster's rate limit is reached – please try again after {0:t}.", time.ToLocalTime())
            : T("Das Abfragelimit des Hosters ist erreicht – bitte später noch einmal versuchen.", "The hoster's rate limit is reached – please try again later.");
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    /// <summary>The message in an error body: GitHub {message, errors:[{message}]}, GitLab {message: "…" | […] | {field: […]}} or {error}, Gitea {message}.</summary>
    private static string ErrorText(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return "";
            }

            var parts = new List<string>();
            if (root.TryGetProperty("message", out var message))
            {
                parts.AddRange(Strings(message));
            }

            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
            {
                parts.AddRange(errors.EnumerateArray().Select(error => error.ValueKind == JsonValueKind.String ? error.GetString() ?? "" : Text(error, "message")));
            }

            if (parts.Count == 0 && root.TryGetProperty("error", out var error))
            {
                parts.AddRange(Strings(error));
            }

            var text = string.Join(" ", parts.Where(part => part.Length > 0).Distinct());
            return text.Length > 300 ? text[..300] + " …" : text;
        }
        catch (JsonException)
        {
            return "";
        }
    }

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString() ?? ""],
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => Strings(property.Value).Select(text => $"{property.Name} {text}")),
        _ => [],
    };

    private static string WriteJson(IReadOnlyList<(string Name, object Value)> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in body)
            {
                switch (value)
                {
                    case bool flag:
                        writer.WriteBoolean(name, flag);
                        break;
                    case int number:
                        writer.WriteNumber(name, number);
                        break;
                    default:
                        writer.WriteString(name, value?.ToString() ?? "");
                        break;
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
