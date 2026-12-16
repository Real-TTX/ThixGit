using System.Net.Http.Headers;
using System.Text.Json;
using ThixGit.Core.Models;

namespace ThixGit.Core.Infrastructure.Hosting;

/// <summary>
/// GitLab's REST API v4 (&lt;base&gt;/api/v4); the token as "Authorization: Bearer". Projects are addressed by their URL-encoded path
/// ("group/sub/repo" → group%2Fsub%2Frepo); a draft merge request is a title starting with "Draft: ".
/// </summary>
internal sealed class GitLabClient(string apiBaseUrl, string? token) : HostingClient(apiBaseUrl, token)
{
    public const string DraftPrefix = "Draft: ";

    private const int PageSize = 100;
    private static string ProjectNotFound => T("Das Projekt wurde bei GitLab nicht gefunden (oder der Token darf es nicht sehen).", "The project was not found on GitLab (or the token may not see it).");

    public override async Task<HostingUser> CurrentUserAsync(CancellationToken cancellationToken)
    {
        using var document = await GetAsync("/user", T("Unter dieser Adresse antwortet kein GitLab.", "No GitLab answers at this address."), cancellationToken);
        return new HostingUser(Text(document.RootElement, "username"), Text(document.RootElement, "name"));
    }

    public override async Task<IReadOnlyList<RemoteRepository>> RepositoriesAsync(string? search, CancellationToken cancellationToken)
    {
        var filter = string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Uri.EscapeDataString(search.Trim());
        var repositories = await PagedAsync(page => $"/projects?membership=true&simple=true&order_by=last_activity_at&per_page={PageSize}&page={page}{filter}",
            PageSize, ReadRepository, T("Die Projekte konnten nicht gelesen werden.", "The projects could not be read."), cancellationToken);
        return repositories;
    }

    public override async Task<IReadOnlyList<PullRequestInfo>> PullRequestsAsync(string owner, string name, CancellationToken cancellationToken)
    {
        using var document = await GetAsync($"/projects/{ProjectId(owner, name)}/merge_requests?state=opened&per_page={PageSize}", ProjectNotFound, cancellationToken);
        return document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().Select(ReadMergeRequest).ToList() : [];
    }

    public override async Task<PullRequestInfo> CreatePullRequestAsync(string owner, string name, PullRequestInput input, CancellationToken cancellationToken)
    {
        var title = input.IsDraft && !input.Title.StartsWith(DraftPrefix, StringComparison.OrdinalIgnoreCase) ? DraftPrefix + input.Title : input.Title;
        using var document = await PostAsync($"/projects/{ProjectId(owner, name)}/merge_requests",
        [
            ("source_branch", input.SourceBranch),
            ("target_branch", input.TargetBranch),
            ("title", title),
            ("description", input.Description),
        ], ProjectNotFound, cancellationToken);
        return ReadMergeRequest(document.RootElement);
    }

    protected override void Authorize(HttpRequestMessage request, string token) =>
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static string ProjectId(string owner, string name) => Uri.EscapeDataString($"{owner}/{name}");

    private static RemoteRepository ReadRepository(JsonElement element) => new(
        Text(element, "path_with_namespace"),
        Text(element, "description"),
        Text(element, "http_url_to_repo"),
        Text(element, "ssh_url_to_repo"),
        Text(element, "web_url"),
        Text(element, "visibility") is { Length: > 0 } visibility && visibility != "public",
        Date(element, "last_activity_at"));

    private static PullRequestInfo ReadMergeRequest(JsonElement element)
    {
        var title = Text(element, "title");
        return new PullRequestInfo(
            Number(element, "iid"),
            title,
            Text(element, "author", "username"),
            Text(element, "source_branch"),
            Text(element, "target_branch"),
            Text(element, "state"),
            Flag(element, "draft") || Flag(element, "work_in_progress") || title.StartsWith(DraftPrefix, StringComparison.OrdinalIgnoreCase),
            Text(element, "web_url"),
            Date(element, "updated_at") ?? DateTimeOffset.MinValue);
    }
}
