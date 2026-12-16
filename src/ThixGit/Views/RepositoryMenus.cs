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
        var label = F("{0} „{1}“", "{0} “{1}”", Short(commit.Sha), Trim(commit.Subject));
        var isHead = commit.Sha == view.Status?.HeadSha;
        return Menu(
        [
            RepoUi.Item(T("Checkout (losgelöster HEAD)", "Check out (detached HEAD)"), "login", () => _ = actions.CheckoutAsync(commit.Sha, Short(commit.Sha)), !isHead),
            RepoUi.Item(T("Branch hier erstellen …", "Create branch here…"), "git", () => _ = actions.CreateBranchAsync(commit.Sha, label)),
            RepoUi.Item(T("Tag hier erstellen …", "Create tag here…"), "tag", () => _ = actions.CreateTagAsync(commit.Sha, label)),
            RepoUi.Separator(),
            RepoUi.Item(T("Cherry-Pick", "Cherry-pick"), "copy", () => _ = actions.CherryPickAsync(commit.Sha), !isHead),
            RepoUi.Item("Revert", "undo", () => _ = actions.RevertAsync(commit.Sha)),
            current is null ? null : RepoUi.Item(F("In „{0}“ mergen", "Merge into “{0}”", current), "merge-cells", () => _ = actions.MergeAsync(commit.Sha), !isHead),
            current is null ? null : RepoUi.Item(F("„{0}“ hierauf rebasen", "Rebase “{0}” onto this", current), "route", () => _ = actions.RebaseAsync(commit.Sha, Short(commit.Sha)), !isHead),
            RepoUi.Item(T("Interaktives Rebase ab hier …", "Interactive rebase from here…"), "list-ordered", () => _ = actions.InteractiveRebaseAsync(commit.Sha), !isHead),
            RepoUi.Separator(),
            RepoUi.Sub(current is null ? T("HEAD auf diesen Commit zurücksetzen", "Reset HEAD to this commit") : F("„{0}“ auf diesen Commit zurücksetzen", "Reset “{0}” to this commit", current), "restore",
                RepoUi.Item(T("Soft – Änderungen bleiben gestaged", "Soft – changes stay staged"), null, () => _ = actions.ResetAsync(commit.Sha, ResetMode.Soft)),
                RepoUi.Item(T("Mixed – Änderungen bleiben in der Arbeitskopie", "Mixed – changes stay in the working tree"), null, () => _ = actions.ResetAsync(commit.Sha, ResetMode.Mixed)),
                RepoUi.Item(T("Hard – Änderungen verwerfen …", "Hard – discard changes…"), null, () => _ = actions.ResetAsync(commit.Sha, ResetMode.Hard)),
                RepoUi.Separator(),
                RepoUi.Item(T("Erklärt …", "Explained…"), "help-circle", () => _ = actions.ResetWithDialogAsync(commit.Sha, label))),
            RepoUi.Item(T("Mit HEAD vergleichen", "Compare with HEAD"), "columns", () => _ = actions.CompareWithHeadAsync(commit.Sha), !isHead),
            RepoUi.Item(T("In neuem Tab öffnen", "Open in new tab"), "external", () => _ = view.OpenCommitTabAsync(commit.Sha)),
            RepoUi.Separator(),
            RepoUi.Item(T("SHA kopieren", "Copy SHA"), "copy", () => _ = actions.CopyAsync(commit.Sha)),
            RepoUi.Item(T("Nachricht kopieren", "Copy message"), "clipboard", () => _ = actions.CopyAsync(string.IsNullOrWhiteSpace(commit.Body) ? commit.Subject : $"{commit.Subject}\n\n{commit.Body.Trim()}")),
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
            RepoUi.Item(T("Alle stagen", "Stage all"), "plus", () => _ = actions.StageAllAsync(), unstaged.Count > 0),
            RepoUi.Item(T("Alle zurücknehmen", "Unstage all"), "minus", () => _ = actions.UnstageAllAsync(), status?.Staged.Count > 0),
            RepoUi.Item(T("Stashen …", "Stash…"), "archive", () => _ = actions.StashAsync(), status is { IsClean: false }),
            RepoUi.Separator(),
            RepoUi.Item(status?.Staged.Count > 0 ? T("Alle Änderungen verwerfen (auch gestagte) …", "Discard all changes (staged too)…") : T("Alle Änderungen verwerfen …", "Discard all changes…"), "trash", () => _ = actions.DiscardAllAsync(),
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
            upstreamItems.Add(RepoUi.Item(T("Upstream entfernen", "Remove upstream"), "x", () => _ = actions.SetUpstreamAsync(branch.Name, null)));
        }

        if (upstreamItems.Count == 0)
        {
            upstreamItems.Add(RepoUi.Item(T("Keine Remote-Branches", "No remote branches"), null, null, enabled: false));
        }

        return Menu(
        [
            RepoUi.Item(F("„{0}“ auschecken", "Check out “{0}”", branch.Name), "login", () => _ = actions.CheckoutAsync(branch.Name), !isCurrent),
            isCurrent && branch.Upstream is not null ? RepoUi.Item("Pull", "download", () => _ = actions.PullAsync(SettingsService.Get().PullMode)) : null,
            isCurrent && branch.Upstream is not null ? RepoUi.Item(T("Pull (nur Fast-Forward)", "Pull (fast-forward only)"), "download", () => _ = actions.PullAsync(PullMode.FastForwardOnly)) : null,
            RepoUi.Item("Push", "upload", () => _ = actions.PushBranchAsync(branch.Name, branch.Upstream, showDialog: false), view.Remotes.Count > 0 && !AccessPolicy.IsNetworkDisabled),
            RepoUi.Item(T("Push …", "Push…"), "upload", () => _ = actions.PushBranchAsync(branch.Name, branch.Upstream, showDialog: true), view.Remotes.Count > 0 && !AccessPolicy.IsNetworkDisabled),
            RepoUi.Separator(),
            current is null || isCurrent ? null : RepoUi.Item(F("In „{0}“ mergen", "Merge into “{0}”", current), "merge-cells", () => _ = actions.MergeAsync(branch.Name)),
            current is null || isCurrent ? null : RepoUi.Item(F("„{0}“ auf „{1}“ rebasen", "Rebase “{0}” onto “{1}”", current, branch.Name), "route", () => _ = actions.RebaseAsync(branch.Name, branch.Name)),
            RepoUi.Item(T("Branch hier erstellen …", "Create branch here…"), "git", () => _ = actions.CreateBranchAsync(branch.Name, F("„{0}“", "“{0}”", branch.Name))),
            RepoUi.Item(T("Umbenennen …", "Rename…"), "edit", () => _ = actions.RenameBranchAsync(branch.Name), !AccessPolicy.IsBranchProtected(branch.Name)),
            RepoUi.Sub(T("Upstream setzen", "Set upstream"), "link", [.. upstreamItems]),
            view.Hosted is null ? null : RepoUi.Item(T("Pull Request erstellen …", "Create pull request…"), "share", () => _ = actions.CreatePullRequestAsync(branch.Name)),
            RepoUi.Separator(),
            RepoUi.Item(T("Name kopieren", "Copy name"), "copy", () => _ = actions.CopyAsync(branch.Name)),
            RepoUi.Separator(),
            RepoUi.Item(T("Löschen …", "Delete…"), "trash", () => _ = actions.DeleteBranchAsync(branch.Name), !isCurrent && !AccessPolicy.IsBranchProtected(branch.Name)),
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
            RepoUi.Item(F("„{0}“ auschecken (lokaler Branch)", "Check out “{0}” (local branch)", name), "login", () => _ = actions.CheckoutAsync(branch.Name)),
            current is null ? null : RepoUi.Item(F("In „{0}“ mergen", "Merge into “{0}”", current), "merge-cells", () => _ = actions.MergeAsync(branch.Name)),
            current is null ? null : RepoUi.Item(F("„{0}“ auf „{1}“ rebasen", "Rebase “{0}” onto “{1}”", current, branch.Name), "route", () => _ = actions.RebaseAsync(branch.Name, branch.Name)),
            RepoUi.Item(T("Branch hier erstellen …", "Create branch here…"), "git", () => _ = actions.CreateBranchAsync(branch.Name, F("„{0}“", "“{0}”", branch.Name))),
            view.Hosted is null ? null : RepoUi.Item(T("Pull Request erstellen …", "Create pull request…"), "share", () => _ = actions.CreatePullRequestAsync(name)),
            RepoUi.Separator(),
            RepoUi.Item(T("Name kopieren", "Copy name"), "copy", () => _ = actions.CopyAsync(branch.Name)),
            RepoUi.Separator(),
            RepoUi.Item(T("Auf dem Remote löschen …", "Delete on the remote…"), "trash", () => _ = actions.DeleteRemoteBranchAsync(remote, name),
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
            RepoUi.Item(F("„{0}“ auschecken (losgelöster HEAD)", "Check out “{0}” (detached HEAD)", tag.Name), "login", () => _ = actions.CheckoutAsync(tag.Name)),
            RepoUi.Item(T("Branch hier erstellen …", "Create branch here…"), "git", () => _ = actions.CreateBranchAsync(tag.Name, F("„{0}“", "“{0}”", tag.Name))),
            remotes.Count == 1
                ? RepoUi.Item(F("Nach „{0}“ pushen", "Push to “{0}”", remotes[0]), "upload", () => _ = actions.PushTagAsync(remotes[0], tag.Name), network)
                : RepoUi.Sub(T("Pushen", "Push"), "upload", [.. remotes.Select(remote => (Control)RepoUi.Item(remote, null, () => _ = actions.PushTagAsync(remote, tag.Name), network))]),
            RepoUi.Separator(),
            RepoUi.Item(T("Name kopieren", "Copy name"), "copy", () => _ = actions.CopyAsync(tag.Name)),
            RepoUi.Separator(),
            RepoUi.Item(T("Löschen …", "Delete…"), "trash", () => _ = actions.DeleteTagAsync(tag.Name)),
            remotes.Count == 1
                ? RepoUi.Item(F("Auf „{0}“ löschen …", "Delete on “{0}”…", remotes[0]), "trash", () => _ = actions.DeleteRemoteTagAsync(remotes[0], tag.Name), network)
                : RepoUi.Sub(T("Auf dem Remote löschen", "Delete on the remote"), "trash", [.. remotes.Select(remote => (Control)RepoUi.Item(remote, null, () => _ = actions.DeleteRemoteTagAsync(remote, tag.Name), network))]),
        ]);
    }

    public static ContextMenu Stash(RepositoryView view, StashInfo stash)
    {
        var actions = view.Actions;
        return Menu(
        [
            RepoUi.Item(T("Anwenden", "Apply"), "check", () => _ = actions.ApplyStashAsync(stash, pop: false)),
            RepoUi.Item(T("Pop (anwenden und löschen)", "Pop (apply and delete)"), "folder-open", () => _ = actions.ApplyStashAsync(stash, pop: true)),
            RepoUi.Item(T("In neuem Tab öffnen", "Open in new tab"), "external", () => _ = view.ShowStashAsync(stash)),
            RepoUi.Separator(),
            RepoUi.Item(T("Löschen …", "Delete…"), "trash", () => _ = actions.DropStashAsync(stash)),
        ]);
    }

    public static ContextMenu PullRequest(RepositoryView view, PullRequestInfo pull)
    {
        var actions = view.Actions;
        var local = view.Refs.FirstOrDefault(item => item.Kind == RefKind.LocalBranch && item.Name == pull.SourceBranch);
        var remote = view.Refs.FirstOrDefault(item => item.Kind == RefKind.RemoteBranch && item.Name == $"origin/{pull.SourceBranch}");
        return Menu(
        [
            RepoUi.Item(T("Im Browser öffnen", "Open in browser"), "external", () => actions.OpenPullRequest(pull)),
            local is not null || remote is not null
                ? RepoUi.Item(F("„{0}“ auschecken", "Check out “{0}”", pull.SourceBranch), "login", () => _ = actions.CheckoutAsync(local?.Name ?? remote!.Name), local?.IsCurrent != true)
                : null,
            RepoUi.Item(T("Adresse kopieren", "Copy address"), "copy", () => _ = actions.CopyAsync(pull.WebUrl)),
        ]);
    }

    public static ContextMenu Worktree(RepositoryView view, WorktreeInfo worktree)
    {
        var actions = view.Actions;
        return Menu(
        [
            RepoUi.Item(T("Öffnen", "Open"), "folder-open", () => view.OpenRepository(worktree.Path), !worktree.IsCurrent),
            RepoUi.Item(T("Im Ordner zeigen", "Show in folder"), "folder", () => Ui.OpenExternal(worktree.Path)),
            RepoUi.Item(T("Pfad kopieren", "Copy path"), "copy", () => _ = actions.CopyAsync(worktree.Path)),
            RepoUi.Separator(),
            RepoUi.Item(T("Entfernen …", "Remove…"), "trash", () => _ = actions.RemoveWorktreeAsync(worktree.Path), !worktree.IsMain && !worktree.IsCurrent),
        ]);
    }

    public static ContextMenu Submodule(RepositoryView view, SubmoduleInfo module)
    {
        var actions = view.Actions;
        var folder = Path.Combine(view.Root, module.Path.Replace('/', Path.DirectorySeparatorChar));
        return Menu(
        [
            RepoUi.Item(T("Öffnen", "Open"), "folder-open", () => view.OpenRepository(folder), module.State != SubmoduleState.NotInitialized),
            RepoUi.Item(T("Alle Submodule aktualisieren", "Update all submodules"), "refresh", () => _ = actions.UpdateSubmodulesAsync(), !AccessPolicy.IsNetworkDisabled),
            RepoUi.Item(T("Adresse kopieren", "Copy address"), "copy", () => _ = actions.CopyAsync(module.Url)),
        ]);
    }

    /// <summary>A file in the staging panel (Unstaged / Staged / Conflicted) or of a commit (Commit).</summary>
    public static ContextMenu File(RepositoryView view, FileChange file, ChangeListKind kind, string? sha)
    {
        var actions = view.Actions;
        var folder = Path.GetDirectoryName(Path.Combine(view.Root, file.Path.Replace('/', Path.DirectorySeparatorChar))) ?? view.Root;
        return Menu(
        [
            RepoUi.Item(T("Diff anzeigen", "Show diff"), "file-text", () => _ = view.ShowFileDiffAsync(file, kind, sha)),
            kind == ChangeListKind.Unstaged ? RepoUi.Item(T("Stagen", "Stage"), "plus", () => _ = actions.StageAsync([file.Path])) : null,
            kind == ChangeListKind.Staged ? RepoUi.Item(T("Zurücknehmen", "Unstage"), "minus", () => _ = actions.UnstageAsync([file.Path])) : null,
            kind == ChangeListKind.Conflicted ? RepoUi.Item(T("Konflikt lösen …", "Resolve conflict…"), "edit", () => _ = actions.ResolveInEditorAsync(file.Path)) : null,
            kind == ChangeListKind.Conflicted ? RepoUi.Item(T("Ours nehmen", "Take ours"), "chevron-left", () => _ = actions.ResolveWithAsync(file.Path, ConflictSide.Ours)) : null,
            kind == ChangeListKind.Conflicted ? RepoUi.Item(T("Theirs nehmen", "Take theirs"), "chevron-right", () => _ = actions.ResolveWithAsync(file.Path, ConflictSide.Theirs)) : null,
            kind == ChangeListKind.Conflicted ? RepoUi.Item(T("Als gelöst markieren", "Mark as resolved"), "check", () => _ = actions.MarkResolvedAsync(file.Path)) : null,
            RepoUi.Separator(),
            RepoUi.Item(T("Dateiverlauf", "File history"), "clock", () => _ = view.ShowFileHistoryAsync(file.Path), file.Kind != FileChangeKind.Untracked),
            RepoUi.Item("Blame", "user", () => _ = view.ShowBlameAsync(file.Path, sha), file.Kind is not FileChangeKind.Untracked and not FileChangeKind.Deleted),
            RepoUi.Item(T("Im Ordner zeigen", "Show in folder"), "folder", () => Ui.OpenExternal(folder)),
            RepoUi.Item(T("Pfad kopieren", "Copy path"), "copy", () => _ = actions.CopyAsync(file.Path)),
            kind == ChangeListKind.Unstaged ? RepoUi.Separator() : null,
            kind == ChangeListKind.Unstaged ? RepoUi.Item(T("Änderungen verwerfen …", "Discard changes…"), "trash", () => _ = actions.DiscardAsync([file])) : null,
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
            RepoUi.Item(T("Diff anzeigen", "Show diff"), "file-text", () => _ = inspector.ShowFileAsync(file)),
            RepoUi.Separator(),
            RepoUi.Item(T("Dateiverlauf", "File history"), "clock", () => _ = view.ShowFileHistoryAsync(file.Path)),
            RepoUi.Item("Blame", "user", () => _ = view.ShowBlameAsync(file.Path, sha), file.Kind != FileChangeKind.Deleted),
            RepoUi.Item(T("Im Ordner zeigen", "Show in folder"), "folder", () => Ui.OpenExternal(folder)),
            RepoUi.Item(T("Pfad kopieren", "Copy path"), "copy", () => _ = actions.CopyAsync(file.Path)),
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
            targetBranch is null ? null : RepoUi.Item(targetBranch == current ? F("„{0}“ in „{1}“ mergen", "Merge “{0}” into “{1}”", source, targetBranch) : F("„{0}“ in „{1}“ mergen (checkt „{1}“ aus)", "Merge “{0}” into “{1}” (checks out “{1}”)", source, targetBranch),
                "merge-cells", () => _ = MergeIntoAsync(view, source, targetBranch)),
            draggedIsLocal ? RepoUi.Item(dragged.Name == current ? F("„{0}“ auf „{1}“ rebasen", "Rebase “{0}” onto “{1}”", source, targetName) : F("„{0}“ auf „{1}“ rebasen (checkt „{0}“ aus)", "Rebase “{0}” onto “{1}” (checks out “{0}”)", source, targetName),
                "route", () => _ = RebaseOntoAsync(view, source, targetBranch ?? targetSha, targetName)) : null,
            targetBranch == current && current is not null
                ? RepoUi.Sub(F("„{0}“ auf „{1}“ zurücksetzen", "Reset “{0}” to “{1}”", current, source), "restore",
                    RepoUi.Item("Soft", null, () => _ = actions.ResetAsync(source, ResetMode.Soft)),
                    RepoUi.Item("Mixed", null, () => _ = actions.ResetAsync(source, ResetMode.Mixed)),
                    RepoUi.Item(T("Hard …", "Hard…"), null, () => _ = actions.ResetAsync(source, ResetMode.Hard)))
                : null,
            dragged.Name == current && targetBranch != current
                ? RepoUi.Sub(F("„{0}“ auf „{1}“ zurücksetzen", "Reset “{0}” to “{1}”", current, targetName), "restore",
                    RepoUi.Item("Soft", null, () => _ = actions.ResetAsync(targetSha, ResetMode.Soft)),
                    RepoUi.Item("Mixed", null, () => _ = actions.ResetAsync(targetSha, ResetMode.Mixed)),
                    RepoUi.Item(T("Hard …", "Hard…"), null, () => _ = actions.ResetAsync(targetSha, ResetMode.Hard)))
                : null,
        ]);
    }

    private static async Task MergeIntoAsync(RepositoryView view, string source, string target)
    {
        if (target != view.CurrentBranch && !await view.Actions.RunAsync(F("Checkout von „{0}“", "Checkout of “{0}”", target), token => GitService.CheckoutAsync(view.Root, target, token)))
        {
            return;
        }

        await view.Actions.MergeAsync(source);
    }

    private static async Task RebaseOntoAsync(RepositoryView view, string branch, string onto, string ontoName)
    {
        if (branch != view.CurrentBranch && !await view.Actions.RunAsync(F("Checkout von „{0}“", "Checkout of “{0}”", branch), token => GitService.CheckoutAsync(view.Root, branch, token)))
        {
            return;
        }

        await view.Actions.RebaseAsync(onto, ontoName);
    }

    private static string Trim(string text) => text.Length > 40 ? text[..39] + "…" : text;
}
