using System.Text.Json;
using ThixGit.Core.Models;

namespace ThixGit.Core.Infrastructure.Hosting;

/// <summary>
/// Gitea's REST API v1 (&lt;base&gt;/api/v1) – also MatGit, which speaks the same API; the token as "Authorization: token". A pull request is a
/// draft when Gitea says so or its title starts with "WIP:" / "Draft:" (older versions).
/// </summary>
internal sealed class GiteaClient(string apiBaseUrl, string? token) : HostingClient(apiBaseUrl, token)
{
    private const int PageSize = 50;
    private static string RepositoryNotFound => T("Das Repository wurde beim Hoster nicht gefunden (oder der Token darf es nicht sehen).", "The repository was not found at the hoster (or the token may not see it).");

    public override async Task<HostingUser> CurrentUserAsync(CancellationToken cancellationToken)
    {
        using var document = await GetAsync("/user", T("Unter dieser Adresse antwortet kein Gitea/MatGit.", "No Gitea/MatGit answers at this address."), cancellationToken);
        return new HostingUser(Text(document.RootElement, "login"), Text(document.RootElement, "full_name"));
    }

    public override async Task<IReadOnlyList<RemoteRepository>> RepositoriesAsync(string? search, CancellationToken cancellationToken)
    {
        var repositories = await PagedAsync(page => $"/user/repos?limit={PageSize}&page={page}", PageSize, ReadRepository,
            T("Die Repositories konnten nicht gelesen werden.", "The repositories could not be read."), cancellationToken);
        return repositories.Where(repository => Matches(repository, search)).ToList();
    }

    public override async Task<IReadOnlyList<PullRequestInfo>> PullRequestsAsync(string owner, string name, CancellationToken cancellationToken)
    {
        var pullRequests = await PagedAsync(page => $"/repos/{Segment(owner)}/{Segment(name)}/pulls?state=open&limit={PageSize}&page={page}", PageSize,
            ReadPullRequest, RepositoryNotFound, cancellationToken);
        return pullRequests;
    }

    public override async Task<PullRequestInfo> CreatePullRequestAsync(string owner, string name, PullRequestInput input, CancellationToken cancellationToken)
    {
        using var document = await PostAsync($"/repos/{Segment(owner)}/{Segment(name)}/pulls",
        [
            ("title", input.Title),
            ("body", input.Description),
            ("head", input.SourceBranch),
            ("base", input.TargetBranch),
        ], RepositoryNotFound, cancellationToken);
        return ReadPullRequest(document.RootElement);
    }

    protected override void Authorize(HttpRequestMessage request, string token) =>
        request.Headers.TryAddWithoutValidation("Authorization", "token " + token);

    private static RemoteRepository ReadRepository(JsonElement element) => new(
        Text(element, "full_name"),
        Text(element, "description"),
        Text(element, "clone_url"),
        Text(element, "ssh_url"),
        Text(element, "html_url"),
        Flag(element, "private"),
        Date(element, "updated_at"));

    private static PullRequestInfo ReadPullRequest(JsonElement element)
    {
        var title = Text(element, "title");
        var isDraft = Flag(element, "draft") ||
                      title.StartsWith("WIP:", StringComparison.OrdinalIgnoreCase) || title.StartsWith("[WIP]", StringComparison.OrdinalIgnoreCase) ||
                      title.StartsWith("Draft:", StringComparison.OrdinalIgnoreCase);
        return new PullRequestInfo(
            Number(element, "number"),
            title,
            Text(element, "user", "login"),
            Text(element, "head", "ref"),
            Text(element, "base", "ref"),
            Text(element, "state"),
            isDraft,
            Text(element, "html_url"),
            Date(element, "updated_at") ?? DateTimeOffset.MinValue);
    }
}
