using ThixGit.Core.Infrastructure;
using ThixGit.Core.Infrastructure.Hosting;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// What ThixGit does at a hoster with an account: find the account of a remote address (<see cref="Match"/>), list the repositories of the
/// account (clone list), the open pull requests / merge requests of a repository, create one, and the web page to create one in the browser.
/// Every call to a hoster checks <see cref="AccessPolicy.EnsureNetworkAllowed"/>; the token comes from <see cref="AccountService.Token"/>.
/// </summary>
public static class HostingService
{
    public const int MaxTitleLength = 255;

    /// <summary>
    /// The hosted repository of a remote address: https://host/owner/repo(.git), ssh://git@host[:port]/owner/repo.git, git@host:owner/repo.git;
    /// GitLab subgroups (owner "group/sub"). Null when no account has the host or the address names no owner/repo.
    /// </summary>
    public static HostedRepository? Match(string remoteUrl)
    {
        if (RemoteAddress.Parse(remoteUrl) is not { } address)
        {
            return null;
        }

        var host = address.Port is { } port ? $"{address.Host}:{port}" : address.Host;
        if (AccountService.ForHost(host) is not { } account)
        {
            return null;
        }

        var segments = address.Segments.ToList();
        var basePath = BasePathOf(account);
        if (address.Scheme is "http" or "https" && basePath.Count > 0 && segments.Take(basePath.Count).SequenceEqual(basePath, StringComparer.OrdinalIgnoreCase))
        {
            segments = segments.Skip(basePath.Count).ToList(); // a hoster under a path: https://example.com/gitlab/group/repo
        }

        if (segments.Count < 2 || (account.Kind != HostingKind.GitLab && segments.Count != 2))
        {
            return null;
        }

        return new HostedRepository(account, string.Join('/', segments.Take(segments.Count - 1)), segments[^1]);
    }

    /// <summary>The repositories of the account (owned, member, organisations – newest first), filtered by <paramref name="search"/>.</summary>
    public static async Task<IReadOnlyList<RemoteRepository>> RepositoriesAsync(Guid accountId, string? search, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        var account = AccountService.Get(accountId) ?? throw new BusinessException(T("Das Konto gibt es nicht mehr.", "The account no longer exists."));
        var token = await Task.Run(() => RequireToken(account), cancellationToken);
        return await CallAsync(() => HostingClients.Create(account, token).RepositoriesAsync(search, cancellationToken));
    }

    /// <summary>The open pull requests (GitLab: merge requests) of the repository. Without a token on this computer the hoster is asked anonymously.</summary>
    public static async Task<IReadOnlyList<PullRequestInfo>> PullRequestsAsync(HostedRepository repo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        AccessPolicy.EnsureNetworkAllowed();
        var account = CurrentAccount(repo);
        var token = await Task.Run(() => AccountService.Token(account), cancellationToken);
        return await CallAsync(() => HostingClients.Create(account, token).PullRequestsAsync(repo.Owner, repo.Name, cancellationToken));
    }

    /// <summary>Creates a pull request (GitHub: draft flag; GitLab: merge request, draft as "Draft: " title; Gitea/MatGit: plain).</summary>
    public static async Task<PullRequestInfo> CreatePullRequestAsync(HostedRepository repo, PullRequestInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repo);
        AccessPolicy.EnsureNetworkAllowed();
        var valid = Validate(input);
        var account = CurrentAccount(repo);
        var token = await Task.Run(() => RequireToken(account), cancellationToken);
        var created = await CallAsync(() => HostingClients.Create(account, token).CreatePullRequestAsync(repo.Owner, repo.Name, valid, cancellationToken));
        Log.Info($"Pull request #{created.Number} created at {account.Kind} account {account.Id}");
        return created;
    }

    /// <summary>
    /// The web page to open a pull request for <paramref name="branch"/> in the browser: GitHub /compare/&lt;branch&gt;?expand=1, GitLab
    /// /-/merge_requests/new?merge_request[source_branch]=&lt;branch&gt;, Gitea/MatGit /compare/&lt;default&gt;...&lt;branch&gt; (the default branch of
    /// the repository's record; without one Gitea compares with its own default). Null without a branch.
    /// </summary>
    public static string? CompareUrl(HostedRepository repo, string branch) => CompareUrl(repo, branch, null);

    /// <summary><see cref="CompareUrl(HostedRepository, string)"/> with the target branch named (Gitea/MatGit and GitHub use it).</summary>
    public static string? CompareUrl(HostedRepository repo, string branch, string? targetBranch)
    {
        ArgumentNullException.ThrowIfNull(repo);
        if (string.IsNullOrWhiteSpace(branch))
        {
            return null;
        }

        var webBase = (repo.Account.BaseUrl.Length > 0 ? repo.Account.BaseUrl : AccountService.DefaultBaseUrl(repo.Account.Kind)).TrimEnd('/');
        if (webBase.Length == 0)
        {
            return null;
        }

        var project = $"{webBase}/{repo.Owner}/{repo.Name}";
        var source = EscapeBranch(branch.Trim());
        var target = string.IsNullOrWhiteSpace(targetBranch) ? null : EscapeBranch(targetBranch.Trim());
        switch (repo.Account.Kind)
        {
            case HostingKind.GitHub:
                return target is null ? $"{project}/compare/{source}?expand=1" : $"{project}/compare/{target}...{source}?expand=1";
            case HostingKind.GitLab:
                var url = $"{project}/-/merge_requests/new?merge_request[source_branch]={Uri.EscapeDataString(branch.Trim())}";
                return target is null ? url : $"{url}&merge_request[target_branch]={Uri.EscapeDataString(targetBranch!.Trim())}";
            default:
                target ??= DefaultBranchOf(repo) is { } known ? EscapeBranch(known) : null;
                return target is null ? $"{project}/compare/{source}" : $"{project}/compare/{target}...{source}";
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static PullRequestInput Validate(PullRequestInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var title = (input.Title ?? "").Trim();
        var source = (input.SourceBranch ?? "").Trim();
        var target = (input.TargetBranch ?? "").Trim();
        if (title.Length == 0)
        {
            throw new BusinessException(T("Bitte gib einen Titel ein.", "Please enter a title."), nameof(PullRequestInput.Title));
        }

        if (title.Length > MaxTitleLength)
        {
            throw new BusinessException(F("Der Titel ist zu lang (höchstens {0} Zeichen).", "The title is too long (at most {0} characters).", MaxTitleLength), nameof(PullRequestInput.Title));
        }

        if (source.Length == 0)
        {
            throw new BusinessException(T("Bitte wähle den Branch mit den Änderungen.", "Please choose the branch with the changes."), nameof(PullRequestInput.SourceBranch));
        }

        if (target.Length == 0)
        {
            throw new BusinessException(T("Bitte wähle den Ziel-Branch.", "Please choose the target branch."), nameof(PullRequestInput.TargetBranch));
        }

        if (source == target)
        {
            throw new BusinessException(T("Quell- und Ziel-Branch sind derselbe.", "Source and target branch are the same."), nameof(PullRequestInput.TargetBranch));
        }

        return input with { Title = title, Description = input.Description ?? "", SourceBranch = source, TargetBranch = target };
    }

    /// <summary>The account as it is now (the token is read by its id); deleted meanwhile → error.</summary>
    private static HostingAccount CurrentAccount(HostedRepository repo) =>
        AccountService.Get(repo.Account.Id) ?? throw new BusinessException(T("Das Konto gibt es nicht mehr.", "The account no longer exists."));

    private static string RequireToken(HostingAccount account) =>
        AccountService.Token(account) ?? throw new BusinessException(AccountService.IsTokenLocked(account) ? AccountService.KeyringLocked : F("Für das Konto „{0}“ ist auf diesem Computer kein Token gespeichert.", "No token is saved on this computer for the account “{0}”.", account.Name), nameof(AccountInput.Token));

    private static async Task<T> CallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (HostingException exception)
        {
            throw new BusinessException(exception.Message, exception.IsUnauthorized ? nameof(AccountInput.Token) : null);
        }
    }

    private static List<string> BasePathOf(HostingAccount account) =>
        Uri.TryCreate(account.BaseUrl, UriKind.Absolute, out var uri)
            ? uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList()
            : [];

    /// <summary>The default branch of a repository record whose origin is this hosted repository.</summary>
    private static string? DefaultBranchOf(HostedRepository repo) => RepositoryService.List()
        .Where(record => record.DefaultBranch.Length > 0)
        .FirstOrDefault(record => Match(record.RemoteUrl) is { } matched && matched.Account.Id == repo.Account.Id &&
                                  matched.Owner.Equals(repo.Owner, StringComparison.OrdinalIgnoreCase) && matched.Name.Equals(repo.Name, StringComparison.OrdinalIgnoreCase))
        ?.DefaultBranch;

    /// <summary>A branch in a URL path: every segment escaped, the slashes kept (feature/x).</summary>
    private static string EscapeBranch(string branch) => string.Join('/', branch.Split('/').Select(Uri.EscapeDataString));
}
