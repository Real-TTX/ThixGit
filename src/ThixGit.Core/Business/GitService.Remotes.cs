using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>Remotes (network – the DisableNetwork policy first), clone and init, stashes, submodules, worktrees, the identity of a repository.</summary>
public static partial class GitService
{
    // ---- network --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Fetches one remote, or all of them (remote null). RepositoryChanged only when a ref moved (the auto fetch runs every few minutes in
    /// every open repository – a fetch that brought nothing, or failed, makes no view read again). In the background (the auto fetch,
    /// <see cref="CredentialService.BeginBackground"/>) git's own maintenance after the fetch is off (gc.auto=0, maintenance.auto=false):
    /// its gc --auto would take ref locks while the person commits or rebases.
    /// </summary>
    public static async Task FetchAsync(string root, string? remote, bool prune, IProgress<GitProgress>? progress, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        var arguments = new List<string> { "fetch", "--progress" };
        if (prune)
        {
            arguments.Add("--prune");
        }

        if (string.IsNullOrWhiteSpace(remote))
        {
            arguments.Add("--all");
        }
        else
        {
            arguments.Add(await ValidateRemoteNameAsync(root, remote, "remote", mustExist: true, cancellationToken));
        }

        var refsBefore = await RefsFingerprintAsync(root, cancellationToken);
        try
        {
            await WriteAsync(root, arguments, cancellationToken, new GitRunOptions
            {
                Progress = progress,
                Config = CredentialService.IsBackground ? ["gc.auto=0", "maintenance.auto=false"] : [],
            });
        }
        finally
        {
            // also after a failure or a cancel: fetch --all may have updated some remotes before
            if (await RefsFingerprintAsync(root, CancellationToken.None) != refsBefore)
            {
                RaiseChanged(root, RepositoryChangeKind.Refs);
            }
        }
    }

    /// <summary>Every ref with its object, as one text (when git could not list them, a text that matches nothing: it counts as changed).</summary>
    private static async Task<string?> RefsFingerprintAsync(string root, CancellationToken cancellationToken)
    {
        var result = await GitCli.RunAsync(root, ["for-each-ref", "--format=%(objectname) %(refname)"], ReadOptions with { Check = false }, cancellationToken);
        return result.Succeeded ? result.Output : Guid.NewGuid().ToString();
    }

    /// <summary>
    /// Pulls the upstream of the current branch (merge, rebase or fast-forward only). Two steps: the fetch of the upstream's remote can be
    /// cancelled; the merge/rebase that follows cannot (the token no longer reaches it – a git killed while it updates the files would leave
    /// index.lock and a half-updated working tree); its progress says <see cref="GitProgress.CanCancel"/> = false. Conflicts are a result.
    /// </summary>
    public static async Task<GitOperationResult> PullAsync(string root, PullMode mode, IProgress<GitProgress>? progress, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        var branch = await CurrentBranchAsync(root, cancellationToken)
                     ?? throw new BusinessException(T("Ohne ausgecheckten Branch (losgelöster HEAD) gibt es nichts zu pullen.", "Without a checked-out branch (detached HEAD) there is nothing to pull."));
        var upstream = await GitCli.RunAsync(root, ["rev-parse", "--abbrev-ref", branch + "@{upstream}"], ReadOptions with { Check = false }, cancellationToken);
        if (!upstream.Succeeded)
        {
            throw new BusinessException(F("Der Branch „{0}“ hat keinen Upstream. Lege ihn beim Push fest.", "The branch “{0}” has no upstream. Set it when you push.", branch));
        }

        await EnsureNoOperationAsync(root, cancellationToken);
        try
        {
            var remote = await ConfigAsync(root, $"branch.{branch}.remote", cancellationToken);
            if (remote is { Length: > 0 } && remote != ".")
            {
                await WriteAsync(root, ["fetch", "--progress", remote], cancellationToken, new GitRunOptions { Progress = progress });
            }

            // merge/rebase without an argument take the upstream (merge.defaultToUpstream; rebase with its fork point, like pull --rebase)
            string[] integrate = mode switch
            {
                PullMode.Rebase => ["rebase"],
                PullMode.FastForwardOnly => ["merge", "--progress", "--ff-only", "--no-edit"],
                _ => ["merge", "--progress", "--no-edit"],
            };
            var fixedProgress = progress is null ? null : new FixedProgress(progress);
            fixedProgress?.Report(new GitProgress("", null, mode == PullMode.Rebase ? F("Rebase auf {0} …", "Rebasing onto {0} …", upstream.Output.Trim()) : F("{0} wird zusammengeführt …", "Merging {0} …", upstream.Output.Trim())));
            return await RunOperationAsync(root, integrate, new GitRunOptions { Config = Diff3, Progress = fixedProgress }, CancellationToken.None);
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    /// <summary>Passes git's progress on as not cancellable (<see cref="GitProgress.CanCancel"/> = false).</summary>
    private sealed class FixedProgress(IProgress<GitProgress> inner) : IProgress<GitProgress>
    {
        public void Report(GitProgress value) => inner.Report(value with { CanCancel = false });
    }

    /// <summary>Pushes a local branch. Force only "with lease", never when DisableForcePush is set or the target branch is protected.</summary>
    public static async Task PushAsync(string root, PushRequest request, IProgress<GitProgress>? progress, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(request);
        var remote = await ValidateRemoteNameAsync(root, request.Remote, "remote", mustExist: true, cancellationToken);
        var branch = await ExistingBranchAsync(root, request.Branch, "branch", cancellationToken);
        var target = string.IsNullOrWhiteSpace(request.RemoteBranch) ? branch : request.RemoteBranch.Trim();
        if (request.ForceWithLease)
        {
            AccessPolicy.EnsureForcePushAllowed(target);
        }

        if (!await IsValidBranchNameAsync(root, target, cancellationToken))
        {
            throw new BusinessException(F("„{0}“ ist kein gültiger Branch-Name.", "“{0}” is not a valid branch name.", target), "remoteBranch");
        }

        var arguments = new List<string> { "push", "--progress" };
        if (request.SetUpstream)
        {
            arguments.Add("--set-upstream");
        }

        if (request.ForceWithLease)
        {
            // the lease alone compares with the remote-tracking branch, which the auto fetch moves in the background; --force-if-includes
            // also wants that tip in the local branch's reflog – commits fetched but never integrated here are not overwritten
            arguments.Add($"--force-with-lease=refs/heads/{target}");
            arguments.Add("--force-if-includes");
        }

        if (request.Tags)
        {
            arguments.Add("--tags");
        }

        arguments.AddRange([remote, $"refs/heads/{branch}:refs/heads/{target}"]);
        try
        {
            await WriteAsync(root, arguments, cancellationToken, new GitRunOptions { Progress = progress });
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.Refs);
        }
    }

    public static async Task PushTagAsync(string root, string remote, string tag, IProgress<GitProgress>? progress, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        var remoteName = await ValidateRemoteNameAsync(root, remote, "remote", mustExist: true, cancellationToken);
        if (string.IsNullOrWhiteSpace(tag) || !await RefExistsAsync(root, "refs/tags/" + tag.Trim(), cancellationToken))
        {
            throw new BusinessException(F("Den Tag „{0}“ gibt es nicht.", "The tag “{0}” does not exist.", tag), "tag");
        }

        await WriteAsync(root, ["push", "--progress", remoteName, "refs/tags/" + tag.Trim()], cancellationToken, new GitRunOptions { Progress = progress });
        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    public static async Task DeleteRemoteTagAsync(string root, string remote, string tag, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        var remoteName = await ValidateRemoteNameAsync(root, remote, "remote", mustExist: true, cancellationToken);
        if (string.IsNullOrWhiteSpace(tag))
        {
            throw new BusinessException(T("Bitte wähle einen Tag.", "Please choose a tag."), "tag");
        }

        await WriteAsync(root, ["push", remoteName, "--delete", "refs/tags/" + tag.Trim()], cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    /// <summary>Deletes a branch on a remote (not a protected one).</summary>
    public static async Task DeleteRemoteBranchAsync(string root, string remote, string branch, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        var remoteName = await ValidateRemoteNameAsync(root, remote, "remote", mustExist: true, cancellationToken);
        var name = (branch ?? "").Trim();
        if (name.StartsWith(remoteName + "/", StringComparison.Ordinal))
        {
            name = name[(remoteName.Length + 1)..];
        }

        if (name.Length == 0)
        {
            throw new BusinessException(T("Bitte wähle einen Branch.", "Please choose a branch."), "branch");
        }

        AccessPolicy.EnsureBranchChangeAllowed(name);
        await WriteAsync(root, ["push", remoteName, "--delete", "refs/heads/" + name], cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    public static async Task AddRemoteAsync(string root, string name, string url, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        var remote = await ValidateRemoteNameAsync(root, name, "name", mustExist: false, cancellationToken);
        var address = ValidateRemoteUrl(url);
        await WriteAsync(root, ["remote", "add", remote, address], cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.Remotes);
    }

    public static async Task EditRemoteAsync(string root, string name, string newName, string url, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        var remote = await ValidateRemoteNameAsync(root, name, "name", mustExist: true, cancellationToken);
        var address = ValidateRemoteUrl(url);
        var renamed = string.IsNullOrWhiteSpace(newName) ? remote : newName.Trim();
        if (renamed != remote)
        {
            renamed = await ValidateRemoteNameAsync(root, renamed, "newName", mustExist: false, cancellationToken);
            await WriteAsync(root, ["remote", "rename", remote, renamed], cancellationToken);
        }

        await WriteAsync(root, ["remote", "set-url", renamed, address], cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.All);
    }

    public static async Task RemoveRemoteAsync(string root, string name, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        var remote = await ValidateRemoteNameAsync(root, name, "name", mustExist: true, cancellationToken);
        await WriteAsync(root, ["remote", "remove", remote], cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.All);
    }

    /// <summary>Clones into a new or empty folder; returns the root. A failed or cancelled clone leaves no half folder behind.</summary>
    public static async Task<string> CloneAsync(string url, string targetFolder, IProgress<GitProgress>? progress, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        var address = ValidateRemoteUrl(url);
        if (string.IsNullOrWhiteSpace(targetFolder))
        {
            throw new BusinessException(T("Bitte wähle einen Zielordner.", "Please choose a target folder."), "targetFolder");
        }

        var target = FullFolderPath(targetFolder, "targetFolder");
        var existed = Directory.Exists(target);
        if (existed && Directory.EnumerateFileSystemEntries(target).Any())
        {
            throw new BusinessException(T("Der Zielordner ist nicht leer.", "The target folder is not empty."), "targetFolder");
        }

        if (File.Exists(target))
        {
            throw new BusinessException(T("Am Zielort liegt schon eine Datei.", "There already is a file at the target."), "targetFolder");
        }

        var parent = Path.GetDirectoryName(target) ?? target;
        Directory.CreateDirectory(parent);
        var succeeded = false;
        try
        {
            await GitCli.RunAsync(parent, ["clone", "--progress", "--", address, target], new GitRunOptions { Progress = progress }, cancellationToken);
            succeeded = true;
            return target;
        }
        finally
        {
            if (!succeeded)
            {
                RemoveFailedClone(target, existed);
            }
        }
    }

    private static void RemoveFailedClone(string target, bool keepFolder)
    {
        try
        {
            if (!Directory.Exists(target))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            if (keepFolder)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(target))
                {
                    if (Directory.Exists(entry))
                    {
                        Directory.Delete(entry, recursive: true);
                    }
                    else
                    {
                        File.Delete(entry);
                    }
                }

                return;
            }

            Directory.Delete(target, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"A failed clone left files in {target}: {exception.Message}");
        }
    }

    /// <summary>Makes a new repository (the folder is created when missing); returns its root.</summary>
    public static async Task<string> InitAsync(string folder, string initialBranch = "main", CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new BusinessException(T("Bitte wähle einen Ordner.", "Please choose a folder."), "folder");
        }

        var target = FullFolderPath(folder, "folder");
        if (File.Exists(target))
        {
            throw new BusinessException(T("Am Zielort liegt schon eine Datei.", "There already is a file at the target."), "folder");
        }

        var branch = string.IsNullOrWhiteSpace(initialBranch) ? "main" : initialBranch.Trim();
        Directory.CreateDirectory(target);
        if (!await IsValidBranchNameAsync(target, branch, cancellationToken))
        {
            throw new BusinessException(F("„{0}“ ist kein gültiger Branch-Name.", "“{0}” is not a valid branch name.", branch), "initialBranch");
        }

        await GitCli.RunAsync(target, ["init", "-b", branch], new GitRunOptions(), cancellationToken);
        return target;
    }

    // ---- stashes --------------------------------------------------------------------------------------------------

    public static async Task StashAsync(string root, string? message, bool includeUntracked, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var status = await StatusAsync(root, cancellationToken);
        var hasChanges = status.Staged.Count > 0 || status.Unstaged.Any(change => includeUntracked || change.Kind != FileChangeKind.Untracked);
        if (!hasChanges)
        {
            throw new BusinessException(status.Unstaged.Count > 0
                ? T("Es gibt nur nicht versionierte Dateien: Nimm sie mit in den Stash, um sie zu stashen.", "There are only untracked files: include them in the stash to stash them.")
                : T("Es gibt keine Änderungen zum Stashen.", "There are no changes to stash."));
        }

        if (status.Conflicted.Count > 0)
        {
            throw new BusinessException(T("Es gibt ungelöste Konflikte: So kann nicht gestasht werden.", "There are unresolved conflicts: stashing is not possible like this."));
        }

        var arguments = new List<string> { "stash", "push" };
        if (includeUntracked)
        {
            arguments.Add("--include-untracked");
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            arguments.AddRange(["-m", message.Trim()]);
        }

        var before = await StashTopAsync(root, cancellationToken);
        await WriteAsync(root, arguments, cancellationToken);
        var after = await StashTopAsync(root, cancellationToken);
        if (after is null || after == before)
        {
            // git saved nothing ("No local changes to save", e.g. only a dirty submodule): no undo entry that would pop an older stash
            RaiseChanged(root, RepositoryChangeKind.All);
            throw new BusinessException(T("Es gibt keine Änderungen zum Stashen.", "There are no changes to stash."));
        }

        UndoService.Record(root, new UndoAction(UndoKind.Stash, string.IsNullOrWhiteSpace(message) ? "Stash" : F("Stash „{0}“", "Stash “{0}”", message.Trim()), status.HeadSha, status.HeadSha,
            status.Branch, "stash@{0}", after));
        RaiseChanged(root, RepositoryChangeKind.All);
    }

    private static async Task<string?> StashTopAsync(string root, CancellationToken cancellationToken)
    {
        var stash = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", "refs/stash"], ReadOptions with { Check = false }, cancellationToken);
        return stash.Succeeded ? stash.Output.Trim() : null;
    }

    /// <summary>Applies (or pops) a stash; conflicts are a result (a popped stash with conflicts stays in the list, as git keeps it).</summary>
    public static Task<GitOperationResult> StashApplyAsync(string root, int index, bool pop, CancellationToken cancellationToken = default) =>
        StashApplyAsync(root, index, null, pop, cancellationToken);

    /// <summary>
    /// Applies (or pops) the stash the list showed: refused when stash@{n} is no longer that stash (a stash was pushed or dropped meanwhile –
    /// with the index alone a stale list would pop another one).
    /// </summary>
    public static Task<GitOperationResult> StashApplyAsync(string root, StashInfo stash, bool pop, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stash);
        return StashApplyAsync(root, stash.Index, stash.Sha, pop, cancellationToken);
    }

    private static async Task<GitOperationResult> StashApplyAsync(string root, int index, string? expectedSha, bool pop, CancellationToken cancellationToken)
    {
        EnsureRoot(root);
        await EnsureStashAsync(root, index, expectedSha, cancellationToken);
        try
        {
            return await RunOperationAsync(root, ["stash", pop ? "pop" : "apply", $"stash@{{{index}}}"], new GitRunOptions { Config = Diff3 }, cancellationToken);
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    public static Task StashDropAsync(string root, int index, CancellationToken cancellationToken = default) =>
        StashDropAsync(root, index, null, cancellationToken);

    /// <summary>Drops the stash the list showed: refused when stash@{n} is no longer that stash (a dropped stash comes back only with git fsck).</summary>
    public static Task StashDropAsync(string root, StashInfo stash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stash);
        return StashDropAsync(root, stash.Index, stash.Sha, cancellationToken);
    }

    private static async Task StashDropAsync(string root, int index, string? expectedSha, CancellationToken cancellationToken)
    {
        EnsureRoot(root);
        await EnsureStashAsync(root, index, expectedSha, cancellationToken);
        await WriteAsync(root, ["stash", "drop", "-q", $"stash@{{{index}}}"], cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.Stashes);
    }

    private static async Task EnsureStashAsync(string root, int index, string? expectedSha, CancellationToken cancellationToken)
    {
        var stash = index < 0 ? null : (await StashesAsync(root, cancellationToken)).FirstOrDefault(entry => entry.Index == index);
        if (stash is null)
        {
            throw new BusinessException(T("Diesen Stash gibt es nicht (mehr).", "This stash does not exist (any more)."), "index");
        }

        if (expectedSha is not null && !string.Equals(stash.Sha, expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(F("Die Liste der Stashes hat sich inzwischen geändert: stash@{{{0}}} ist ein anderer Stash. Lade die Ansicht neu.", "The list of stashes has changed in the meantime: stash@{{{0}}} is a different stash. Reload the view.", index), "index");
        }
    }

    // ---- submodules, worktrees, identity -----------------------------------------------------------------------------

    public static async Task UpdateSubmodulesAsync(string root, IProgress<GitProgress>? progress, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureNetworkAllowed();
        EnsureRoot(root);
        try
        {
            await WriteAsync(root, ["submodule", "update", "--init", "--recursive", "--progress"], cancellationToken, new GitRunOptions { Progress = progress });
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    /// <summary>A second working folder of this repository for <paramref name="branch"/> (created first when <paramref name="createBranch"/>). Returns its path.</summary>
    public static async Task<string> AddWorktreeAsync(string root, string folder, string branch, bool createBranch, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new BusinessException(T("Bitte wähle einen Ordner.", "Please choose a folder."), "folder");
        }

        var target = FullFolderPath(folder, "folder");
        if (File.Exists(target) || (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
        {
            throw new BusinessException(T("Der Ordner ist nicht leer.", "The folder is not empty."), "folder");
        }

        if (createBranch)
        {
            var name = await ValidateNewBranchNameAsync(root, branch, "branch", cancellationToken);
            await WriteAsync(root, ["worktree", "add", "-b", name, target], cancellationToken);
        }
        else
        {
            var name = await ExistingBranchAsync(root, branch, "branch", cancellationToken);
            await WriteAsync(root, ["worktree", "add", target, name], cancellationToken);
        }

        RaiseChanged(root, RepositoryChangeKind.Refs);
        return target;
    }

    public static async Task RemoveWorktreeAsync(string root, string folder, bool force, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var worktree = (await WorktreesAsync(root, cancellationToken)).FirstOrDefault(entry => !string.IsNullOrWhiteSpace(folder) && GitParsers.SamePath(entry.Path, folder))
                       ?? throw new BusinessException(T("Diese Arbeitskopie gehört nicht zu diesem Repository.", "This worktree does not belong to this repository."), "folder");
        if (worktree.IsMain)
        {
            throw new BusinessException(T("Die Haupt-Arbeitskopie kann nicht entfernt werden.", "The main worktree cannot be removed."), "folder");
        }

        var arguments = new List<string> { "worktree", "remove" };
        if (force)
        {
            arguments.Add("--force");
        }

        arguments.Add(worktree.Path);
        try
        {
            await WriteAsync(root, arguments, cancellationToken);
        }
        catch (GitException exception) when (exception.Details.Contains("modified or untracked files", StringComparison.OrdinalIgnoreCase) || exception.Details.Contains("is locked", StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Die Arbeitskopie hat Änderungen (oder ist gesperrt). Entferne sie erzwungen, wenn du sicher bist.", "The worktree has changes (or is locked). Force the removal if you are sure."), "folder");
        }

        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    /// <summary>
    /// Writes the identity into the repository's own config: user.name, user.email, user.signingkey, gpg.format (openpgp, ssh, x509) and
    /// commit.gpgsign=true when a key is given; an empty value removes the local setting (the global one applies again).
    /// </summary>
    public static async Task SetIdentityAsync(string root, string? name, string? email, string? signingKey, string? signingFormat, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (!string.IsNullOrWhiteSpace(email) && (!email.Contains('@') || email.Any(char.IsWhiteSpace)))
        {
            throw new BusinessException(T("Bitte gib eine gültige E-Mail-Adresse ein.", "Please enter a valid email address."), "email");
        }

        var format = signingFormat?.Trim().ToLowerInvariant();
        if (format is "none" or "")
        {
            format = null;
        }

        if (format is not null and not ("openpgp" or "ssh" or "x509"))
        {
            throw new BusinessException(T("Das Signierformat muss openpgp, ssh oder x509 sein.", "The signing format must be openpgp, ssh or x509."), "signingFormat");
        }

        var hasKey = !string.IsNullOrWhiteSpace(signingKey);
        await SetLocalConfigAsync(root, "user.name", name, cancellationToken);
        await SetLocalConfigAsync(root, "user.email", email, cancellationToken);
        await SetLocalConfigAsync(root, "user.signingkey", signingKey, cancellationToken);
        await SetLocalConfigAsync(root, "gpg.format", hasKey ? format : null, cancellationToken);
        await SetLocalConfigAsync(root, "commit.gpgsign", hasKey ? "true" : null, cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.Config);
    }

    private static async Task SetLocalConfigAsync(string root, string key, string? value, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            await WriteAsync(root, ["config", "--local", "--unset-all", key], cancellationToken, new GitRunOptions { Check = false });
            return;
        }

        await WriteAsync(root, ["config", "--local", key, value.Trim()], cancellationToken);
    }
}
