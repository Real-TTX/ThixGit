using System.Text.RegularExpressions;

namespace ThixGit.Core.Infrastructure.Hosting;

/// <summary>
/// The parts of a remote address that name a repository at a hoster: https://host[:port]/owner/repo(.git), ssh://git@host[:port]/owner/repo.git,
/// git@host:owner/repo.git (scp-like) – host in lower case, path without slashes at the ends and without ".git".
/// </summary>
public sealed partial record RemoteAddress(string Scheme, string Host, int? Port, string Path)
{
    /// <summary>The path's segments (owner …, name).</summary>
    public IReadOnlyList<string> Segments => Path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Host and path in one key for comparing two addresses of the same repository (https and ssh forms are the same key).</summary>
    public string Key => $"{Host}/{Path}".ToLowerInvariant();

    public static RemoteAddress? Parse(string? url)
    {
        var text = (url ?? "").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.IsFile || uri.Host.Length == 0)
            {
                return null;
            }

            return Create(uri.Scheme.ToLowerInvariant(), uri.Host, uri.IsDefaultPort || uri.Port < 0 ? null : uri.Port, Uri.UnescapeDataString(uri.AbsolutePath));
        }

        var scp = ScpLike().Match(text);
        return scp.Success ? Create("ssh", scp.Groups["host"].Value, null, scp.Groups["path"].Value) : null;
    }

    /// <summary>The address without a password or token (https://user:token@host/… → https://host/…); ssh user names stay ("git@").</summary>
    public static string WithoutCredentials(string url)
    {
        var text = (url ?? "").Trim();
        if (!HasCredentials(text))
        {
            return text;
        }

        var authorityStart = text.IndexOf("://", StringComparison.Ordinal) + 3;
        var authorityEnd = text.IndexOf('/', authorityStart);
        var at = text.LastIndexOf('@', authorityEnd < 0 ? text.Length - 1 : authorityEnd);
        return at < authorityStart ? text : text[..authorityStart] + text[(at + 1)..];
    }

    /// <summary>Whether an address carries a password or token (https://user:secret@… or https://token@…).</summary>
    public static bool HasCredentials(string url)
    {
        var text = (url ?? "").Trim();
        if (!text.Contains("://", StringComparison.Ordinal) || !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.UserInfo.Length == 0)
        {
            return false;
        }

        return uri.UserInfo.Contains(':') || !uri.Scheme.StartsWith("ssh", StringComparison.OrdinalIgnoreCase);
    }

    private static RemoteAddress? Create(string scheme, string host, int? port, string path)
    {
        var trimmed = path.Trim().Trim('/');
        if (trimmed.StartsWith('~'))
        {
            trimmed = trimmed[1..].TrimStart('/');
        }

        if (trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4].TrimEnd('/');
        }

        var normalizedHost = host.ToLowerInvariant();
        if (normalizedHost == "ssh.github.com")
        {
            normalizedHost = "github.com"; // GitHub's ssh over port 443
        }

        return trimmed.Length == 0 ? null : new RemoteAddress(scheme, normalizedHost, port, trimmed);
    }

    [GeneratedRegex(@"^(?:[A-Za-z0-9._\-]+@)?(?<host>[A-Za-z0-9.\-]{2,}):(?<path>[^\s\\]+)$")]
    private static partial Regex ScpLike();
}
