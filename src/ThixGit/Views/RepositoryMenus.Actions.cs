using Avalonia.Controls;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Dialogs;

namespace ThixGit.Views;

/// <summary>
/// Every action of one repository view, for the toolbar, the menus, the sidebar and the panels: it asks first where something is lost
/// (ConfirmDialog, German), opens the dialogs, runs the business layer (GitService, UndoService, HostingService) – network actions with the
/// progress line and Abbrechen –, shows errors in the view's message (GitException with git's words under "Details") and refreshes the view.
/// Never throws. The hooks (<see cref="Confirm"/>, <see cref="ShowDialog"/>, …) are per instance: tests answer them instead of a person.
/// </summary>
internal sealed class RepositoryActions
{
    private readonly RepositoryView _view;
    private CancellationTokenSource? _running;

    public RepositoryActions(RepositoryView view)
    {
        _view = view;
        Confirm = (title, message, confirmText, destructive) => ConfirmDialog.AskAsync(Ui.WindowOf(_view), title, message, confirmText, destructive);
        ShowDialog = async dialog =>
        {
            if (Ui.WindowOf(_view) is not { IsVisible: true } owner)
            {
                return false;
            }

            await dialog.ShowDialog(owner);
            return dialog.Accepted;
        };
        ResolveConflict = path => Ui.WindowOf(_view) is { } owner ? ConflictEditorDialog.ShowAsync(owner, Root, path) : Task.FromResult(false);
        PlanInteractiveRebase = baseSha => Ui.WindowOf(_view) is { } owner ? InteractiveRebaseDialog.ShowAsync(owner, Root, baseSha) : Task.FromResult(false);
        CopyText = text => Ui.CopyTextAsync(_view, text);
    }

    public string Root => _view.Root;

    /// <summary>Asks before something is lost: (title, message, confirm words, destructive) → yes.</summary>
    public Func<string, string, string, bool, Task<bool>> Confirm { get; set; }

    /// <summary>Shows a dialog over the window; true when it did its work.</summary>
    public Func<RepositoryDialog, Task<bool>> ShowDialog { get; set; }

    /// <summary>The conflict editor for one file (B3's ConflictEditorDialog); true = resolved.</summary>
    public Func<string, Task<bool>> ResolveConflict { get; set; }

    /// <summary>The interactive rebase from a commit (B3's InteractiveRebaseDialog); true = started.</summary>
    public Func<string, Task<bool>> PlanInteractiveRebase { get; set; }

    public Func<string, Task> CopyText { get; set; }

    /// <summary>A network action runs (the progress line shows it).</summary>
    public bool IsBusy => _running is not null;

    // ---- running ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs an action: errors into the message, never a crash; afterwards the view reads the repository again. A network action shows
    /// the progress line with Abbrechen and disables what would clash. False when it failed or was cancelled.
    /// </summary>
    public async Task<bool> RunAsync(string label, Func<CancellationToken, IProgress<GitProgress>?, Task> work, bool network = false)
    {
        if (network && _running is not null)
        {
            _view.Message.Show("Es läuft schon ein Vorgang – warte, bis er fertig ist, oder brich ihn ab.", InfoSeverity.Info);
            return false;
        }

        _view.Message.Hide();
        CancellationTokenSource? cancel = null;
        IProgress<GitProgress>? progress = null;
        if (network)
        {
            cancel = new CancellationTokenSource();
            _running = cancel;
            _view.SetBusy(true);
            _view.Toolbar.ShowProgress($"{label} …", null, cancellable: true);
            progress = new Progress<GitProgress>(report =>
            {
                if (_running == cancel)
                {
                    _view.Toolbar.ShowProgress($"{label} – {Phase(report.Phase)}{(report.Percent is { } percent ? $" {percent} %" : "")}", report.Percent, cancellable: true);
                }
            });
        }

        try
        {
            await work(cancel?.Token ?? CancellationToken.None, progress);
            return true;
        }
        catch (OperationCanceledException)
        {
            _view.Message.Show($"{label}: abgebrochen.", InfoSeverity.Info);
            return false;
        }
        catch (Exception exception)
        {
            _view.Message.ShowError(exception);
            return false;
        }
        finally
        {
            if (cancel is not null)
            {
                _running = null;
                cancel.Dispose();
                _view.Toolbar.HideProgress();
                _view.SetBusy(false);
            }

            await _view.RefreshAsync();
        }
    }

    public Task<bool> RunAsync(string label, Func<CancellationToken, Task> work) => RunAsync(label, (token, _) => work(token));

    /// <summary>A merge, rebase, cherry-pick, revert, pull …: conflicts are a result – the WIP row and the banner take over.</summary>
    public Task<bool> RunResultAsync(string label, Func<CancellationToken, IProgress<GitProgress>?, Task<GitOperationResult>> work, bool network = false) =>
        RunAsync(label, async (token, progress) => Report(label, await work(token, progress)), network);

    /// <summary>Cancels the running network action (the progress line's Abbrechen).</summary>
    public void Cancel() => _running?.Cancel();

    private void Report(string label, GitOperationResult result)
    {
        if (result.HasConflicts)
        {
            _view.SelectWorkInProgressAfterRefresh();
            _view.Message.Show($"{label}: Es gibt Konflikte. Lös sie rechts unter „Konflikte“, dann „Fortsetzen“ – oder brich ab.", InfoSeverity.Warning);
        }
        else if (!result.Success)
        {
            _view.SelectWorkInProgressAfterRefresh();
            _view.Message.Show($"{label} ist stehen geblieben – sieh dir die Arbeitskopie an, dann „Fortsetzen“ oder „Überspringen“.", InfoSeverity.Warning, result.Output);
        }
    }

    private static string Phase(string phase) => phase switch
    {
        "Receiving objects" => "Objekte empfangen",
        "Resolving deltas" => "Deltas auflösen",
        "Counting objects" => "Objekte zählen",
        "Compressing objects" => "Objekte komprimieren",
        "Writing objects" => "Objekte schreiben",
        "Enumerating objects" => "Objekte aufzählen",
        "Unpacking objects" => "Objekte entpacken",
        "Updating files" => "Dateien aktualisieren",
        "" => "läuft",
        _ => phase,
    };

    private static string Short(string sha) => sha.Length > 7 ? sha[..7] : sha;

    // ---- undo -------------------------------------------------------------------------------------------------------

    public Task UndoAsync() => RunAsync("Rückgängig", token => UndoService.UndoAsync(Root, token));

    public Task RedoAsync() => RunAsync("Wiederholen", token => UndoService.RedoAsync(Root, token));

    // ---- remotes ----------------------------------------------------------------------------------------------------

    public Task FetchAsync() => RunAsync("Abrufen", (token, progress) => GitService.FetchAsync(Root, null, prune: SettingsService.Get().PruneOnFetch, progress, token), network: true);

    public Task PullAsync(PullMode mode) => RunResultAsync(mode switch
    {
        PullMode.Rebase => "Pull (Rebase)",
        PullMode.FastForwardOnly => "Pull (Fast-Forward)",
        _ => "Pull",
    }, (token, progress) => GitService.PullAsync(Root, mode, progress, token), network: true);

    /// <summary>The toolbar's Push: straight to the upstream; without one the Push dialog (to set it).</summary>
    public async Task PushCurrentAsync()
    {
        var status = _view.Status;
        if (status?.Branch is not { } branch)
        {
            _view.Message.Show("Es ist kein Branch ausgecheckt (losgelöster HEAD) – erstelle zuerst einen Branch.", InfoSeverity.Info);
            return;
        }

        var local = _view.Refs.FirstOrDefault(item => item.Kind == RefKind.LocalBranch && item.Name == branch);
        await PushBranchAsync(branch, local?.Upstream ?? status.Upstream, showDialog: false);
    }

    /// <summary>Pushes a branch: with an upstream directly (unless <paramref name="showDialog"/>), else through the dialog.</summary>
    public async Task PushBranchAsync(string branch, string? upstream, bool showDialog)
    {
        var remotes = _view.Remotes.Select(remote => remote.Name).ToList();
        if (!showDialog && upstream is not null && remotes.OrderByDescending(name => name.Length).FirstOrDefault(name => upstream.StartsWith(name + "/", StringComparison.Ordinal)) is { } remote)
        {
            var remoteBranch = upstream[(remote.Length + 1)..];
            await PushAsync(new PushRequest(remote, branch, remoteBranch == branch ? null : remoteBranch));
            return;
        }

        var dialog = new PushDialog(Root, remotes, branch, upstream);
        if (!await ShowDialog(dialog) || dialog.Request is not { } request)
        {
            return;
        }

        if (request.ForceWithLease && !await Confirm("Erzwungen pushen?",
                $"„{branch}“ ersetzt den Branch „{request.RemoteBranch ?? branch}“ auf „{request.Remote}“. Commits, die nur dort liegen, gehen dort verloren.",
                "Erzwungen pushen", true))
        {
            return;
        }

        await PushAsync(request);
    }

    private Task PushAsync(PushRequest request) => RunAsync(request.ForceWithLease ? "Push (erzwungen)" : "Push", async (token, progress) =>
    {
        try
        {
            await GitService.PushAsync(Root, request, progress, token);
        }
        catch (GitException exception) when (exception.IsRejected)
        {
            _view.Message.Show("Der Push wurde abgelehnt: Auf dem Remote gibt es Commits, die du noch nicht hast. Hol sie zuerst (Pull) – oder pushe "
                               + "über „Push …“ im Menü des Branches erzwungen.", InfoSeverity.Warning, exception.Details);
        }
    }, network: true);

    public Task PushTagAsync(string remote, string tag) =>
        RunAsync($"Tag „{tag}“ pushen", (token, progress) => GitService.PushTagAsync(Root, remote, tag, progress, token), network: true);

    // ---- branches, tags, commits --------------------------------------------------------------------------------------

    public Task CheckoutAsync(string target, string? display = null) =>
        RunAsync($"Checkout von „{display ?? target}“", token => GitService.CheckoutAsync(Root, target, token));

    public async Task CreateBranchAsync(string startPoint, string startLabel)
    {
        var dialog = new BranchDialog(Root, startPoint, startLabel, _view.Refs.Where(item => item.Kind == RefKind.LocalBranch).Select(item => item.Name));
        if (await ShowDialog(dialog))
        {
            await _view.RefreshAsync();
        }
    }

    public async Task CreateTagAsync(string sha, string label)
    {
        var dialog = new TagDialog(Root, sha, label, _view.Remotes.Select(remote => remote.Name).ToList());
        if (!await ShowDialog(dialog))
        {
            return;
        }

        if (dialog.PushRemote is { } remote && dialog.CreatedName is { } tag)
        {
            await PushTagAsync(remote, tag);
            return;
        }

        await _view.RefreshAsync();
    }

    public async Task RenameBranchAsync(string branch)
    {
        if (await ShowDialog(new RenameBranchDialog(Root, branch)))
        {
            await _view.RefreshAsync();
        }
    }

    public Task SetUpstreamAsync(string branch, string? upstream) =>
        RunAsync(upstream is null ? "Upstream entfernen" : "Upstream setzen", token => GitService.SetUpstreamAsync(Root, branch, upstream, token));

    public async Task DeleteBranchAsync(string branch)
    {
        if (!await Confirm("Branch löschen?", $"Der lokale Branch „{branch}“ wird gelöscht. „Rückgängig“ stellt ihn wieder her.", "Löschen", true))
        {
            return;
        }

        var notMerged = false;
        await RunAsync($"Branch „{branch}“ löschen", async token =>
        {
            try
            {
                await GitService.DeleteBranchAsync(Root, branch, force: false, token);
            }
            catch (BusinessException exception) when (exception.Message.Contains("erzwungen", StringComparison.Ordinal))
            {
                notMerged = true;
            }
        });
        if (notMerged && await Confirm("Trotzdem löschen?",
                $"„{branch}“ ist nicht vollständig zusammengeführt: Seine Commits sind auf keinem anderen Branch. Gelöscht findest du sie nur noch über „Rückgängig“ oder das Reflog.",
                "Trotzdem löschen", true))
        {
            await RunAsync($"Branch „{branch}“ löschen", token => GitService.DeleteBranchAsync(Root, branch, force: true, token));
        }
    }

    public async Task DeleteRemoteBranchAsync(string remote, string branch)
    {
        if (await Confirm("Branch auf dem Remote löschen?",
                $"„{remote}/{branch}“ wird auf dem Server gelöscht – für alle, die mit „{remote}“ arbeiten. Das kann ThixGit nicht rückgängig machen.",
                "Auf dem Remote löschen", true))
        {
            await RunAsync($"„{remote}/{branch}“ löschen", (token, _) => GitService.DeleteRemoteBranchAsync(Root, remote, branch, token), network: true);
        }
    }

    public async Task DeleteTagAsync(string tag)
    {
        if (await Confirm("Tag löschen?", $"Der lokale Tag „{tag}“ wird gelöscht. Auf Remotes bleibt er, bis du ihn dort löschst.", "Löschen", true))
        {
            await RunAsync($"Tag „{tag}“ löschen", token => GitService.DeleteTagAsync(Root, tag, token));
        }
    }

    public async Task DeleteRemoteTagAsync(string remote, string tag)
    {
        if (await Confirm("Tag auf dem Remote löschen?", $"Der Tag „{tag}“ wird auf „{remote}“ gelöscht. Das kann ThixGit nicht rückgängig machen.", "Auf dem Remote löschen", true))
        {
            await RunAsync($"Tag „{tag}“ auf „{remote}“ löschen", (token, _) => GitService.DeleteRemoteTagAsync(Root, remote, tag, token), network: true);
        }
    }

    public Task MergeAsync(string source) =>
        RunResultAsync($"Merge von „{source}“", (token, _) => GitService.MergeAsync(Root, new MergeRequest(source), token));

    public Task RebaseAsync(string onto, string display) =>
        RunResultAsync($"Rebase auf „{display}“", (token, _) => GitService.RebaseAsync(Root, onto, token));

    public Task CherryPickAsync(string sha) => RunResultAsync($"Cherry-Pick von {Short(sha)}", (token, _) => GitService.CherryPickAsync(Root, sha, token));

    public Task RevertAsync(string sha) => RunResultAsync($"Revert von {Short(sha)}", (token, _) => GitService.RevertAsync(Root, sha, token));

    public async Task InteractiveRebaseAsync(string baseSha)
    {
        try
        {
            await PlanInteractiveRebase(baseSha);
        }
        catch (Exception exception)
        {
            _view.Message.ShowError(exception);
        }

        await _view.RefreshAsync();
    }

    /// <summary>Resets the current branch; Hard asks first (uncommitted work is lost for good).</summary>
    public async Task ResetAsync(string sha, ResetMode mode)
    {
        if (mode == ResetMode.Hard && !await Confirm("Hart zurücksetzen?",
                $"Branch und Arbeitskopie springen auf {Short(sha)} zurück. Nicht committete Änderungen gehen endgültig verloren – die Commits danach holt „Rückgängig“ zurück.",
                "Hart zurücksetzen", true))
        {
            return;
        }

        var name = mode switch { ResetMode.Soft => "Soft", ResetMode.Hard => "Hard", ResetMode.Keep => "Keep", _ => "Mixed" };
        await RunAsync($"Zurücksetzen ({name}) auf {Short(sha)}", token => GitService.ResetAsync(Root, sha, mode, token));
    }

    public async Task ResetWithDialogAsync(string sha, string label)
    {
        var dialog = new ResetDialog(Root, sha, label, _view.Status?.Branch);
        if (await ShowDialog(dialog))
        {
            await ResetAsync(sha, dialog.Mode);
        }
    }

    public async Task CompareWithHeadAsync(string sha)
    {
        try
        {
            var files = await GitService.CompareAsync(Root, sha, "HEAD");
            _view.ShowComparison(sha, "HEAD", files);
        }
        catch (Exception exception)
        {
            _view.Message.ShowError(exception);
        }
    }

    public async Task CopyAsync(string text)
    {
        try
        {
            await CopyText(text);
        }
        catch (Exception exception)
        {
            Log.Warning($"Copy failed: {exception.Message}");
        }
    }

    // ---- pull requests ------------------------------------------------------------------------------------------------

    public async Task CreatePullRequestAsync(string branch)
    {
        if (_view.Hosted is not { } hosted)
        {
            _view.Message.Show("Für dieses Remote ist kein Konto eingerichtet (Konten › Konto hinzufügen).", InfoSeverity.Info);
            return;
        }

        var branches = _view.Refs.Where(item => item.Kind == RefKind.RemoteBranch && item.Remote == "origin")
            .Select(item => item.Name["origin/".Length..]).Where(name => name != "HEAD").Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (!branches.Contains(branch))
        {
            branches.Insert(0, branch);
        }

        var target = _view.Record?.DefaultBranch is { Length: > 0 } defaultBranch ? defaultBranch : branches.Contains("main") ? "main" : branches.Contains("master") ? "master" : branches.FirstOrDefault(name => name != branch) ?? "main";
        if (!branches.Contains(target))
        {
            branches.Add(target);
        }

        var title = _view.Refs.FirstOrDefault(item => item.Kind == RefKind.LocalBranch && item.Name == branch) is { } local
            && _view.Commits.FirstOrDefault(commit => commit.Sha == local.TargetSha) is { } tip ? tip.Subject : branch;
        var dialog = new PullRequestDialog(Root, hosted, branches, branch, target, title);
        if (await ShowDialog(dialog) && dialog.Created is { } created)
        {
            _view.Message.Show($"Pull Request #{created.Number} ist angelegt und im Browser geöffnet.", InfoSeverity.Success);
            await _view.ReloadPullRequestsAsync();
        }
    }

    public void OpenPullRequest(PullRequestInfo pull) => Ui.OpenExternal(pull.WebUrl);

    // ---- stashes ------------------------------------------------------------------------------------------------------

    public async Task StashAsync()
    {
        var status = _view.Status;
        if (status is null || status.IsClean)
        {
            _view.Message.Show("Es gibt nichts zu stashen – die Arbeitskopie ist sauber.", InfoSeverity.Info);
            return;
        }

        if (await ShowDialog(new StashDialog(Root, status.Staged.Count + status.Unstaged.Count)))
        {
            await _view.RefreshAsync();
        }
    }

    public Task ApplyStashAsync(int index, bool pop) =>
        RunResultAsync(pop ? $"Pop von stash@{{{index}}}" : $"stash@{{{index}}} anwenden", (token, _) => GitService.StashApplyAsync(Root, index, pop, token));

    public async Task DropStashAsync(int index, string message)
    {
        if (await Confirm("Stash löschen?", $"„{RefsSidebar.StashText(message)}“ (stash@{{{index}}}) wird gelöscht. Seine Änderungen sind danach weg.", "Löschen", true))
        {
            await RunAsync($"stash@{{{index}}} löschen", token => GitService.StashDropAsync(Root, index, token));
        }
    }

    // ---- working tree -------------------------------------------------------------------------------------------------

    public Task StageAsync(IReadOnlyList<string> paths) => RunAsync("Stagen", token => GitService.StageAsync(Root, paths, token));

    public Task UnstageAsync(IReadOnlyList<string> paths) => RunAsync("Zurücknehmen", token => GitService.UnstageAsync(Root, paths, token));

    public Task StageAllAsync() => RunAsync("Alle stagen", token => GitService.StageAllAsync(Root, token));

    public Task UnstageAllAsync() => RunAsync("Alle zurücknehmen", token => GitService.UnstageAllAsync(Root, token));

    public async Task DiscardAsync(IReadOnlyList<FileChange> files)
    {
        if (files.Count == 0)
        {
            return;
        }

        var untracked = files.Count(file => file.Kind == FileChangeKind.Untracked);
        var what = files.Count == 1 ? $"„{files[0].Path}“" : $"{files.Count} Dateien";
        var message = untracked == files.Count
            ? $"{what} {(files.Count == 1 ? "ist neu und wird" : "sind neu und werden")} gelöscht. Das kann nicht rückgängig gemacht werden."
            : $"Die Änderungen an {what} gehen verloren{(untracked > 0 ? ", neue Dateien werden gelöscht" : "")}. Das kann nicht rückgängig gemacht werden.";
        if (await Confirm("Änderungen verwerfen?", message, "Verwerfen", true))
        {
            await RunAsync("Verwerfen", token => GitService.DiscardAsync(Root, files.Select(file => file.Path).ToList(), token));
        }
    }

    public async Task<bool> CommitAsync(CommitRequest request)
    {
        var committed = await RunAsync(request.Amend ? "Amend" : "Commit", token => GitService.CreateCommitAsync(Root, request, token));
        if (committed)
        {
            _view.StagingPanel.ClearMessage();
        }

        return committed;
    }

    // ---- operations in progress, conflicts ----------------------------------------------------------------------------

    public Task ContinueAsync() => RunResultAsync("Fortsetzen", (token, _) => GitService.ContinueAsync(Root, token));

    public Task SkipAsync() => RunResultAsync("Überspringen", (token, _) => GitService.SkipAsync(Root, token));

    public async Task AbortAsync()
    {
        if (await Confirm("Vorgang abbrechen?", "Der Merge / das Rebase wird abgebrochen: Alles springt auf den Stand davor zurück, schon gelöste Konflikte gehen verloren.", "Abbrechen", true))
        {
            await RunAsync("Abbrechen", token => GitService.AbortAsync(Root, token));
        }
    }

    public Task ResolveWithAsync(string path, ConflictSide side) =>
        RunAsync(side == ConflictSide.Ours ? "Ours nehmen" : "Theirs nehmen", token => GitService.ResolveWithAsync(Root, path, side, token));

    public Task MarkResolvedAsync(string path) => RunAsync("Als gelöst markieren", token => GitService.MarkResolvedAsync(Root, path, token));

    public async Task ResolveInEditorAsync(string path)
    {
        try
        {
            await ResolveConflict(path);
        }
        catch (Exception exception)
        {
            _view.Message.ShowError(exception);
        }

        await _view.RefreshAsync();
    }

    // ---- worktrees, submodules ----------------------------------------------------------------------------------------

    public async Task RemoveWorktreeAsync(string folder)
    {
        if (await Confirm("Worktree entfernen?", $"Die Arbeitskopie „{folder}“ wird entfernt (der Ordner wird gelöscht). Ihr Branch bleibt.", "Entfernen", true))
        {
            await RunAsync("Worktree entfernen", token => GitService.RemoveWorktreeAsync(Root, folder, force: false, token));
        }
    }

    public Task UpdateSubmodulesAsync() =>
        RunAsync("Submodule aktualisieren", (token, progress) => GitService.UpdateSubmodulesAsync(Root, progress, token), network: true);
}
