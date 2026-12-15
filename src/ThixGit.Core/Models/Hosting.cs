namespace ThixGit.Core.Models;

/// <summary>A repository of the account at its hoster (the clone list).</summary>
public sealed record RemoteRepository(string FullName, string Description, string CloneUrl, string SshUrl, string WebUrl, bool IsPrivate, DateTimeOffset? UpdatedAt);

/// <summary>An open pull request (GitHub, Gitea, MatGit) or merge request (GitLab: <see cref="Number"/> is its iid).</summary>
public sealed record PullRequestInfo(int Number, string Title, string Author, string SourceBranch, string TargetBranch, string State,
    bool IsDraft, string WebUrl, DateTimeOffset UpdatedAt);

/// <summary>A new pull request / merge request.</summary>
public sealed record PullRequestInput(string Title, string Description, string SourceBranch, string TargetBranch, bool IsDraft);

/// <summary>A repository at a hoster, matched from a remote address: the account of the host, the owner (GitLab: "group/sub") and the name.</summary>
public sealed record HostedRepository(HostingAccount Account, string Owner, string Name)
{
    public string FullName => $"{Owner}/{Name}";
}

/// <summary>The person a token belongs to (the answer of the hoster's user endpoint).</summary>
public sealed record HostingUser(string Login, string Name);
