using Avalonia.Controls;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// The context menus of a repository view: a commit, the WIP row, a local / remote branch, a tag, a stash, a pull request, a worktree, a
/// submodule, a file, and the menu after dragging a branch onto another row (Merge / Rebase / Zurücksetzen). Every item calls
/// <see cref="RepositoryActions"/> (which asks, runs and shows errors). The words are German, the items in the order of the concept.
/// </summary>
internal static class RepositoryMenus
{
    public static ContextMenu Menu(IEnumerable<Control?> items)
    {
        var menu = new ContextMenu();
        foreach (var item in items)
        {
            if (item is not null)
            {
                menu.Items.Add(item);
            }
        }

        // no separator at the start, the end or twice in a row
        while (menu.Items.Count > 0 && menu.Items[^1] is Separator)
        {
            menu.Items.RemoveAt(menu.Items.Count - 1);
        }

        for (var index = menu.Items.Count - 1; index > 0; index--)
        {
            if (menu.Items[index] is Separator && menu.Items[index - 1] is Separator)
            {
                menu.Items.RemoveAt(index);
            }
        }

        return menu;
    }

    private static string Short(string sha) => sha.Length > 7 ? sha[..7] : sha;

    /// <summary>A commit row of the graph.</summary>
    public static ContextMenu Commit(RepositoryView view, CommitInfo commit)
    {
        var actions = view.Actions;
        var current = view.CurrentBranch;
        var label = $"{Short(commit.Sha)} „{Trim(commit.Subject)}“";
        var isHead = commit.Sha == view.Status?.HeadSha;
        return Menu(
        [
            RepoUi.Item("Checkout (losgelöster HEAD)", "login", () => _ = actions.CheckoutAsync(commit.Sha, Short(commit.Sha)), !isHead),
            RepoUi.Item("Branch hier erstellen …", "git", () => _ = actions.CreateBranchAsync(commit.Sha, label)),
            RepoUi.Item("Tag hier erstellen …", "tag", () => _ = actions.CreateTagAsync(commit.Sha, label)),
            RepoUi.Separator(),
            RepoUi.Item("Cherry-Pick", "copy", () => _ = actions.CherryPickAsync(commit.Sha), !isHead),
            RepoUi.Item("Revert", "undo", () => _ = actions.RevertAsync(commit.Sha)),
            current is null ? null : RepoUi.Item($"In „{current}“ mergen", "merge-cells", () => _ = actions.MergeAsync(commit.Sha), !isHead),
            current is null ? null : RepoUi.Item($"„{current}“ hierauf rebasen", "route", () => _ = actions.RebaseAsync(commit.Sha, Short(commit.Sha)), !isHead),
            RepoUi.Item("Interaktives Rebase ab hier …", "list-ordered", () => _ = actions.InteractiveRebaseAsync(commit.Sha), !isHead),
            RepoUi.Separator(),
            RepoUi.Sub(current is null ? "HEAD auf diesen Commit zurücksetzen" : $"„{current}“ auf diesen Commit zurücksetzen", "restore",
                RepoUi.Item("Soft – Änderungen bleiben gestaged", null, () => _ = actions.ResetAsync(commit.Sha, ResetMode.Soft)),
                RepoUi.Item("Mixed – Änderungen bleiben in der Arbeitskopie", null, () => _ = actions.ResetAsync(commit.Sha, ResetMode.Mixed)),
                RepoUi.Item("Hard – Änderungen verwerfen …", null, () => _ = actions.ResetAsync(commit.Sha, ResetMode.Hard)),
                RepoUi.Separator(),
                RepoUi.Item("Erklärt …", "help-circle", () => _ = actions.ResetWithDialogAsync(commit.Sha, label))),
            RepoUi.Item("Mit HEAD vergleichen", "columns", () => _ = actions.CompareWithHeadAsync(commit.Sha), !isHead),
            RepoUi.Item("In neuem Tab öffnen", "external", () => _ = view.OpenCommitTabAsync(commit.Sha)),
            RepoUi.Separator(),
            RepoUi.Item("SHA kopieren", "copy", () => _ = actions.CopyAsync(commit.Sha)),
            RepoUi.Item("Nachricht kopieren", "clipboard", () => _ = actions.CopyAsync(string.IsNullOrWhiteSpace(commit.Body) ? commit.Subject : $"{commit.Subject}\n\n{commit.Body.Trim()}")),
        ]);
    }

    /// <summary>The WIP row.</summary>
    public static ContextMenu WorkInProgress(RepositoryView view)
    {
        var actions = view.Actions;
        var status = view.Status;
        var unstaged = status?.Unstaged ?? [];
        return Menu(
        [
            RepoUi.Item("Alle stagen", "plus", () => _ = actions.StageAllAsync(), unstaged.Count > 0),
            RepoUi.Item("Alle zurücknehmen", "minus", () => _ = actions.UnstageAllAsync(), status?.Staged.Count > 0),
            RepoUi.Item("Stashen …", "archive", () => _ = actions.StashAsync(), status is { IsClean: false }),
            RepoUi.Separator(),
            RepoUi.Item(status?.Staged.Count > 0 ? "Alle Änderungen verwerfen (auch gestagte) …" : "Alle Änderungen verwerfen …", "trash", () => _ = actions.DiscardAllAsync(),
                status is { IsClean: false } && status.Conflicted.Count == 0),
        ]);
    }

    /// <summary>A local branch (chip or sidebar).</summary>
    public static ContextMenu LocalBranch(RepositoryView view, GitRef branch)
    {
        var actions = view.Actions;
        var current = view.CurrentBranch;
        var isCurrent = branch.Name == current;
        var remoteBranches = view.Refs.Where(item => item.Kind == RefKind.RemoteBranch).Select(item => item.Name).Order(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        var upstreamItems = remoteBranches.Select(name => (Control)RepoUi.Item(name, name == branch.Upstream ? "check" : null, () => _ = actions.SetUpstreamAsync(branch.Name, name), name != branch.Upstream)).ToList();
        if (branch.Upstream is not null)
        {
            upstreamItems.Add(RepoUi.Separator());
            upstreamItems.Add(RepoUi.Item("Upstream entfernen", "x", () => _ = actions.SetUpstreamAsync(branch.Name, null)));
        }

        if (upstreamItems.Count == 0)
        {
            upstreamItems.Add(RepoUi.Item("Keine Remote-Branches", null, null, enabled: false));
        }

        return Menu(
        [
            RepoUi.Item($"„{branch.Name}“ auschecken", "login", () => _ = actions.CheckoutAsync(branch.Name), !isCurrent),
            isCurrent && branch.Upstream is not null ? RepoUi.Item("Pull", "download", () => _ = actions.PullAsync(SettingsService.Get().PullMode)) : null,
            isCurrent && branch.Upstream is not null ? RepoUi.Item("Pull (nur Fast-Forward)", "download", () => _ = actions.PullAsync(PullMode.FastForwardOnly)) : null,
            RepoUi.Item("Push", "upload", () => _ = actions.PushBranchAsync(branch.Name, branch.Upstream, showDialog: false), view.Remotes.Count > 0 && !AccessPolicy.IsNetworkDisabled),
            RepoUi.Item("Push …", "upload", () => _ = actions.PushBranchAsync(branch.Name, branch.Upstream, showDialog: true), view.Remotes.Count > 0 && !AccessPolicy.IsNetworkDisabled),
            RepoUi.Separator(),
            current is null || isCurrent ? null : RepoUi.Item($"In „{current}“ mergen", "merge-cells", () => _ = actions.MergeAsync(branch.Name)),
            current is null || isCurrent ? null : RepoUi.Item($"„{current}“ auf „{branch.Name}“ rebasen", "route", () => _ = actions.RebaseAsync(branch.Name, branch.Name)),
            RepoUi.Item("Branch hier erstellen …", "git", () => _ = actions.CreateBranchAsync(branch.Name, $"„{branch.Name}“")),
            RepoUi.Item("Umbenennen …", "edit", () => _ = actions.RenameBranchAsync(branch.Name), !AccessPolicy.IsBranchProtected(branch.Name)),
            RepoUi.Sub("Upstream setzen", "link", [.. upstreamItems]),
            view.Hosted is null ? null : RepoUi.Item("Pull Request erstellen …", "share", () => _ = actions.CreatePullRequestAsync(branch.Name)),
            RepoUi.Separator(),
            RepoUi.Item("Name kopieren", "copy", () => _ = actions.CopyAsync(branch.Name)),
            RepoUi.Separator(),
            RepoUi.Item("Löschen …", "trash", () => _ = actions.DeleteBranchAsync(branch.Name), !isCurrent && !AccessPolicy.IsBranchProtected(branch.Name)),
        ]);
    }

    /// <summary>A remote branch (chip or sidebar).</summary>
    public static ContextMenu RemoteBranch(RepositoryView view, GitRef branch)
    {
        var actions = view.Actions;
        var current = view.CurrentBranch;
        var remote = branch.Remote ?? branch.Name.Split('/')[0];
        var name = branch.Name.StartsWith(remote + "/", StringComparison.Ordinal) ? branch.Name[(remote.Length + 1)..] : branch.Name;
        return Menu(
        [
            RepoUi.Item($"„{name}“ auschecken (lokaler Branch)", "login", () => _ = actions.CheckoutAsync(branch.Name)),
            current is null ? null : RepoUi.Item($"In „{current}“ mergen", "merge-cells", () => _ = actions.MergeAsync(branch.Name)),
            current is null ? null : RepoUi.Item($"„{current}“ auf „{branch.Name}“ rebasen", "route", () => _ = actions.RebaseAsync(branch.Name, branch.Name)),
            RepoUi.Item("Branch hier erstellen …", "git", () => _ = actions.CreateBranchAsync(branch.Name, $"„{branch.Name}“")),
            view.Hosted is null ? null : RepoUi.Item("Pull Request erstellen …", "share", () => _ = actions.CreatePullRequestAsync(name)),
            RepoUi.Separator(),
            RepoUi.Item("Name kopieren", "copy", () => _ = actions.CopyAsync(branch.Name)),
            RepoUi.Separator(),
            RepoUi.Item("Auf dem Remote löschen …", "trash", () => _ = actions.DeleteRemoteBranchAsync(remote, name),
                !AccessPolicy.IsNetworkDisabled && !AccessPolicy.IsBranchProtected(name)),
        ]);
    }

    public static ContextMenu Tag(RepositoryView view, GitRef tag)
    {
        var actions = view.Actions;
        var remotes = view.Remotes.Select(remote => remote.Name).ToList();
        var network = !AccessPolicy.IsNetworkDisabled && remotes.Count > 0;
        return Menu(
        [
            RepoUi.Item($"„{tag.Name}“ auschecken (losgelöster HEAD)", "login", () => _ = actions.CheckoutAsync(tag.Name)),
            RepoUi.Item("Branch hier erstellen …", "git", () => _ = actions.CreateBranchAsync(tag.Name, $"„{tag.Name}“")),
            remotes.Count == 1
                ? RepoUi.Item($"Nach „{remotes[0]}“ pushen", "upload", () => _ = actions.PushTagAsync(remotes[0], tag.Name), network)
                : RepoUi.Sub("Pushen", "upload", [.. remotes.Select(remote => (Control)RepoUi.Item(remote, null, () => _ = actions.PushTagAsync(remote, tag.Name), network))]),
            RepoUi.Separator(),
            RepoUi.Item("Name kopieren", "copy", () => _ = actions.CopyAsync(tag.Name)),
            RepoUi.Separator(),
            RepoUi.Item("Löschen …", "trash", () => _ = actions.DeleteTagAsync(tag.Name)),
            remotes.Count == 1
                ? RepoUi.Item($"Auf „{remotes[0]}“ löschen …", "trash", () => _ = actions.DeleteRemoteTagAsync(remotes[0], tag.Name), network)
                : RepoUi.Sub("Auf dem Remote löschen", "trash", [.. remotes.Select(remote => (Control)RepoUi.Item(remote, null, () => _ = actions.DeleteRemoteTagAsync(remote, tag.Name), network))]),
        ]);
    }

    public static ContextMenu Stash(RepositoryView view, StashInfo stash)
    {
        var actions = view.Actions;
        return Menu(
        [
            RepoUi.Item("Anwenden", "check", () => _ = actions.ApplyStashAsync(stash, pop: false)),
            RepoUi.Item("Pop (anwenden und löschen)", "folder-open", () => _ = actions.ApplyStashAsync(stash, pop: true)),
            RepoUi.Item("In neuem Tab öffnen", "external", () => _ = view.ShowStashAsync(stash)),
            RepoUi.Separator(),
            RepoUi.Item("Löschen …", "trash", () => _ = actions.DropStashAsync(stash)),
        ]);
    }

    public static ContextMenu PullRequest(RepositoryView view, PullRequestInfo pull)
    {
        var actions = view.Actions;
        var local = view.Refs.FirstOrDefault(item => item.Kind == RefKind.LocalBranch && item.Name == pull.SourceBranch);
        var remote = view.Refs.FirstOrDefault(item => item.Kind == RefKind.RemoteBranch && item.Name == $"origin/{pull.SourceBranch}");
        return Menu(
        [
            RepoUi.Item("Im Browser öffnen", "external", () => actions.OpenPullRequest(pull)),
            local is not null || remote is not null
                ? RepoUi.Item($"„{pull.SourceBranch}“ auschecken", "login", () => _ = actions.CheckoutAsync(local?.Name ?? remote!.Name), local?.IsCurrent != true)
                : null,
            RepoUi.Item("Adresse kopieren", "copy", () => _ = actions.CopyAsync(pull.WebUrl)),
        ]);
    }

    public static ContextMenu Worktree(RepositoryView view, WorktreeInfo worktree)
    {
        var actions = view.Actions;
        return Menu(
        [
            RepoUi.Item("Öffnen", "folder-open", () => view.OpenRepository(worktree.Path), !worktree.IsCurrent),
            RepoUi.Item("Im Ordner zeigen", "folder", () => Ui.OpenExternal(worktree.Path)),
            RepoUi.Item("Pfad kopieren", "copy", () => _ = actions.CopyAsync(worktree.Path)),
            RepoUi.Separator(),
            RepoUi.Item("Entfernen …", "trash", () => _ = actions.RemoveWorktreeAsync(worktree.Path), !worktree.IsMain && !worktree.IsCurrent),
        ]);
    }

    public static ContextMenu Submodule(RepositoryView view, SubmoduleInfo module)
    {
        var actions = view.Actions;
        var folder = Path.Combine(view.Root, module.Path.Replace('/', Path.DirectorySeparatorChar));
        return Menu(
        [
            RepoUi.Item("Öffnen", "folder-open", () => view.OpenRepository(folder), module.State != SubmoduleState.NotInitialized),
            RepoUi.Item("Alle Submodule aktualisieren", "refresh", () => _ = actions.UpdateSubmodulesAsync(), !AccessPolicy.IsNetworkDisabled),
            RepoUi.Item("Adresse kopieren", "copy", () => _ = actions.CopyAsync(module.Url)),
        ]);
    }

    /// <summary>A file in the staging panel (Unstaged / Staged / Conflicted) or of a commit (Commit).</summary>
    public static ContextMenu File(RepositoryView view, FileChange file, ChangeListKind kind, string? sha)
    {
        var actions = view.Actions;
        var folder = Path.GetDirectoryName(Path.Combine(view.Root, file.Path.Replace('/', Path.DirectorySeparatorChar))) ?? view.Root;
        return Menu(
        [
            RepoUi.Item("Diff anzeigen", "file-text", () => _ = view.ShowFileDiffAsync(file, kind, sha)),
            kind == ChangeListKind.Unstaged ? RepoUi.Item("Stagen", "plus", () => _ = actions.StageAsync([file.Path])) : null,
            kind == ChangeListKind.Staged ? RepoUi.Item("Zurücknehmen", "minus", () => _ = actions.UnstageAsync([file.Path])) : null,
            kind == ChangeListKind.Conflicted ? RepoUi.Item("Konflikt lösen …", "edit", () => _ = actions.ResolveInEditorAsync(file.Path)) : null,
            kind == ChangeListKind.Conflicted ? RepoUi.Item("Ours nehmen", "chevron-left", () => _ = actions.ResolveWithAsync(file.Path, ConflictSide.Ours)) : null,
            kind == ChangeListKind.Conflicted ? RepoUi.Item("Theirs nehmen", "chevron-right", () => _ = actions.ResolveWithAsync(file.Path, ConflictSide.Theirs)) : null,
            kind == ChangeListKind.Conflicted ? RepoUi.Item("Als gelöst markieren", "check", () => _ = actions.MarkResolvedAsync(file.Path)) : null,
            RepoUi.Separator(),
            RepoUi.Item("Dateiverlauf", "clock", () => _ = view.ShowFileHistoryAsync(file.Path), file.Kind != FileChangeKind.Untracked),
            RepoUi.Item("Blame", "user", () => _ = view.ShowBlameAsync(file.Path, sha), file.Kind is not FileChangeKind.Untracked and not FileChangeKind.Deleted),
            RepoUi.Item("Im Ordner zeigen", "folder", () => Ui.OpenExternal(folder)),
            RepoUi.Item("Pfad kopieren", "copy", () => _ = actions.CopyAsync(file.Path)),
            kind == ChangeListKind.Unstaged ? RepoUi.Separator() : null,
            kind == ChangeListKind.Unstaged ? RepoUi.Item("Änderungen verwerfen …", "trash", () => _ = actions.DiscardAsync([file])) : null,
        ]);
    }

    /// <summary>A file of a commit, a stash or a comparison (below the graph or in its own tab): its diff beside, history, blame, folder, path.</summary>
    public static ContextMenu CommitFile(RepositoryView view, CommitInspector inspector, FileChange file)
    {
        var actions = view.Actions;
        var sha = inspector.Details.Sha ?? inspector.Details.Comparison?.To;
        var folder = Path.GetDirectoryName(Path.Combine(view.Root, file.Path.Replace('/', Path.DirectorySeparatorChar))) ?? view.Root;
        return Menu(
        [
            RepoUi.Item("Diff anzeigen", "file-text", () => _ = inspector.ShowFileAsync(file)),
            RepoUi.Separator(),
            RepoUi.Item("Dateiverlauf", "clock", () => _ = view.ShowFileHistoryAsync(file.Path)),
            RepoUi.Item("Blame", "user", () => _ = view.ShowBlameAsync(file.Path, sha), file.Kind != FileChangeKind.Deleted),
            RepoUi.Item("Im Ordner zeigen", "folder", () => Ui.OpenExternal(folder)),
            RepoUi.Item("Pfad kopieren", "copy", () => _ = actions.CopyAsync(file.Path)),
        ]);
    }

    /// <summary>
    /// A branch chip dragged onto another row: Merge X in Y, Rebase X auf Y, Y auf X zurücksetzen (Y: the branch dropped on, else the commit).
    /// What needs another branch checked out first does that (and says so).
    /// </summary>
    public static ContextMenu Drop(RepositoryView view, GraphRefLabel dragged, GraphEntry target, GraphRefLabel? targetLabel)
    {
        var actions = view.Actions;
        var current = view.CurrentBranch;
        var source = dragged.Kind == RefKind.RemoteBranch ? dragged.Name : dragged.Name;
        var targetSha = target.Commit?.Sha ?? target.Sha;
        var targetBranch = targetLabel is { Kind: RefKind.LocalBranch } ? targetLabel.Name
            : target.Refs.FirstOrDefault(label => label.Kind == RefKind.LocalBranch && label.IsCurrent)?.Name
              ?? target.Refs.FirstOrDefault(label => label.Kind == RefKind.LocalBranch)?.Name;
        var targetName = targetBranch ?? targetLabel?.Name ?? Short(targetSha);
        var draggedIsLocal = dragged.Kind == RefKind.LocalBranch;
        return Menu(
        [
            targetBranch is null ? null : RepoUi.Item(targetBranch == current ? $"„{source}“ in „{targetBranch}“ mergen" : $"„{source}“ in „{targetBranch}“ mergen (checkt „{targetBranch}“ aus)",
                "merge-cells", () => _ = MergeIntoAsync(view, source, targetBranch)),
            draggedIsLocal ? RepoUi.Item(dragged.Name == current ? $"„{source}“ auf „{targetName}“ rebasen" : $"„{source}“ auf „{targetName}“ rebasen (checkt „{source}“ aus)",
                "route", () => _ = RebaseOntoAsync(view, source, targetBranch ?? targetSha, targetName)) : null,
            targetBranch == current && current is not null
                ? RepoUi.Sub($"„{current}“ auf „{source}“ zurücksetzen", "restore",
                    RepoUi.Item("Soft", null, () => _ = actions.ResetAsync(source, ResetMode.Soft)),
                    RepoUi.Item("Mixed", null, () => _ = actions.ResetAsync(source, ResetMode.Mixed)),
                    RepoUi.Item("Hard …", null, () => _ = actions.ResetAsync(source, ResetMode.Hard)))
                : null,
            dragged.Name == current && targetBranch != current
                ? RepoUi.Sub($"„{current}“ auf „{targetName}“ zurücksetzen", "restore",
                    RepoUi.Item("Soft", null, () => _ = actions.ResetAsync(targetSha, ResetMode.Soft)),
                    RepoUi.Item("Mixed", null, () => _ = actions.ResetAsync(targetSha, ResetMode.Mixed)),
                    RepoUi.Item("Hard …", null, () => _ = actions.ResetAsync(targetSha, ResetMode.Hard)))
                : null,
        ]);
    }

    private static async Task MergeIntoAsync(RepositoryView view, string source, string target)
    {
        if (target != view.CurrentBranch && !await view.Actions.RunAsync($"Checkout von „{target}“", token => GitService.CheckoutAsync(view.Root, target, token)))
        {
            return;
        }

        await view.Actions.MergeAsync(source);
    }

    private static async Task RebaseOntoAsync(RepositoryView view, string branch, string onto, string ontoName)
    {
        if (branch != view.CurrentBranch && !await view.Actions.RunAsync($"Checkout von „{branch}“", token => GitService.CheckoutAsync(view.Root, branch, token)))
        {
            return;
        }

        await view.Actions.RebaseAsync(onto, ontoName);
    }

    private static string Trim(string text) => text.Length > 40 ? text[..39] + "…" : text;
}
