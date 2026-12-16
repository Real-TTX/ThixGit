using System.Text.RegularExpressions;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>Checks of names and addresses (BusinessException with the field of the form).</summary>
public static partial class GitService
{
    /// <summary>
    /// A folder the person typed → its full path: "~" and "~/…" mean the home folder; anything else must be a full path – a relative one
    /// would land in the working directory of the process ("/" for a Finder start, System32 for the autostart).
    /// </summary>
    internal static string FullFolderPath(string folder, string field)
    {
        var value = (folder ?? "").Trim();
        if (value == "~" || value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            value = value.Length <= 2 ? home : Path.Combine(home, value[2..]);
        }

        if (!Path.IsPathFullyQualified(value))
        {
            throw new BusinessException(T("Bitte einen vollständigen Ordnerpfad angeben.", "Please enter a full folder path."), field);
        }

        return GitParsers.NormalizePath(value);
    }

    /// <summary>A name for a new branch: valid for git (check-ref-format --branch) and not taken. Returns the trimmed name.</summary>
    public static async Task<string> ValidateNewBranchNameAsync(string root, string name, string field = "name", CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var branch = (name ?? "").Trim();
        if (branch.Length == 0)
        {
            throw new BusinessException(T("Bitte gib einen Namen für den Branch ein.", "Please enter a name for the branch."), field);
        }

        if (!await IsValidBranchNameAsync(root, branch, cancellationToken))
        {
            throw new BusinessException(F("„{0}“ ist kein gültiger Branch-Name (keine Leerzeichen, nicht ~ ^ : ? * [ \\, nicht mit / oder . anfangen oder enden, kein „..“).", "“{0}” is not a valid branch name (no spaces, not ~ ^ : ? * [ \\, not starting or ending with / or ., no “..”).", branch), field);
        }

        if (await RefExistsAsync(root, "refs/heads/" + branch, cancellationToken))
        {
            throw new BusinessException(F("Den Branch „{0}“ gibt es schon.", "The branch “{0}” already exists.", branch), field);
        }

        return branch;
    }

    /// <summary>Whether git accepts the name for a branch (git check-ref-format --branch; no "HEAD", no leading '-', no "@{").</summary>
    public static async Task<bool> IsValidBranchNameAsync(string root, string name, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith('-') || name == "HEAD" || name.Contains("@{", StringComparison.Ordinal) || name.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var result = await GitCli.RunAsync(Directory.Exists(root) ? root : null, ["check-ref-format", "--branch", name], ReadOptions with { Check = false }, cancellationToken);
        return result.Succeeded && result.Output.Trim() == name;
    }

    private static async Task<string> ValidateNewTagNameAsync(string root, string name, CancellationToken cancellationToken)
    {
        var tag = (name ?? "").Trim();
        if (tag.Length == 0)
        {
            throw new BusinessException(T("Bitte gib einen Namen für den Tag ein.", "Please enter a name for the tag."), "name");
        }

        var valid = !tag.StartsWith('-') && !tag.Any(char.IsWhiteSpace) &&
                    (await GitCli.RunAsync(root, ["check-ref-format", "refs/tags/" + tag], ReadOptions with { Check = false }, cancellationToken)).Succeeded;
        if (!valid)
        {
            throw new BusinessException(F("„{0}“ ist kein gültiger Tag-Name.", "“{0}” is not a valid tag name.", tag), "name");
        }

        if (await RefExistsAsync(root, "refs/tags/" + tag, cancellationToken))
        {
            throw new BusinessException(F("Den Tag „{0}“ gibt es schon.", "The tag “{0}” already exists.", tag), "name");
        }

        return tag;
    }

    private static async Task<string> ExistingBranchAsync(string root, string name, string field, CancellationToken cancellationToken)
    {
        var branch = (name ?? "").Trim();
        if (branch.Length == 0)
        {
            throw new BusinessException(T("Bitte wähle einen Branch.", "Please choose a branch."), field);
        }

        if (!await RefExistsAsync(root, "refs/heads/" + branch, cancellationToken))
        {
            throw new BusinessException(F("Den Branch „{0}“ gibt es nicht.", "The branch “{0}” does not exist.", branch), field);
        }

        return branch;
    }

    private static async Task<string> ValidateRemoteNameAsync(string root, string name, string field, bool mustExist, CancellationToken cancellationToken)
    {
        var remote = (name ?? "").Trim();
        if (remote.Length == 0)
        {
            throw new BusinessException(T("Bitte gib einen Namen für den Remote ein.", "Please enter a name for the remote."), field);
        }

        var remotes = await RemotesAsync(root, cancellationToken);
        var exists = remotes.Any(entry => entry.Name == remote);
        if (mustExist)
        {
            return exists ? remote : throw new BusinessException(F("Den Remote „{0}“ gibt es nicht.", "The remote “{0}” does not exist.", remote), field);
        }

        var valid = !remote.StartsWith('-') && !remote.Any(char.IsWhiteSpace) &&
                    (await GitCli.RunAsync(root, ["check-ref-format", $"refs/remotes/{remote}/x"], ReadOptions with { Check = false }, cancellationToken)).Succeeded;
        if (!valid)
        {
            throw new BusinessException(F("„{0}“ ist kein gültiger Name für einen Remote.", "“{0}” is not a valid name for a remote.", remote), field);
        }

        if (exists)
        {
            throw new BusinessException(F("Den Remote „{0}“ gibt es schon.", "The remote “{0}” already exists.", remote), field);
        }

        return remote;
    }

    /// <summary>
    /// An address git can clone from: https://, http://, ssh://, git://, file://, scp-like "user@host:path", or an existing folder. Returns the
    /// trimmed address.
    /// </summary>
    public static string ValidateRemoteUrl(string url, string field = "url")
    {
        var address = (url ?? "").Trim();
        if (address.Length == 0)
        {
            throw new BusinessException(T("Bitte gib die Adresse des Repositories ein.", "Please enter the repository's address."), field);
        }

        if (address.StartsWith('-') || address.Any(char.IsWhiteSpace) || address.Any(char.IsControl))
        {
            throw new BusinessException(F("„{0}“ ist keine gültige Git-Adresse.", "“{0}” is not a valid Git address.", GitCli.StripCredentials(address)), field);
        }

        if (UrlWithScheme().IsMatch(address) || ScpLike().IsMatch(address))
        {
            return address;
        }

        if (Path.IsPathRooted(address) && Directory.Exists(address))
        {
            return address;
        }

        throw new BusinessException(F("„{0}“ ist keine gültige Git-Adresse (https://…, ssh://…, git@server:pfad oder ein vorhandener Ordner).", "“{0}” is not a valid Git address (https://…, ssh://…, git@server:path or an existing folder).", GitCli.StripCredentials(address)), field);
    }

    [GeneratedRegex(@"^(https?|ssh|git|git\+ssh|ssh\+git|file)://[^/\s]*(/.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex UrlWithScheme();

    [GeneratedRegex(@"^[A-Za-z0-9._\-]+@[A-Za-z0-9._\-]+:[^\s]+$")]
    private static partial Regex ScpLike();
}
