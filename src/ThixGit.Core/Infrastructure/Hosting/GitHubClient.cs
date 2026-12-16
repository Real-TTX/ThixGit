using System.Net.Http.Headers;
using System.Text.Json;
using ThixGit.Core.Models;

namespace ThixGit.Core.Infrastructure.Hosting;

/// <summary>GitHub's REST API v3 (api.github.com, GitHub Enterprise: &lt;base&gt;/api/v3); the token as "Authorization: Bearer".</summary>
internal sealed class GitHubClient(string apiBaseUrl, string? token) : HostingClient(apiBaseUrl, token)
{
    private const int PageSize = 100;
    private static string RepositoryNotFound => T("Das Repository wurde bei GitHub nicht gefunden (oder der Token darf es nicht sehen).", "The repository was not found on GitHub (or the token may not see it).");

    public override async Task<HostingUser> CurrentUserAsync(CancellationToken cancellationToken)
    {
        using var document = await GetAsync("/user", T("Unter dieser Adresse antwortet kein GitHub.", "No GitHub answers at this address."), cancellationToken);
        return new HostingUser(Text(document.RootElement, "login"), Text(document.RootElement, "name"));
    }

    public override async Task<IReadOnlyList<RemoteRepository>> RepositoriesAsync(string? search, CancellationToken cancellationToken)
    {
        var repositories = await PagedAsync(page => $"/user/repos?per_page={PageSize}&page={page}&sort=updated", PageSize, ReadRepository,
            T("Die Repositories konnten nicht gelesen werden.", "The repositories could not be read."), cancellationToken);
        return repositories.Where(repository => Matches(repository, search)).ToList();
    }

    public override async Task<IReadOnlyList<PullRequestInfo>> PullRequestsAsync(string owner, string name, CancellationToken cancellationToken)
    {
        var path = $"/repos/{Segment(owner)}/{Segment(name)}/pulls?state=open&per_page={PageSize}";
        using var document = await GetAsync(path, RepositoryNotFound, cancellationToken);
        return document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().Select(ReadPullRequest).ToList() : [];
    }

    public override async Task<PullRequestInfo> CreatePullRequestAsync(string owner, string name, PullRequestInput input, CancellationToken cancellationToken)
    {
        using var document = await PostAsync($"/repos/{Segment(owner)}/{Segment(name)}/pulls",
        [
            ("title", input.Title),
            ("body", input.Description),
            ("head", input.SourceBranch),
            ("base", input.TargetBranch),
            ("draft", input.IsDraft),
        ], RepositoryNotFound, cancellationToken);
        return ReadPullRequest(document.RootElement);
    }

    protected override void Authorize(HttpRequestMessage request, string token) =>
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    protected override void AddHeaders(HttpRequestMessage request)
    {
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
    }

    private static RemoteRepository ReadRepository(JsonElement element) => new(
        Text(element, "full_name"),
        Text(element, "description"),
        Text(element, "clone_url"),
        Text(element, "ssh_url"),
        Text(element, "html_url"),
        Flag(element, "private"),
        Date(element, "pushed_at") ?? Date(element, "updated_at"));

    private static PullRequestInfo ReadPullRequest(JsonElement element) => new(
        Number(element, "number"),
        Text(element, "title"),
        Text(element, "user", "login"),
        Text(element, "head", "ref"),
        Text(element, "base", "ref"),
        Text(element, "state"),
        Flag(element, "draft"),
        Text(element, "html_url"),
        Date(element, "updated_at") ?? DateTimeOffset.MinValue);
}
