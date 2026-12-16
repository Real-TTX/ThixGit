using System.Text;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>Branches, tags and the history: checkout, merge, rebase (also interactive), cherry-pick, revert, continue/abort/skip, reset, conflicts.</summary>
public static partial class GitService
{
    private static readonly string[] Diff3 = ["merge.conflictStyle=diff3"];

    // ---- branches -------------------------------------------------------------------------------------------------

    public static async Task CreateBranchAsync(string root, string name, string startPoint, bool checkout, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var branch = await ValidateNewBranchNameAsync(root, name, "name", cancellationToken);
        var start = await ResolveCommitAsync(root, string.IsNullOrWhiteSpace(startPoint) ? "HEAD" : startPoint, "startPoint", cancellationToken);
        var headBefore = await HeadShaAsync(root, cancellationToken);
        var branchBefore = await CurrentBranchAsync(root, cancellationToken);
        var startName = string.IsNullOrWhiteSpace(startPoint) ? start : startPoint.Trim();
        if (checkout)
        {
            await SwitchAsync(root, ["switch", "-c", branch, startName], cancellationToken);
        }
        else
        {
            await WriteAsync(root, ["branch", branch, startName], cancellationToken);
        }

        var headAfter = await HeadShaAsync(root, cancellationToken);
        UndoService.Record(root, new UndoAction(UndoKind.CreateBranch, F("Branch „{0}“ anlegen", "Create branch “{0}”", branch), headBefore, headAfter, branchBefore, branch, start));
        RaiseChanged(root, checkout ? RepositoryChangeKind.All : RepositoryChangeKind.Refs);
    }

    /// <summary>
    /// A local branch → switch to it; a remote branch ("origin/x") → the local branch that tracks it, else a new local "x" tracking it; a tag or
    /// sha → detached HEAD. Local changes git would overwrite: BusinessException (git decides).
    /// Undo entry: BranchBefore = where HEAD was, RefName = the branch checked out now (null: detached), OtherName = a branch this checkout created.
    /// </summary>
    public static async Task CheckoutAsync(string root, string target, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (string.IsNullOrWhiteSpace(target) || target.Trim().StartsWith('-'))
        {
            throw new BusinessException(T("Bitte wähle einen Branch, Tag oder Commit.", "Please choose a branch, tag or commit."), "target");
        }

        var name = target.Trim();
        var headBefore = await HeadShaAsync(root, cancellationToken);
        var branchBefore = await CurrentBranchAsync(root, cancellationToken);
        string? checkedOut;
        string? created = null;
        if (await RefExistsAsync(root, "refs/heads/" + name, cancellationToken))
        {
            await SwitchAsync(root, ["switch", name], cancellationToken);
            checkedOut = name;
        }
        else if (await RefExistsAsync(root, "refs/remotes/" + name, cancellationToken))
        {
            (checkedOut, created) = await CheckoutRemoteBranchAsync(root, name, cancellationToken);
        }
        else
        {
            var sha = await ResolveCommitAsync(root, name, "target", cancellationToken);
            await SwitchAsync(root, ["switch", "--detach", sha], cancellationToken);
            checkedOut = null;
        }

        var headAfter = await HeadShaAsync(root, cancellationToken);
        UndoService.Record(root, new UndoAction(UndoKind.Checkout, F("Auschecken „{0}“", "Check out “{0}”", name), headBefore, headAfter, branchBefore, checkedOut, headAfter, created));
        RaiseChanged(root, RepositoryChangeKind.All);
    }

    private static async Task<(string Branch, string? Created)> CheckoutRemoteBranchAsync(string root, string remoteBranch, CancellationToken cancellationToken)
    {
        var refs = await RefsAsync(root, cancellationToken);
        var tracking = refs.FirstOrDefault(entry => entry.Kind == RefKind.LocalBranch && entry.Upstream == remoteBranch);
        if (tracking is not null)
        {
            await SwitchAsync(root, ["switch", tracking.Name], cancellationToken);
            return (tracking.Name, null);
        }

        var remotes = await RemotesAsync(root, cancellationToken);
        var remote = remotes.Select(entry => entry.Name).Where(entry => remoteBranch.StartsWith(entry + "/", StringComparison.Ordinal)).MaxBy(entry => entry.Length);
        var local = remote is null ? remoteBranch[(remoteBranch.IndexOf('/') + 1)..] : remoteBranch[(remote.Length + 1)..];
        if (refs.Any(entry => entry.Kind == RefKind.LocalBranch && entry.Name == local))
        {
            throw new BusinessException(F("Es gibt schon einen lokalen Branch „{0}“, der nicht „{1}“ folgt.", "There already is a local branch “{0}” that does not track “{1}”.", local, remoteBranch), "target");
        }

        await SwitchAsync(root, ["switch", "-c", local, "--track", remoteBranch], cancellationToken);
        return (local, local);
    }

    /// <summary>git switch …; local changes in the way become a BusinessException.</summary>
    private static async Task SwitchAsync(string root, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            await WriteAsync(root, arguments, cancellationToken);
        }
        catch (GitException exception) when (exception.Failure is GitFailure.LocalChangesWouldBeOverwritten or GitFailure.UncommittedChanges)
        {
            throw new BusinessException(exception.Message, "target");
        }
    }

    public static async Task DeleteBranchAsync(string root, string name, bool force, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var branch = await ExistingBranchAsync(root, name, "name", cancellationToken);
        AccessPolicy.EnsureBranchChangeAllowed(branch);
        if (await CurrentBranchAsync(root, cancellationToken) == branch)
        {
            throw new BusinessException(T("Der aktuelle Branch kann nicht gelöscht werden. Wechsle zuerst auf einen anderen.", "The current branch cannot be deleted. Switch to another one first."), "name");
        }

        var sha = (await GitCli.RunAsync(root, ["rev-parse", "refs/heads/" + branch], ReadOptions, cancellationToken)).Output.Trim();
        var upstream = (await RefsAsync(root, cancellationToken)).FirstOrDefault(entry => entry.Kind == RefKind.LocalBranch && entry.Name == branch)?.Upstream;
        try
        {
            await WriteAsync(root, ["branch", force ? "-D" : "-d", branch], cancellationToken);
        }
        catch (GitException exception) when (exception.Failure == GitFailure.NotFullyMerged)
        {
            throw new BusinessException(F("Der Branch „{0}“ ist nicht vollständig zusammengeführt: Seine Commits gingen verloren. Lösche ihn erzwungen, wenn du sicher bist.", "The branch “{0}” is not fully merged: its commits would be lost. Force the delete if you are sure.", branch), "name");
        }

        var head = await HeadShaAsync(root, cancellationToken);
        UndoService.Record(root, new UndoAction(UndoKind.DeleteBranch, F("Branch „{0}“ löschen", "Delete branch “{0}”", branch), head, head, await CurrentBranchAsync(root, cancellationToken), branch, sha, upstream));
        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    public static async Task RenameBranchAsync(string root, string oldName, string newName, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var old = await ExistingBranchAsync(root, oldName, "oldName", cancellationToken);
        AccessPolicy.EnsureBranchChangeAllowed(old);
        var renamed = await ValidateNewBranchNameAsync(root, newName, "newName", cancellationToken);
        await WriteAsync(root, ["branch", "-m", old, renamed], cancellationToken);
        var head = await HeadShaAsync(root, cancellationToken);
        UndoService.Record(root, new UndoAction(UndoKind.RenameBranch, F("Branch „{0}“ in „{1}“ umbenennen", "Rename branch “{0}” to “{1}”", old, renamed), head, head, await CurrentBranchAsync(root, cancellationToken), renamed, null, old));
        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    public static async Task SetUpstreamAsync(string root, string branch, string? upstream, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var local = await ExistingBranchAsync(root, branch, "branch", cancellationToken);
        if (string.IsNullOrWhiteSpace(upstream))
        {
            await WriteAsync(root, ["branch", "--unset-upstream", local], cancellationToken, new GitRunOptions { Check = false });
        }
        else
        {
            var target = upstream.Trim();
            if (!await RefExistsAsync(root, "refs/remotes/" + target, cancellationToken) && !await RefExistsAsync(root, "refs/heads/" + target, cancellationToken))
            {
                throw new BusinessException(F("Den Branch „{0}“ gibt es nicht.", "The branch “{0}” does not exist.", target), "upstream");
            }

            await WriteAsync(root, ["branch", "--set-upstream-to=" + target, local], cancellationToken);
        }

        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    // ---- merge, rebase, cherry-pick, revert -------------------------------------------------------------------------

    public static async Task<GitOperationResult> MergeAsync(string root, MergeRequest request, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(request);
        await ResolveCommitAsync(root, request.Source, "source", cancellationToken);
        await EnsureNoOperationAsync(root, cancellationToken);
        var source = request.Source.Trim();
        var arguments = new List<string> { "merge", "--no-edit" };
        if (request.Squash)
        {
            arguments.Add("--squash");
        }
        else
        {
            arguments.Add(request.FastForward switch
            {
                FastForwardMode.Only => "--ff-only",
                FastForwardMode.Never => "--no-ff",
                _ => "--ff",
            });
        }

        string? messageFile = null;
        if (!string.IsNullOrWhiteSpace(request.Message) && !request.Squash)
        {
            messageFile = WriteTemporaryMessage(request.Message);
            arguments.AddRange(["-F", messageFile]);
        }

        arguments.Add(source);
        var headBefore = await HeadShaAsync(root, cancellationToken);
        var branch = await CurrentBranchAsync(root, cancellationToken);
        try
        {
            var result = await RunOperationAsync(root, arguments, new GitRunOptions { Config = Diff3 }, cancellationToken);
            if (result.Success && !request.Squash && result.NewHeadSha != headBefore)
            {
                UndoService.Record(root, new UndoAction(UndoKind.Merge, F("Merge „{0}“", "Merge “{0}”", source), headBefore, result.NewHeadSha, branch, null, null, source));
            }

            return result;
        }
        finally
        {
            DeleteQuietly(messageFile);
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    public static async Task<GitOperationResult> RebaseAsync(string root, string onto, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        await ResolveCommitAsync(root, onto, "onto", cancellationToken);
        await EnsureNoOperationAsync(root, cancellationToken);
        var headBefore = await HeadShaAsync(root, cancellationToken);
        var branch = await CurrentBranchAsync(root, cancellationToken);
        try
        {
            var result = await RunOperationAsync(root, ["rebase", onto.Trim()], new GitRunOptions { Config = Diff3 }, cancellationToken);
            if (result.Success && result.NewHeadSha != headBefore)
            {
                UndoService.Record(root, new UndoAction(UndoKind.Rebase, F("Rebase auf „{0}“", "Rebase onto “{0}”", onto.Trim()), headBefore, result.NewHeadSha, branch, null, null, onto.Trim()));
            }

            return result;
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    /// <summary>
    /// Rebases the commits baseSha..HEAD with the given steps (see <see cref="InteractiveRebase"/> for how the todo and new messages reach git).
    /// Refused: a base that is no ancestor of HEAD, merges in the range, local changes, an operation in progress, steps that do not list every
    /// commit of the range once. Stopped at an "edit" step: Success, no conflicts – StatusAsync shows RebaseInteractive.
    /// </summary>
    public static async Task<GitOperationResult> InteractiveRebaseAsync(string root, string baseSha, IReadOnlyList<RebaseStep> steps, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(steps);
        var range = await RebaseRangeAsync(root, baseSha, cancellationToken);
        var status = await StatusAsync(root, cancellationToken);
        if (status.Operation != RepositoryOperation.None)
        {
            throw new BusinessException(T("Es läuft gerade ein anderer Vorgang (Merge, Rebase …). Schließe ihn zuerst ab.", "Another operation is in progress (merge, rebase …). Finish it first."), "baseSha");
        }

        if (status.Staged.Count > 0 || status.Conflicted.Count > 0 || status.Unstaged.Any(change => change.Kind != FileChangeKind.Untracked))
        {
            throw new BusinessException(T("Es gibt nicht committete Änderungen. Committe oder stashe sie zuerst.", "There are uncommitted changes. Commit or stash them first."), "baseSha");
        }

        InteractiveRebase.Validate(steps, range.Shas);
        var folder = InteractiveRebase.NewWorkFolder();
        var plan = Path.Combine(folder, "plan.todo");
        var messages = 0;
        var todo = InteractiveRebase.BuildTodo(steps, message =>
        {
            var file = Path.Combine(folder, $"message-{++messages}.txt");
            File.WriteAllText(file, message.Trim() + "\n", new UTF8Encoding(false));
            return file;
        }, Installation?.Path ?? "git");
        await File.WriteAllTextAsync(plan, todo, new UTF8Encoding(false), cancellationToken);

        var options = new GitRunOptions
        {
            Config = [.. Diff3, "rebase.abbreviateCommands=false", "rebase.missingCommitsCheck=ignore", "rebase.autoSquash=false", "rebase.autoStash=false", "rebase.updateRefs=false"],
            Environment = new Dictionary<string, string>
            {
                ["GIT_SEQUENCE_EDITOR"] = InteractiveRebase.SequenceEditorCommand(plan),
                ["GIT_EDITOR"] = ":",
            },
        };
        try
        {
            var result = await RunOperationAsync(root, ["rebase", "-i", range.Base], options, cancellationToken);
            var (operation, _) = ReadOperation(await GitDirAsync(root, cancellationToken));
            if (result.Success && operation == RepositoryOperation.None && result.NewHeadSha != status.HeadSha)
            {
                UndoService.Record(root, new UndoAction(UndoKind.Rebase, T("Interaktives Rebase", "Interactive rebase"), status.HeadSha, result.NewHeadSha, status.Branch));
            }

            return result;
        }
        finally
        {
            DeleteQuietly(plan);
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    /// <summary>The commits baseSha..HEAD, oldest first, as "pick" steps (the starting point of the interactive rebase dialog).</summary>
    public static async Task<IReadOnlyList<RebaseStep>> RebasePlanAsync(string root, string baseSha, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var range = await RebaseRangeAsync(root, baseSha, cancellationToken);
        var result = await GitCli.RunAsync(root, ["log", "--reverse", "-z", "--format=%H%x1f%s", range.Base + "..HEAD", "--"], ReadOptions, cancellationToken);
        return result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(record => record.TrimStart('\n').Split(GitParsers.FieldSeparator, 2))
            .Where(fields => fields.Length == 2)
            .Select(fields => new RebaseStep(RebaseAction.Pick, fields[0], fields[1]))
            .ToList();
    }

    private static async Task<(string Base, IReadOnlyList<string> Shas)> RebaseRangeAsync(string root, string baseSha, CancellationToken cancellationToken)
    {
        var resolved = await ResolveCommitAsync(root, baseSha, "baseSha", cancellationToken);
        var ancestor = await GitCli.RunAsync(root, ["merge-base", "--is-ancestor", resolved, "HEAD"], ReadOptions with { Check = false }, cancellationToken);
        if (!ancestor.Succeeded)
        {
            throw new BusinessException(T("Der Basis-Commit ist kein Vorgänger des aktuellen Commits.", "The base commit is not an ancestor of the current commit."), "baseSha");
        }

        var merges = await GitCli.RunAsync(root, ["rev-list", "--merges", resolved + "..HEAD"], ReadOptions, cancellationToken);
        if (merges.Output.Trim().Length > 0)
        {
            throw new BusinessException(T("Zwischen dem Basis-Commit und HEAD gibt es Merges: Das interaktive Rebase geht nur ohne Merges.", "There are merges between the base commit and HEAD: the interactive rebase only works without merges."), "baseSha");
        }

        var shas = (await GitCli.RunAsync(root, ["rev-list", "--reverse", resolved + "..HEAD"], ReadOptions, cancellationToken)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (shas.Length == 0)
        {
            throw new BusinessException(T("Seit dem Basis-Commit gibt es keine Commits.", "There are no commits since the base commit."), "baseSha");
        }

        return (resolved, shas);
    }

    public static async Task<GitOperationResult> CherryPickAsync(string root, string sha, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var commit = await CommitAsync(root, sha, cancellationToken);
        await EnsureNoOperationAsync(root, cancellationToken);
        var headBefore = await HeadShaAsync(root, cancellationToken);
        var branch = await CurrentBranchAsync(root, cancellationToken);
        var arguments = commit.IsMerge ? new List<string> { "cherry-pick", "-m", "1", commit.Sha } : ["cherry-pick", commit.Sha];
        try
        {
            var result = await RunOperationAsync(root, arguments, new GitRunOptions { Config = Diff3 }, cancellationToken);
            if (result.Success)
            {
                UndoService.Record(root, new UndoAction(UndoKind.CherryPick, F("Cherry-Pick „{0}“", "Cherry-pick “{0}”", commit.Subject), headBefore, result.NewHeadSha, branch, null, commit.Sha));
            }

            return result;
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    public static async Task<GitOperationResult> RevertAsync(string root, string sha, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var commit = await CommitAsync(root, sha, cancellationToken);
        await EnsureNoOperationAsync(root, cancellationToken);
        var headBefore = await HeadShaAsync(root, cancellationToken);
        var branch = await CurrentBranchAsync(root, cancellationToken);
        var arguments = commit.IsMerge ? new List<string> { "revert", "--no-edit", "-m", "1", commit.Sha } : ["revert", "--no-edit", commit.Sha];
        try
        {
            var result = await RunOperationAsync(root, arguments, new GitRunOptions { Config = Diff3 }, cancellationToken);
            if (result.Success)
            {
                UndoService.Record(root, new UndoAction(UndoKind.Revert, F("Revert „{0}“", "Revert “{0}”", commit.Subject), headBefore, result.NewHeadSha, branch, null, commit.Sha));
            }

            return result;
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    /// <summary>Goes on after the conflicts were solved: merge → git commit --no-edit; rebase, cherry-pick, revert, am → --continue.</summary>
    public static async Task<GitOperationResult> ContinueAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var status = await StatusAsync(root, cancellationToken);
        if (status.Conflicted.Count > 0)
        {
            throw new BusinessException(T("Es gibt noch ungelöste Konflikte. Löse sie zuerst.", "There are still unresolved conflicts. Resolve them first."));
        }

        string[] arguments = status.Operation switch
        {
            RepositoryOperation.Merge => ["commit", "--no-edit"],
            RepositoryOperation.Rebase or RepositoryOperation.RebaseInteractive => ["rebase", "--continue"],
            RepositoryOperation.CherryPick => ["cherry-pick", "--continue"],
            RepositoryOperation.Revert => ["revert", "--continue"],
            RepositoryOperation.ApplyMailbox => ["am", "--continue"],
            _ => throw new BusinessException(T("Es läuft gerade kein Merge, Rebase, Cherry-Pick oder Revert.", "No merge, rebase, cherry-pick or revert is in progress.")),
        };
        try
        {
            return await RunOperationAsync(root, arguments, new GitRunOptions { Config = Diff3 }, cancellationToken);
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    public static async Task AbortAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var (operation, _) = ReadOperation(await GitDirAsync(root, cancellationToken));
        string[] arguments = operation switch
        {
            RepositoryOperation.Merge => ["merge", "--abort"],
            RepositoryOperation.Rebase or RepositoryOperation.RebaseInteractive => ["rebase", "--abort"],
            RepositoryOperation.CherryPick => ["cherry-pick", "--abort"],
            RepositoryOperation.Revert => ["revert", "--abort"],
            RepositoryOperation.ApplyMailbox => ["am", "--abort"],
            RepositoryOperation.Bisect => ["bisect", "reset"],
            _ => throw new BusinessException(T("Es läuft gerade kein Vorgang, der abgebrochen werden könnte.", "No operation is in progress that could be aborted.")),
        };
        try
        {
            await WriteAsync(root, arguments, cancellationToken);
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    public static async Task<GitOperationResult> SkipAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var (operation, _) = ReadOperation(await GitDirAsync(root, cancellationToken));
        string[] arguments = operation switch
        {
            RepositoryOperation.Rebase or RepositoryOperation.RebaseInteractive => ["rebase", "--skip"],
            RepositoryOperation.CherryPick => ["cherry-pick", "--skip"],
            RepositoryOperation.Revert => ["revert", "--skip"],
            RepositoryOperation.ApplyMailbox => ["am", "--skip"],
            _ => throw new BusinessException(T("Überspringen geht nur während eines Rebase, Cherry-Pick oder Revert.", "Skipping only works during a rebase, cherry-pick or revert.")),
        };
        try
        {
            return await RunOperationAsync(root, arguments, new GitRunOptions { Config = Diff3 }, cancellationToken);
        }
        finally
        {
            RaiseChanged(root, RepositoryChangeKind.All);
        }
    }

    /// <summary>
    /// Moves the current branch (or the detached HEAD) to <paramref name="sha"/>. On a protected branch a reset that leaves commits of its upstream
    /// behind (pushed history) is refused – in every mode, since soft and mixed rewrite the branch just like hard.
    /// </summary>
    public static async Task ResetAsync(string root, string sha, ResetMode mode, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var target = await ResolveCommitAsync(root, sha, "sha", cancellationToken);
        var branch = await CurrentBranchAsync(root, cancellationToken);
        if (branch is not null && AccessPolicy.IsBranchProtected(branch))
        {
            var upstream = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", branch + "@{upstream}"], ReadOptions with { Check = false }, cancellationToken);
            if (upstream.Succeeded)
            {
                var keepsUpstream = await GitCli.RunAsync(root, ["merge-base", "--is-ancestor", upstream.Output.Trim(), target], ReadOptions with { Check = false }, cancellationToken);
                if (!keepsUpstream.Succeeded)
                {
                    AccessPolicy.EnsureBranchChangeAllowed(branch);
                }
            }
        }

        var headBefore = await HeadShaAsync(root, cancellationToken);
        var flag = mode switch
        {
            ResetMode.Soft => "--soft",
            ResetMode.Hard => "--hard",
            ResetMode.Keep => "--keep",
            _ => "--mixed",
        };
        try
        {
            await WriteAsync(root, ["reset", "-q", flag, target], cancellationToken);
        }
        catch (GitException exception) when (exception.Failure is GitFailure.LocalChangesWouldBeOverwritten or GitFailure.UncommittedChanges)
        {
            throw new BusinessException(exception.Message, "mode");
        }

        UndoService.Record(root, new UndoAction(UndoKind.Reset, F("Zurücksetzen auf {0}", "Reset to {0}", Short(target)), headBefore, target, branch, null, null, flag[2..]));
        RaiseChanged(root, RepositoryChangeKind.All);
    }

    // ---- tags -----------------------------------------------------------------------------------------------------

    public static async Task CreateTagAsync(string root, string name, string sha, string? message, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var tag = await ValidateNewTagNameAsync(root, name, cancellationToken);
        var target = await ResolveCommitAsync(root, string.IsNullOrWhiteSpace(sha) ? "HEAD" : sha, "sha", cancellationToken);
        if (string.IsNullOrWhiteSpace(message))
        {
            await WriteAsync(root, ["tag", tag, target], cancellationToken);
        }
        else
        {
            await WriteAsync(root, ["tag", "-a", "-F", "-", tag, target], cancellationToken, new GitRunOptions { Input = message.Trim() + "\n" });
        }

        var head = await HeadShaAsync(root, cancellationToken);
        UndoService.Record(root, new UndoAction(UndoKind.CreateTag, F("Tag „{0}“ anlegen", "Create tag “{0}”", tag), head, head, await CurrentBranchAsync(root, cancellationToken), tag, target,
            TagMessage: string.IsNullOrWhiteSpace(message) ? null : message.Trim()));
        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    /// <summary>Deletes a local tag. Undo entry: RefSha = what the tag ref pointed to (the tag object of an annotated tag), TagMessage.</summary>
    public static async Task DeleteTagAsync(string root, string name, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (string.IsNullOrWhiteSpace(name) || !await RefExistsAsync(root, "refs/tags/" + name.Trim(), cancellationToken))
        {
            throw new BusinessException(F("Den Tag „{0}“ gibt es nicht.", "The tag “{0}” does not exist.", name), "name");
        }

        var tag = name.Trim();
        var objectSha = (await GitCli.RunAsync(root, ["rev-parse", "refs/tags/" + tag], ReadOptions, cancellationToken)).Output.Trim();
        var message = (await RefsAsync(root, cancellationToken)).FirstOrDefault(entry => entry.Kind == RefKind.Tag && entry.Name == tag)?.TagMessage;
        await WriteAsync(root, ["tag", "-d", tag], cancellationToken);
        var head = await HeadShaAsync(root, cancellationToken);
        UndoService.Record(root, new UndoAction(UndoKind.DeleteTag, F("Tag „{0}“ löschen", "Delete tag “{0}”", tag), head, head, await CurrentBranchAsync(root, cancellationToken), tag, objectSha, TagMessage: message));
        RaiseChanged(root, RepositoryChangeKind.Refs);
    }

    // ---- conflicts ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Takes one side of a conflicted file (git's meaning of ours/theirs: while rebasing "ours" is the branch rebased onto) and marks it
    /// solved; a side that deleted the file deletes it.
    /// </summary>
    public static async Task ResolveWithAsync(string root, string path, ConflictSide side, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var status = await StatusAsync(root, cancellationToken);
        var conflict = status.Conflicted.FirstOrDefault(change => change.Path == path?.Replace('\\', '/'))
                       ?? throw new BusinessException(F("Die Datei „{0}“ hat keinen Konflikt.", "The file “{0}” has no conflict.", path), "path");
        var sideExists = side == ConflictSide.Ours
            ? conflict.Conflict is not (ConflictKind.DeletedByUs or ConflictKind.AddedByThem or ConflictKind.BothDeleted)
            : conflict.Conflict is not (ConflictKind.DeletedByThem or ConflictKind.AddedByUs or ConflictKind.BothDeleted);
        var literal = new GitRunOptions { LiteralPathspecs = true };
        if (sideExists)
        {
            await WriteAsync(root, ["checkout", side == ConflictSide.Ours ? "--ours" : "--theirs", "--", conflict.Path], cancellationToken, literal);
            await WriteAsync(root, ["add", "--", conflict.Path], cancellationToken, literal);
        }
        else
        {
            await WriteAsync(root, ["rm", "-q", "--", conflict.Path], cancellationToken, literal);
        }

        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    /// <summary>Marks a conflicted file as solved as it is now (git add; a deleted file is staged as deleted).</summary>
    public static async Task MarkResolvedAsync(string root, string path, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new BusinessException(T("Bitte wähle eine Datei.", "Please choose a file."), "path");
        }

        await WriteAsync(root, ["add", "-A", "--", path.Replace('\\', '/')], cancellationToken, new GitRunOptions { LiteralPathspecs = true });
        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs an operation that may stop with conflicts: success, conflicts (unmerged files) or stopped (an operation still in progress, e.g. an
    /// empty cherry-pick) are results; anything else is a GitException.
    /// </summary>
    private static async Task<GitOperationResult> RunOperationAsync(string root, IReadOnlyList<string> arguments, GitRunOptions options, CancellationToken cancellationToken)
    {
        var result = await WriteAsync(root, arguments, cancellationToken, options with { Check = false });
        var head = await HeadShaAsync(root, cancellationToken);
        if (result.Succeeded)
        {
            return new GitOperationResult(true, false, result.Combined, head);
        }

        if (await HasUnmergedFilesAsync(root, cancellationToken))
        {
            return new GitOperationResult(false, true, result.Combined, head);
        }

        var (operation, _) = ReadOperation(await GitDirAsync(root, cancellationToken));
        if (operation != RepositoryOperation.None)
        {
            return new GitOperationResult(false, false, result.Combined, head);
        }

        throw GitErrors.ToException(result);
    }

    private static async Task EnsureNoOperationAsync(string root, CancellationToken cancellationToken)
    {
        var (operation, _) = ReadOperation(await GitDirAsync(root, cancellationToken));
        if (operation != RepositoryOperation.None)
        {
            throw new BusinessException(T("Es läuft gerade ein anderer Vorgang (Merge, Rebase …). Schließe ihn zuerst ab oder brich ihn ab.", "Another operation is in progress (merge, rebase …). Finish it or abort it first."));
        }
    }

    private static string WriteTemporaryMessage(string message)
    {
        Directory.CreateDirectory(AppPaths.TempDirectory);
        var file = Path.Combine(AppPaths.TempDirectory, $"message-{Guid.NewGuid():N}.txt");
        File.WriteAllText(file, message.Trim() + "\n", new UTF8Encoding(false));
        return file;
    }

    private static void DeleteQuietly(string? file)
    {
        if (file is null)
        {
            return;
        }

        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
