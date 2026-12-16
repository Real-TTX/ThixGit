using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>The working tree: staging files and parts of files (git apply), discarding, committing.</summary>
public static partial class GitService
{
    public static async Task StageAsync(string root, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var list = ValidatePaths(paths);
        await WriteAsync(root, ["add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, PathInput(list));
        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    /// <summary>Takes files out of the index; a staged rename goes out with its old path too (else the deletion of the old path stayed staged).</summary>
    public static async Task UnstageAsync(string root, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var list = ValidatePaths(paths);
        var status = await StatusAsync(root, cancellationToken);
        var withOldPaths = WithRenamedFrom(list, status.Staged);
        await WriteAsync(root, ["reset", "-q", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, PathInput(withOldPaths));
        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    /// <summary>The paths plus the old path of every staged rename among them.</summary>
    private static List<string> WithRenamedFrom(IReadOnlyList<string> paths, IReadOnlyList<FileChange> staged)
    {
        var result = paths.ToList();
        foreach (var change in staged.Where(change => change.Kind == FileChangeKind.Renamed && change.OldPath is not null && paths.Contains(change.Path, StringComparer.Ordinal)))
        {
            if (!result.Contains(change.OldPath!, StringComparer.Ordinal))
            {
                result.Add(change.OldPath!);
            }
        }

        return result;
    }

    public static async Task StageAllAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        await WriteAsync(root, ["add", "-A"], cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    public static async Task UnstageAllAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        await WriteAsync(root, ["reset", "-q"], cancellationToken);
        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    /// <summary>
    /// Throws every change of the files away, staged ones included (the WIP row's "Alle Änderungen verwerfen"): files with staged changes get
    /// index and working tree back from HEAD (git restore --staged --worktree --source=HEAD – a staged new file leaves index and folder, a
    /// staged rename brings the old path back), files with only unstaged changes the content of the index, untracked files are deleted
    /// (git clean). For the unstaged part alone use <see cref="DiscardWorkingTreeAsync"/>. The UI asks first.
    /// </summary>
    public static Task DiscardAsync(string root, IReadOnlyList<string> paths, CancellationToken cancellationToken = default) =>
        DiscardAsync(root, paths, includeStaged: true, cancellationToken);

    /// <summary>Throws only the unstaged changes away: tracked files get the content of the index back (git restore --worktree), untracked files are deleted.</summary>
    public static Task DiscardWorkingTreeAsync(string root, IReadOnlyList<string> paths, CancellationToken cancellationToken = default) =>
        DiscardAsync(root, paths, includeStaged: false, cancellationToken);

    private static async Task DiscardAsync(string root, IReadOnlyList<string> paths, bool includeStaged, CancellationToken cancellationToken)
    {
        EnsureRoot(root);
        var list = ValidatePaths(paths);
        var status = await StatusAsync(root, cancellationToken);
        var untracked = status.Unstaged.Where(change => change.Kind == FileChangeKind.Untracked).Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
        var staged = includeStaged ? status.Staged.Select(change => change.Path).ToHashSet(StringComparer.Ordinal) : [];
        var toDelete = list.Where(untracked.Contains).ToList();
        var fromHead = WithRenamedFrom(list.Where(staged.Contains).ToList(), status.Staged);
        var fromIndex = list.Where(path => !untracked.Contains(path) && !staged.Contains(path)).ToList();
        if (fromHead.Count > 0)
        {
            await DiscardStagedAsync(root, fromHead, status, cancellationToken);
        }

        if (fromIndex.Count > 0)
        {
            await WriteAsync(root, ["restore", "--worktree", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, PathInput(fromIndex));
        }

        if (toDelete.Count > 0)
        {
            await WriteAsync(root, ["clean", "-f", "-q", "--", .. toDelete], cancellationToken, new GitRunOptions { LiteralPathspecs = true });
        }

        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    /// <summary>Index and working tree of the paths back to HEAD; without a commit yet the staged files leave index and folder.</summary>
    private static async Task DiscardStagedAsync(string root, IReadOnlyList<string> paths, WorkingTreeStatus status, CancellationToken cancellationToken)
    {
        if (status.HeadSha is not null)
        {
            // restore works without overlay: a path HEAD does not have leaves index and working tree
            await WriteAsync(root, ["restore", "--source=HEAD", "--staged", "--worktree", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, PathInput(paths));
            return;
        }

        await WriteAsync(root, ["rm", "-r", "-f", "-q", "--ignore-unmatch", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, PathInput(paths));
    }

    /// <summary>Stages the selected hunks/lines of a working-tree diff (git apply --cached).</summary>
    public static Task StagePatchAsync(string root, FileDiff diff, PatchSelection selection, CancellationToken cancellationToken = default) =>
        ApplyPatchAsync(root, diff, selection, reverse: false, ["--cached"], IndexSide.Old, cancellationToken);

    /// <summary>Takes the selected hunks/lines of an index diff out of the index (git apply --cached -R).</summary>
    public static Task UnstagePatchAsync(string root, FileDiff diff, PatchSelection selection, CancellationToken cancellationToken = default) =>
        ApplyPatchAsync(root, diff, selection, reverse: true, ["--cached", "-R"], IndexSide.New, cancellationToken);

    /// <summary>Throws the selected hunks/lines of a working-tree diff away (git apply -R on the files).</summary>
    public static Task DiscardPatchAsync(string root, FileDiff diff, PatchSelection selection, CancellationToken cancellationToken = default) =>
        ApplyPatchAsync(root, diff, selection, reverse: true, ["-R"], IndexSide.Old, cancellationToken);

    /// <summary>Which side of the diff the index must still hold: Old for a working-tree diff (index → file), New for an index diff (HEAD → index).</summary>
    private enum IndexSide { Old, New }

    private static async Task ApplyPatchAsync(string root, FileDiff diff, PatchSelection selection, bool reverse, string[] mode, IndexSide indexSide,
        CancellationToken cancellationToken)
    {
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(diff);
        ArgumentNullException.ThrowIfNull(selection);
        if (diff.IsBinary || diff.IsTooLarge)
        {
            throw new BusinessException(T("Bei binären oder sehr großen Dateien geht nur die ganze Datei.", "Binary or very large files can only be taken as a whole."), "selection");
        }

        var patch = GitPatchBuilder.Build(diff, selection, reverse);
        if (patch is null)
        {
            return; // nothing selected that changes anything
        }

        await EnsureDiffIsCurrentAsync(root, diff, indexSide, cancellationToken);
        List<string> arguments = ["apply", .. mode, "--recount", "--whitespace=nowarn"];
        if (diff.Hunks.All(hunk => hunk.Lines.All(line => line.Kind != DiffLineKind.Context)))
        {
            arguments.Add("--unidiff-zero");
        }

        arguments.Add("-");
        try
        {
            await WriteAsync(root, arguments, cancellationToken, new GitRunOptions { InputBytes = GitPatchBuilder.Encode(diff, patch) });
        }
        catch (GitException exception)
        {
            Log.Warning($"git apply of a selection in {diff.Path} failed: {exception.Details}");
            throw new BusinessException(T("Die Auswahl passt nicht mehr zur Datei (sie hat sich inzwischen geändert). Lade die Ansicht neu und versuche es noch einmal.", "The selection no longer matches the file (it has changed in the meantime). Reload the view and try again."), "selection");
        }

        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    /// <summary>
    /// A diff shown a while ago may be stale: staging beside it ("Alle stagen") leaves the file as it was, so a reverse patch built from the
    /// old diff would still apply to the file and take back what was just staged. The blob id git wrote into the diff's "index" line must
    /// still be the one in the index (git apply itself checks only the context lines).
    /// </summary>
    private static async Task EnsureDiffIsCurrentAsync(string root, FileDiff diff, IndexSide indexSide, CancellationToken cancellationToken)
    {
        var expected = DiffBlobId(diff.RawPatchHeader, indexSide);
        if (expected is null || expected.All(character => character == '0'))
        {
            return; // no index line, or that side is no file (a new file): nothing to compare
        }

        var result = await GitCli.RunAsync(root, ["ls-files", "-s", "-z", "--", diff.Path], ReadOptions with { LiteralPathspecs = true }, cancellationToken);
        var entry = result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t', 2)[0].Split(' '))
            .FirstOrDefault(fields => fields.Length == 3 && fields[2] == "0");
        if (entry is null || !entry[1].StartsWith(expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessException(T("Die Auswahl passt nicht mehr zur Datei (sie hat sich inzwischen geändert). Lade die Ansicht neu und versuche es noch einmal.", "The selection no longer matches the file (it has changed in the meantime). Reload the view and try again."), "selection");
        }
    }

    /// <summary>"index 1a2b3c4..5d6e7f8 100644" → the old or the new blob id; null without such a line.</summary>
    private static string? DiffBlobId(string header, IndexSide side)
    {
        foreach (var line in header.Split('\n'))
        {
            if (!line.StartsWith("index ", StringComparison.Ordinal))
            {
                continue;
            }

            var ids = line["index ".Length..].Split(' ')[0].TrimEnd('\r').Split("..");
            return ids.Length == 2 ? ids[side == IndexSide.Old ? 0 : 1] : null;
        }

        return null;
    }

    /// <summary>Commits the index (message through standard input) and returns the new HEAD.</summary>
    public static async Task<string> CreateCommitAsync(string root, CommitRequest request, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            throw new BusinessException(T("Bitte gib eine Commit-Nachricht ein.", "Please enter a commit message."), "message");
        }

        var status = await StatusAsync(root, cancellationToken);
        if (status.Conflicted.Count > 0)
        {
            throw new BusinessException(T("Es gibt noch ungelöste Konflikte. Löse sie zuerst.", "There are still unresolved conflicts. Resolve them first."), "message");
        }

        if (request.Amend && status.HeadSha is null)
        {
            throw new BusinessException(T("Es gibt noch keinen Commit, den du ändern könntest.", "There is no commit yet that you could amend."), "message");
        }

        if (!request.Amend && !request.AllowEmpty && status.Staged.Count == 0 && status.Operation != RepositoryOperation.Merge)
        {
            throw new BusinessException(T("Es sind keine Änderungen für den Commit vorgemerkt.", "No changes are staged for the commit."), "message");
        }

        var arguments = new List<string> { "commit", "-F", "-" };
        if (request.Amend)
        {
            arguments.Add("--amend");
        }

        if (request.AllowEmpty)
        {
            arguments.Add("--allow-empty");
        }

        if (request.SignOff)
        {
            arguments.Add("--signoff");
        }

        await WriteAsync(root, arguments, cancellationToken, new GitRunOptions { Input = request.Message.Trim() + "\n" });
        var head = await HeadShaAsync(root, cancellationToken) ?? "";
        var subject = request.Message.Trim().Split('\n')[0].Trim();
        if (status.Operation == RepositoryOperation.Merge && !request.Amend)
        {
            // the commit that finishes a merge: undo drops the whole merge (reset --keep) – a soft reset would leave its changes staged
            // without MERGE_HEAD, and the next commit would lose the second parent
            UndoService.Record(root, new UndoAction(UndoKind.Merge, F("Merge abschließen „{0}“", "Finish merge “{0}”", subject), status.HeadSha, head, status.Branch, null, null, status.OperationDetail));
        }
        else
        {
            UndoService.Record(root, new UndoAction(request.Amend ? UndoKind.Amend : UndoKind.Commit,
                request.Amend ? F("Commit ändern „{0}“", "Amend commit “{0}”", subject) : F("Commit „{0}“", "Commit “{0}”", subject), status.HeadSha, head, status.Branch));
        }

        RaiseChanged(root, RepositoryChangeKind.All);
        return head;
    }

    public static async Task<string> LastCommitMessageAsync(string root, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        if (await HeadShaAsync(root, cancellationToken) is null)
        {
            return "";
        }

        var result = await GitCli.RunAsync(root, ["log", "-1", "--format=%B", "HEAD", "--"], ReadOptions, cancellationToken);
        return result.Output.TrimEnd('\n', '\r', ' ');
    }

    private static IReadOnlyList<string> ValidatePaths(IReadOnlyList<string>? paths)
    {
        var list = (paths ?? []).Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path.Replace('\\', '/')).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count == 0)
        {
            throw new BusinessException(T("Bitte wähle mindestens eine Datei.", "Please choose at least one file."), "paths");
        }

        return list;
    }

    private static GitRunOptions PathInput(IReadOnlyList<string> paths) =>
        new() { Input = string.Join('\0', paths) + "\0", LiteralPathspecs = true };
}
