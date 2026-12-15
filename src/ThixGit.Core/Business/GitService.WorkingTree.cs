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

    public static async Task UnstageAsync(string root, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var list = ValidatePaths(paths);
        await WriteAsync(root, ["reset", "-q", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, PathInput(list));
        RaiseChanged(root, RepositoryChangeKind.Status);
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

    /// <summary>Tracked files get the content of the index back (git restore --worktree); untracked files are deleted (git clean). The UI asks first.</summary>
    public static async Task DiscardAsync(string root, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        var list = ValidatePaths(paths);
        var status = await StatusAsync(root, cancellationToken);
        var untracked = status.Unstaged.Where(change => change.Kind == FileChangeKind.Untracked).Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
        var toDelete = list.Where(untracked.Contains).ToList();
        var toRestore = list.Where(path => !untracked.Contains(path)).ToList();
        if (toRestore.Count > 0)
        {
            await WriteAsync(root, ["restore", "--worktree", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, PathInput(toRestore));
        }

        if (toDelete.Count > 0)
        {
            await WriteAsync(root, ["clean", "-f", "-q", "--", .. toDelete], cancellationToken, new GitRunOptions { LiteralPathspecs = true });
        }

        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    /// <summary>Stages the selected hunks/lines of a working-tree diff (git apply --cached).</summary>
    public static Task StagePatchAsync(string root, FileDiff diff, PatchSelection selection, CancellationToken cancellationToken = default) =>
        ApplyPatchAsync(root, diff, selection, reverse: false, ["--cached"], cancellationToken);

    /// <summary>Takes the selected hunks/lines of an index diff out of the index (git apply --cached -R).</summary>
    public static Task UnstagePatchAsync(string root, FileDiff diff, PatchSelection selection, CancellationToken cancellationToken = default) =>
        ApplyPatchAsync(root, diff, selection, reverse: true, ["--cached", "-R"], cancellationToken);

    /// <summary>Throws the selected hunks/lines of a working-tree diff away (git apply -R on the files).</summary>
    public static Task DiscardPatchAsync(string root, FileDiff diff, PatchSelection selection, CancellationToken cancellationToken = default) =>
        ApplyPatchAsync(root, diff, selection, reverse: true, ["-R"], cancellationToken);

    private static async Task ApplyPatchAsync(string root, FileDiff diff, PatchSelection selection, bool reverse, string[] mode, CancellationToken cancellationToken)
    {
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(diff);
        ArgumentNullException.ThrowIfNull(selection);
        if (diff.IsBinary || diff.IsTooLarge)
        {
            throw new BusinessException("Bei binären oder sehr großen Dateien geht nur die ganze Datei.", "selection");
        }

        var patch = GitPatchBuilder.Build(diff, selection, reverse);
        if (patch is null)
        {
            return; // nothing selected that changes anything
        }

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
            throw new BusinessException("Die Auswahl passt nicht mehr zur Datei (sie hat sich inzwischen geändert). Lade die Ansicht neu und versuche es noch einmal.", "selection");
        }

        RaiseChanged(root, RepositoryChangeKind.Status);
    }

    /// <summary>Commits the index (message through standard input) and returns the new HEAD.</summary>
    public static async Task<string> CreateCommitAsync(string root, CommitRequest request, CancellationToken cancellationToken = default)
    {
        EnsureRoot(root);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            throw new BusinessException("Bitte gib eine Commit-Nachricht ein.", "message");
        }

        var status = await StatusAsync(root, cancellationToken);
        if (status.Conflicted.Count > 0)
        {
            throw new BusinessException("Es gibt noch ungelöste Konflikte. Löse sie zuerst.", "message");
        }

        if (request.Amend && status.HeadSha is null)
        {
            throw new BusinessException("Es gibt noch keinen Commit, den du ändern könntest.", "message");
        }

        if (!request.Amend && !request.AllowEmpty && status.Staged.Count == 0 && status.Operation != RepositoryOperation.Merge)
        {
            throw new BusinessException("Es sind keine Änderungen für den Commit vorgemerkt.", "message");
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
        UndoService.Record(root, new UndoAction(request.Amend ? UndoKind.Amend : UndoKind.Commit,
            request.Amend ? $"Commit ändern „{subject}“" : $"Commit „{subject}“", status.HeadSha, head, status.Branch));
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
            throw new BusinessException("Bitte wähle mindestens eine Datei.", "paths");
        }

        return list;
    }

    private static GitRunOptions PathInput(IReadOnlyList<string> paths) =>
        new() { Input = string.Join('\0', paths) + "\0", LiteralPathspecs = true };
}
