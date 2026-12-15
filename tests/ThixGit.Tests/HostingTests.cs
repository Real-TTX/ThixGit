using System.Net;
using System.Text;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Infrastructure.Hosting;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The hosters against <see cref="FakeHoster"/> (canned JSON of GitHub, GitLab and Gitea/MatGit, never the network): remote addresses → account,
/// owner and name; the compare pages; repositories (paged, search), open pull/merge requests, creating one (GitHub draft flag, GitLab "Draft: ",
/// Gitea plain); the token only in the Authorization header and never in the log; German errors (401, 403, 404, rate limit, 422, 500, offline,
/// timeout, unreadable answer); the policy DisableNetwork.
/// </summary>
public sealed class HostingTests : IDisposable
{
    private const string GitHubToken = "ghp_hosting-test-token-1";
    private const string GitLabToken = "glpat-hosting-test-token-2";
    private const string GiteaToken = "gitea-hosting-test-token-3";

    private readonly TestData _data = new();
    private readonly FakeHoster _hoster = new();
    private readonly HostingAccount _github;
    private readonly HostingAccount _gitlab;
    private readonly HostingAccount _gitlabUnderPath;
    private readonly HostingAccount _gitea;
    private readonly HostingAccount _matgit;

    public HostingTests()
    {
        HttpClients.HandlerForTests = _hoster;
        _github = AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna", Token = GitHubToken });
        _gitlab = AccountService.Create(new AccountInput { Name = "GitLab", Kind = HostingKind.GitLab, Token = GitLabToken });
        _gitlabUnderPath = AccountService.Create(new AccountInput { Name = "Firma", Kind = HostingKind.GitLab, BaseUrl = "https://example.com/gitlab/" });
        _gitea = AccountService.Create(new AccountInput { Name = "Gitea", Kind = HostingKind.Gitea, BaseUrl = "git.example.com:3000", Token = GiteaToken });
        _matgit = AccountService.Create(new AccountInput { Name = "MatGit", Kind = HostingKind.MatGit, BaseUrl = "https://matgit.example.com", Token = GiteaToken });
    }

    public void Dispose()
    {
        HttpClients.HandlerForTests = null;
        _data.Dispose();
    }

    [Fact]
    public void Remote_addresses_are_matched_to_the_account_of_their_host_with_owner_and_name()
    {
        var table = new (string Url, HostingAccount? Account, string Owner, string Name)[]
        {
            ("https://github.com/Real-TTX/ThixGit.git", _github, "Real-TTX", "ThixGit"),
            ("https://github.com/Real-TTX/ThixGit", _github, "Real-TTX", "ThixGit"),
            ("https://github.com/Real-TTX/ThixGit/", _github, "Real-TTX", "ThixGit"),
            ("https://anna@github.com/Real-TTX/ThixGit.git", _github, "Real-TTX", "ThixGit"),
            ("git@github.com:Real-TTX/ThixGit.git", _github, "Real-TTX", "ThixGit"),
            ("github.com:Real-TTX/ThixGit", _github, "Real-TTX", "ThixGit"),
            ("ssh://git@github.com/Real-TTX/ThixGit.git", _github, "Real-TTX", "ThixGit"),
            ("ssh://git@ssh.github.com:443/Real-TTX/ThixGit.git", _github, "Real-TTX", "ThixGit"),
            ("HTTPS://GitHub.com/Real-TTX/ThixGit.git", _github, "Real-TTX", "ThixGit"),
            ("https://gitlab.com/group/sub/repo.git", _gitlab, "group/sub", "repo"),
            ("git@gitlab.com:group/sub/deeper/repo.git", _gitlab, "group/sub/deeper", "repo"),
            ("ssh://git@gitlab.com:2222/team/app.git", _gitlab, "team", "app"),
            ("https://example.com/gitlab/team/app.git", _gitlabUnderPath, "team", "app"),
            ("git@example.com:team/app.git", _gitlabUnderPath, "team", "app"),
            ("https://git.example.com:3000/anna/notes", _gitea, "anna", "notes"),
            ("ssh://git@git.example.com:2222/anna/notes.git", _gitea, "anna", "notes"),
            ("git@matgit.example.com:anna/thixgit.git", _matgit, "anna", "thixgit"),
            ("https://bitbucket.org/anna/notes.git", null, "", ""),
            ("https://github.com/onlyowner", null, "", ""),
            ("https://github.com/a/b/c", null, "", ""),
            ("C:/Code/repo", null, "", ""),
            (@"C:\Code\repo", null, "", ""),
            ("file:///C:/Code/repo.git", null, "", ""),
            ("/srv/git/repo.git", null, "", ""),
            ("", null, "", ""),
        };

        foreach (var (url, account, owner, name) in table)
        {
            var match = HostingService.Match(url);
            if (account is null)
            {
                Assert.True(match is null, $"{url} should not match, got {match}");
                continue;
            }

            Assert.True(match is not null, $"{url} should match {account.Name}");
            Assert.Equal((account.Id, owner, name), (match!.Account.Id, match.Owner, match.Name));
        }
    }

    [Fact]
    public void The_compare_page_opens_a_pull_request_in_the_browser()
    {
        Assert.Equal("https://github.com/Real-TTX/ThixGit/compare/feature/login?expand=1",
            HostingService.CompareUrl(new HostedRepository(_github, "Real-TTX", "ThixGit"), "feature/login"));
        Assert.Equal("https://github.com/Real-TTX/ThixGit/compare/dev...feature/login?expand=1",
            HostingService.CompareUrl(new HostedRepository(_github, "Real-TTX", "ThixGit"), "feature/login", "dev"));
        Assert.Equal("https://gitlab.com/group/sub/repo/-/merge_requests/new?merge_request[source_branch]=feature%2Flogin",
            HostingService.CompareUrl(new HostedRepository(_gitlab, "group/sub", "repo"), "feature/login"));
        Assert.Equal("https://git.example.com:3000/anna/notes/compare/feature/login",
            HostingService.CompareUrl(new HostedRepository(_gitea, "anna", "notes"), "feature/login"));
        Assert.Equal("https://git.example.com:3000/anna/notes/compare/main...feature/login",
            HostingService.CompareUrl(new HostedRepository(_gitea, "anna", "notes"), "feature/login", "main"));
        Assert.Null(HostingService.CompareUrl(new HostedRepository(_github, "Real-TTX", "ThixGit"), " "));

        // Gitea takes the default branch of the repository's record
        ThixGitStore.Save(new RepositoryRecord { Name = "notes", RemoteUrl = "git@git.example.com:anna/notes.git", DefaultBranch = "dev" });
        Assert.Equal("https://git.example.com:3000/anna/notes/compare/dev...feature/login",
            HostingService.CompareUrl(new HostedRepository(_gitea, "anna", "notes"), "feature/login"));
        Assert.Equal("https://matgit.example.com/anna/thixgit/compare/feature%20x",
            HostingService.CompareUrl(new HostedRepository(_matgit, "anna", "thixgit"), "feature x"));
    }

    [Fact]
    public async Task GitHub_lists_repositories_page_by_page_and_pull_requests_and_creates_a_draft()
    {
        _hoster.Respond = request => request.Uri.AbsolutePath switch
        {
            "/user/repos" when request.Uri.Query.Contains("page=1&") => FakeHoster.Ok(GitHubRepositories(100, 0)),
            "/user/repos" when request.Uri.Query.Contains("page=2&") => FakeHoster.Ok(GitHubRepositories(1, 100)),
            "/repos/Real-TTX/ThixGit/pulls" when request.Method == HttpMethod.Get => FakeHoster.Ok($"[{GitHubPull}]"),
            "/repos/Real-TTX/ThixGit/pulls" => FakeHoster.Json(HttpStatusCode.Created, GitHubPull),
            _ => FakeHoster.Json(HttpStatusCode.NotFound, """{"message":"Not Found"}"""),
        };

        var all = await HostingService.RepositoriesAsync(_github.Id, null);
        Assert.Equal(101, all.Count);
        Assert.Equal(2, _hoster.Requests.Count);
        Assert.All(_hoster.Requests, request => Assert.Equal("api.github.com", request.Uri.Host));
        Assert.All(_hoster.Requests, request => Assert.Equal($"Bearer {GitHubToken}", request.Authorization));
        Assert.Contains("application/vnd.github+json", _hoster.Requests[0].Accept);
        var first = all[0];
        Assert.Equal(("anna/repo-0", "Projekt 0", "https://github.com/anna/repo-0.git", "git@github.com:anna/repo-0.git", "https://github.com/anna/repo-0", true),
            (first.FullName, first.Description, first.CloneUrl, first.SshUrl, first.WebUrl, first.IsPrivate));
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero), first.UpdatedAt);

        _hoster.Requests.Clear();
        var found = await HostingService.RepositoriesAsync(_github.Id, "REPO-100");
        Assert.Equal("anna/repo-100", Assert.Single(found).FullName);

        var repo = HostingService.Match("git@github.com:Real-TTX/ThixGit.git")!;
        var pull = Assert.Single(await HostingService.PullRequestsAsync(repo));
        Assert.Equal((42, "Neue Anmeldung", "anna", "feature/login", "main", "open", true, "https://github.com/Real-TTX/ThixGit/pull/42"),
            (pull.Number, pull.Title, pull.Author, pull.SourceBranch, pull.TargetBranch, pull.State, pull.IsDraft, pull.WebUrl));
        Assert.Equal("?state=open&per_page=100", _hoster.Requests[^1].Uri.Query);

        var created = await HostingService.CreatePullRequestAsync(repo, new PullRequestInput(" Neue Anmeldung ", "Bitte prüfen", "feature/login", "main", IsDraft: true));
        Assert.Equal(42, created.Number);
        var post = _hoster.Requests[^1];
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal("""{"title":"Neue Anmeldung","body":"Bitte pr\u00FCfen","head":"feature/login","base":"main","draft":true}""", post.Body);
    }

    [Fact]
    public async Task GitHub_Enterprise_uses_its_own_api_address()
    {
        var enterprise = AccountService.Create(new AccountInput { Name = "Firma", Kind = HostingKind.GitHub, BaseUrl = "https://ghe.example.com", Token = GitHubToken });
        _hoster.Respond = _ => FakeHoster.Ok("""{"login":"anna","name":"Anna Berger"}""");
        Assert.Equal("Angemeldet als Anna Berger (anna)", await AccountService.TestAsync(enterprise.Id));
        Assert.Equal("https://ghe.example.com/api/v3/user", _hoster.Requests.Single().Uri.AbsoluteUri);
    }

    [Fact]
    public async Task GitLab_searches_projects_lists_merge_requests_of_subgroups_and_creates_a_draft_by_its_title()
    {
        _hoster.Respond = request => request.Uri.AbsolutePath switch
        {
            "/api/v4/projects" => FakeHoster.Ok("""
                [{"path_with_namespace":"group/sub/repo","description":null,"http_url_to_repo":"https://gitlab.com/group/sub/repo.git",
                  "ssh_url_to_repo":"git@gitlab.com:group/sub/repo.git","web_url":"https://gitlab.com/group/sub/repo","visibility":"private",
                  "last_activity_at":"2026-12-13T10:00:00.000Z"}]
                """),
            "/api/v4/projects/group%2Fsub%2Frepo/merge_requests" when request.Method == HttpMethod.Get => FakeHoster.Ok($"[{GitLabMergeRequest("Draft: Suche", true)}]"),
            "/api/v4/projects/group%2Fsub%2Frepo/merge_requests" => FakeHoster.Json(HttpStatusCode.Created, GitLabMergeRequest("Draft: Suche", true)),
            _ => FakeHoster.Json(HttpStatusCode.NotFound, """{"message":"404 Project Not Found"}"""),
        };

        var project = Assert.Single(await HostingService.RepositoriesAsync(_gitlab.Id, "sub repo"));
        Assert.Equal(("group/sub/repo", "", "git@gitlab.com:group/sub/repo.git", true), (project.FullName, project.Description, project.SshUrl, project.IsPrivate));
        var search = _hoster.Requests.Single();
        Assert.Equal("gitlab.com", search.Uri.Host);
        Assert.Contains("membership=true", search.Uri.Query);
        Assert.Contains("search=sub%20repo", search.Uri.Query);
        Assert.Equal($"Bearer {GitLabToken}", search.Authorization);

        var repo = HostingService.Match("https://gitlab.com/group/sub/repo.git")!;
        var mergeRequest = Assert.Single(await HostingService.PullRequestsAsync(repo));
        Assert.Equal((7, "Draft: Suche", "berta", "feature/search", "main", "opened", true, "https://gitlab.com/group/sub/repo/-/merge_requests/7"),
            (mergeRequest.Number, mergeRequest.Title, mergeRequest.Author, mergeRequest.SourceBranch, mergeRequest.TargetBranch, mergeRequest.State,
                mergeRequest.IsDraft, mergeRequest.WebUrl));
        Assert.Contains("/projects/group%2Fsub%2Frepo/merge_requests?state=opened", _hoster.Requests[^1].Uri.AbsoluteUri);

        await HostingService.CreatePullRequestAsync(repo, new PullRequestInput("Suche", "", "feature/search", "main", IsDraft: true));
        Assert.Equal("""{"source_branch":"feature/search","target_branch":"main","title":"Draft: Suche","description":""}""", _hoster.Requests[^1].Body);
        await HostingService.CreatePullRequestAsync(repo, new PullRequestInput("Suche", "", "feature/search", "main", IsDraft: false));
        Assert.Contains("\"title\":\"Suche\"", _hoster.Requests[^1].Body);
    }

    [Fact]
    public async Task Gitea_and_MatGit_page_pull_requests_send_the_token_their_way_and_create_plain_ones()
    {
        _hoster.Respond = request => request.Uri.AbsolutePath switch
        {
            "/api/v1/user" => FakeHoster.Ok("""{"login":"anna","full_name":""}"""),
            "/api/v1/user/repos" => FakeHoster.Ok("""[{"full_name":"anna/notes","description":"Notizen","clone_url":"https://git.example.com:3000/anna/notes.git","ssh_url":"ssh://git@git.example.com:2222/anna/notes.git","html_url":"https://git.example.com:3000/anna/notes","private":false,"updated_at":"2026-12-12T09:00:00+01:00"}]"""),
            "/api/v1/repos/anna/notes/pulls" when request.Method == HttpMethod.Get && request.Uri.Query.Contains("page=1") =>
                FakeHoster.Ok("[" + string.Join(",", Enumerable.Range(1, 50).Select(number => GiteaPull(number, $"Änderung {number}"))) + "]"),
            "/api/v1/repos/anna/notes/pulls" when request.Method == HttpMethod.Get => FakeHoster.Ok($"[{GiteaPull(51, "WIP: Entwurf")}]"),
            "/api/v1/repos/anna/notes/pulls" => FakeHoster.Json(HttpStatusCode.Created, GiteaPull(52, "Neu")),
            "/api/v1/repos/anna/thixgit/pulls" => FakeHoster.Ok("[]"),
            _ => FakeHoster.Json(HttpStatusCode.NotFound, """{"message":"not found"}"""),
        };

        Assert.Equal("Angemeldet als anna", await AccountService.TestAsync(_gitea.Id));
        Assert.Equal("https://git.example.com:3000/api/v1/user", _hoster.Requests[^1].Uri.AbsoluteUri);
        Assert.Equal($"token {GiteaToken}", _hoster.Requests[^1].Authorization);
        Assert.Equal("anna/notes", Assert.Single(await HostingService.RepositoriesAsync(_gitea.Id, "notiz")).FullName);
        Assert.Empty(await HostingService.RepositoriesAsync(_gitea.Id, "gibt es nicht"));

        var repo = HostingService.Match("ssh://git@git.example.com:2222/anna/notes.git")!;
        var pulls = await HostingService.PullRequestsAsync(repo);
        Assert.Equal(51, pulls.Count);
        Assert.False(pulls[0].IsDraft);
        Assert.True(pulls[^1].IsDraft);
        Assert.Equal(("anna", "feature/1", "main"), (pulls[0].Author, pulls[0].SourceBranch, pulls[0].TargetBranch));

        await HostingService.CreatePullRequestAsync(repo, new PullRequestInput("Neu", "Text", "feature/neu", "main", IsDraft: true));
        Assert.Equal("""{"title":"Neu","body":"Text","head":"feature/neu","base":"main"}""", _hoster.Requests[^1].Body);

        Assert.Empty(await HostingService.PullRequestsAsync(HostingService.Match("https://matgit.example.com/anna/thixgit.git")!));
        Assert.Equal("matgit.example.com", _hoster.Requests[^1].Uri.Host);
        Assert.Equal("/api/v1/repos/anna/thixgit/pulls", _hoster.Requests[^1].Uri.AbsolutePath);
    }

    [Fact]
    public async Task Errors_of_the_hoster_are_german_and_name_the_field()
    {
        var repo = new HostedRepository(_github, "Real-TTX", "ThixGit");
        async Task<BusinessException> Fails(HttpResponseMessage response)
        {
            _hoster.Respond = _ => response;
            return await Assert.ThrowsAsync<BusinessException>(() => HostingService.PullRequestsAsync(repo));
        }

        var unauthorized = await Fails(FakeHoster.Json(HttpStatusCode.Unauthorized, """{"message":"Bad credentials"}"""));
        Assert.Equal(("Der Token wurde abgelehnt.", "Token"), (unauthorized.Message, unauthorized.Field));
        Assert.Contains("nicht gefunden", (await Fails(FakeHoster.Json(HttpStatusCode.NotFound, """{"message":"Not Found"}"""))).Message);
        Assert.Equal("Der Token hat dafür keine Berechtigung.", (await Fails(FakeHoster.Json(HttpStatusCode.Forbidden, "{}"))).Message);
        var reset = new DateTimeOffset(2026, 12, 15, 14, 30, 0, TimeSpan.Zero);
        var limited = await Fails(FakeHoster.Json(HttpStatusCode.Forbidden, """{"message":"API rate limit exceeded"}""",
            ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString())));
        Assert.Equal($"Das Abfragelimit des Hosters ist erreicht – bitte ab {reset.ToLocalTime():HH:mm} Uhr noch einmal versuchen.", limited.Message);
        Assert.Contains("Abfragelimit", (await Fails(FakeHoster.Json(HttpStatusCode.TooManyRequests, "{}", ("Retry-After", "60")))).Message);
        Assert.Equal("Der Hoster antwortet mit einem Fehler (HTTP 500).", (await Fails(FakeHoster.Json(HttpStatusCode.InternalServerError, "oops"))).Message);
        Assert.Contains("nicht lesbar", (await Fails(FakeHoster.Ok("<html>Anmeldung</html>"))).Message);

        _hoster.Respond = _ => FakeHoster.Json(HttpStatusCode.UnprocessableEntity,
            """{"message":"Validation Failed","errors":[{"resource":"PullRequest","message":"A pull request already exists for anna:feature/login."}]}""");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => HostingService.CreatePullRequestAsync(repo, new PullRequestInput("T", "", "feature/login", "main", false)));
        Assert.Equal("Der Hoster hat die Anfrage abgelehnt: Validation Failed A pull request already exists for anna:feature/login.", refused.Message);

        _hoster.Respond = _ => throw new HttpRequestException("No such host is known.");
        Assert.Equal("api.github.com ist nicht erreichbar.", (await Assert.ThrowsAsync<BusinessException>(() => HostingService.PullRequestsAsync(repo))).Message);
        _hoster.Respond = _ => throw new TaskCanceledException("timeout");
        Assert.Equal("api.github.com antwortet nicht (Zeitüberschreitung).", (await Assert.ThrowsAsync<BusinessException>(() => HostingService.PullRequestsAsync(repo))).Message);

        // the form is checked before anything is sent
        var count = _hoster.Requests.Count;
        Assert.Equal("Title", (await Assert.ThrowsAsync<BusinessException>(() => HostingService.CreatePullRequestAsync(repo, new PullRequestInput(" ", "", "a", "b", false)))).Field);
        Assert.Equal("SourceBranch", (await Assert.ThrowsAsync<BusinessException>(() => HostingService.CreatePullRequestAsync(repo, new PullRequestInput("T", "", "", "b", false)))).Field);
        Assert.Equal("TargetBranch", (await Assert.ThrowsAsync<BusinessException>(() => HostingService.CreatePullRequestAsync(repo, new PullRequestInput("T", "", "main", "main", false)))).Field);
        Assert.Equal(count, _hoster.Requests.Count);
    }

    [Fact]
    public async Task Without_a_token_lists_are_asked_anonymously_and_writes_are_refused()
    {
        var repo = HostingService.Match("https://example.com/gitlab/team/app.git")!;
        Assert.False(AccountService.HasToken(repo.Account));
        _hoster.Respond = _ => FakeHoster.Ok("[]");
        Assert.Empty(await HostingService.PullRequestsAsync(repo));
        Assert.Null(_hoster.Requests.Single().Authorization);
        Assert.Equal("https://example.com/gitlab/api/v4/projects/team%2Fapp/merge_requests?state=opened&per_page=100", _hoster.Requests.Single().Uri.AbsoluteUri);

        var noToken = await Assert.ThrowsAsync<BusinessException>(() => HostingService.CreatePullRequestAsync(repo, new PullRequestInput("T", "", "a", "b", false)));
        Assert.Equal("Token", noToken.Field);
        Assert.Equal("Token", (await Assert.ThrowsAsync<BusinessException>(() => HostingService.RepositoriesAsync(_gitlabUnderPath.Id, null))).Field);
        Assert.Single(_hoster.Requests);
    }

    [Fact]
    public async Task The_policy_DisableNetwork_refuses_every_call_to_a_hoster()
    {
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableNetwork");
        var repo = new HostedRepository(_github, "Real-TTX", "ThixGit");
        Assert.Contains("DisableNetwork", (await Assert.ThrowsAsync<BusinessException>(() => HostingService.RepositoriesAsync(_github.Id, null))).Message);
        await Assert.ThrowsAsync<BusinessException>(() => HostingService.PullRequestsAsync(repo));
        await Assert.ThrowsAsync<BusinessException>(() => HostingService.CreatePullRequestAsync(repo, new PullRequestInput("T", "", "a", "b", false)));
        await Assert.ThrowsAsync<BusinessException>(() => AccountService.TestAsync(_github.Id));
        Assert.Empty(_hoster.Requests);
        Assert.NotNull(HostingService.CompareUrl(repo, "feature")); // only an address, nothing is sent
    }

    [Fact]
    public async Task The_token_is_only_in_the_authorization_header_never_in_an_address_or_the_log()
    {
        _hoster.Respond = request => request.Uri.AbsolutePath.EndsWith("/user", StringComparison.Ordinal)
            ? FakeHoster.Ok("""{"login":"anna","username":"anna","name":"Anna"}""")
            : FakeHoster.Json(HttpStatusCode.Unauthorized, "{}");
        await AccountService.TestAsync(_github.Id);
        await AccountService.TestAsync(_gitlab.Id);
        await AccountService.TestAsync(_gitea.Id);
        await Assert.ThrowsAsync<BusinessException>(() => HostingService.RepositoriesAsync(_github.Id, null));

        Assert.All(_hoster.Requests, request => Assert.DoesNotContain("token-", request.Uri.AbsoluteUri));
        var log = string.Concat(Directory.GetFiles(AppPaths.LogDirectory).Select(File.ReadAllText));
        Assert.Contains("api.github.com/user", log);
        Assert.DoesNotContain(GitHubToken, log);
        Assert.DoesNotContain(GitLabToken, log);
        Assert.DoesNotContain(GiteaToken, log);
        Assert.All(ThixGitStore.Load<HostingAccount>(), account => Assert.DoesNotContain("token-", ThixGitStore.ReadData(EntityKind.Account, account.Id)));
    }

    [Fact]
    public void Remote_addresses_lose_their_credentials_before_they_are_kept()
    {
        Assert.Equal("https://github.com/a/b.git", RemoteAddress.WithoutCredentials("https://anna:ghp_x@github.com/a/b.git"));
        Assert.Equal("https://github.com/a/b.git", RemoteAddress.WithoutCredentials("https://ghp_x@github.com/a/b.git"));
        Assert.Equal("ssh://git@github.com/a/b.git", RemoteAddress.WithoutCredentials("ssh://git@github.com/a/b.git"));
        Assert.Equal("git@github.com:a/b.git", RemoteAddress.WithoutCredentials("git@github.com:a/b.git"));
        Assert.True(RemoteAddress.HasCredentials("https://anna:secret@example.com/r.git"));
        Assert.False(RemoteAddress.HasCredentials("ssh://git@example.com/r.git"));
        Assert.Equal(RemoteAddress.Parse("git@github.com:Real-TTX/ThixGit.git")!.Key, RemoteAddress.Parse("https://github.com/real-ttx/thixgit")!.Key);
    }

    // ---- canned JSON -------------------------------------------------------------------------------------------------

    private static string GitHubRepositories(int count, int start) => "[" + string.Join(",", Enumerable.Range(start, count).Select(index => $$"""
        {"full_name":"anna/repo-{{index}}","description":"Projekt {{index}}","clone_url":"https://github.com/anna/repo-{{index}}.git",
         "ssh_url":"git@github.com:anna/repo-{{index}}.git","html_url":"https://github.com/anna/repo-{{index}}","private":{{(index % 2 == 0 ? "true" : "false")}},
         "pushed_at":"2026-12-14T08:00:00Z","updated_at":"2026-12-01T08:00:00Z"}
        """)) + "]";

    private const string GitHubPull = """
        {"number":42,"title":"Neue Anmeldung","user":{"login":"anna"},"head":{"ref":"feature/login"},"base":{"ref":"main"},"state":"open",
         "draft":true,"html_url":"https://github.com/Real-TTX/ThixGit/pull/42","updated_at":"2026-12-14T09:00:00Z"}
        """;

    private static string GitLabMergeRequest(string title, bool draft) => $$"""
        {"iid":7,"title":"{{title}}","author":{"username":"berta"},"source_branch":"feature/search","target_branch":"main","state":"opened",
         "draft":{{(draft ? "true" : "false")}},"web_url":"https://gitlab.com/group/sub/repo/-/merge_requests/7","updated_at":"2026-12-14T09:00:00Z"}
        """;

    private static string GiteaPull(int number, string title) => $$"""
        {"number":{{number}},"title":"{{title}}","user":{"login":"anna"},"head":{"ref":"feature/{{number}}"},"base":{"ref":"main"},"state":"open",
         "html_url":"https://git.example.com:3000/anna/notes/pulls/{{number}}","updated_at":"2026-12-14T09:00:00Z"}
        """;
}
