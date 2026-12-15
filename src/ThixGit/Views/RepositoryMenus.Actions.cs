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
/// Every git write of the view goes through ONE queue (<see cref="SerializeAsync"/>: the actions, the dialogs, the DiffPane's partial
/// staging) and keeps the background fetch out of the repository meanwhile (<see cref="AutoFetchService.EnterBusyAsync"/>). Never throws. The hooks (<see cref="Confirm"/>, <see cref="ShowDialog"/>, …) are per instance: tests answer them instead of a person.
/// </summary>
internal sealed class RepositoryActions
{
    private readonly RepositoryView _view;

    /// <summary>The queue of the view's writes: one git write at a time.</summary>
    private readonly SemaphoreSlim _writes = new(1, 1);
    private CancellationTokenSource? _running;
    private bool _canCancel = true;
    private int _pendingWrites;
    private bool _committing;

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

    /// <summary>A write runs or waits for its turn (commit, the banner, Rückgängig / Wiederholen are disabled meanwhile).</summary>
    public bool IsWriting => _pendingWrites > 0;

    // ---- running ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs one git write in the view's queue: waits for the writes before it, then for a background fetch of the repository that already
    /// runs, and keeps the next background fetch away until it ends. Exceptions go to the caller.
    /// </summary>
    public async Task SerializeAsync(Func<Task> work, CancellationToken cancellationToken = default)
    {
        BeginWrite();
        var entered = false;
        IDisposable? busy = null;
        try
        {
            await _writes.WaitAsync(cancellationToken);
            entered = true;
            busy = await AutoFetchService.EnterBusyAsync(Root, cancellationToken);
            await work();
        }
        finally
        {
            busy?.Dispose();
            if (entered)
            {
                _writes.Release();
                _view.NoteWriteEnded();
            }

            EndWrite();
        }
    }

    private void BeginWrite()
    {
        if (++_pendingWrites == 1)
        {
            _view.SetWriting(true);
        }
    }

    private void EndWrite()
    {
        if (--_pendingWrites == 0)
        {
            _view.SetWriting(false);
        }
    }

    /// <summary>
    /// A dialog that writes itself (branch, tag, rename, stash, the conflict editor, the interactive rebase): it holds the queue while it is
    /// open. While another write runs it does not open – the message says why.
    /// </summary>
    private async Task<bool> ExclusiveAsync(Func<Task<bool>> dialog)
    {
        if (IsWriting)
        {
            _view.Message.Show("Es läuft schon ein Vorgang – warte, bis er fertig ist.", InfoSeverity.Info);
            return false;
        }

        var done = false;
        try
        {
            await SerializeAsync(async () => done = await dialog());
        }
        catch (Exception exception)
        {
            _view.Message.ShowError(exception);
        }

        return done;
    }

    /// <summary>
    /// Runs an action: errors into the message, never a crash; afterwards the view reads the repository again. A network action shows
    /// the progress line with Abbrechen and disables what would clash. Every action waits for the writes before it (one queue). False when
    /// it failed or was cancelled.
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
            _canCancel = true;
            _view.SetBusy(true);
            _view.Toolbar.ShowProgress($"{label} …", null, cancellable: true);
            progress = new Progress<GitProgress>(report =>
            {
                if (_running == cancel)
                {
                    // once a pull merges or rebases (GitProgress.CanCancel false), Abbrechen goes away: killing git there would leave locks
                    _canCancel = report.CanCancel;
                    _view.Toolbar.ShowProgress($"{label} – {Phase(report.Phase)}{(report.Percent is { } percent ? $" {percent} %" : "")}", report.Percent, cancellable: report.CanCancel);
                }
            });
        }

        try
        {
            var token = cancel?.Token ?? CancellationToken.None;
            await SerializeAsync(() => work(token, progress), token);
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

    /// <summary>Cancels the running network action (the progress line's Abbrechen) – not once it reported that it cannot be cancelled.</summary>
    public void Cancel()
    {
        if (_canCancel)
        {
            _running?.Cancel();
        }
    }

    private void Report(string label, GitOperationResult result)
    {
        if (result.HasConflicts)
        {
            _view.SelectWorkInProgressAfterRefresh();
            _view.Message.Show($"{label}: Es gibt Konflikte. Lös sie im Tab „Änderungen“ unter „Konflikte“, dann „Fortsetzen“ – oder brich ab.", InfoSeverity.Warning);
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
        if (await ExclusiveAsync(() => ShowDialog(dialog)))
        {
            await _view.RefreshAsync();
        }
    }

    public async Task CreateTagAsync(string sha, string label)
    {
        var dialog = new TagDialog(Root, sha, label, _view.Remotes.Select(remote => remote.Name).ToList());
        if (!await ExclusiveAsync(() => ShowDialog(dialog)))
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
        if (await ExclusiveAsync(() => ShowDialog(new RenameBranchDialog(Root, branch))))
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

    public Task MergeAsync(string source) => MergeAsync(new MergeRequest(source));

    public Task MergeAsync(MergeRequest request) =>
        RunResultAsync($"Merge von „{request.Source}“", (token, _) => GitService.MergeAsync(Root, request, token));

    /// <summary>"Merge …" of the toolbar: the dialog picks a branch (and the kind of merge), then the merge runs.</summary>
    public async Task MergeWithDialogAsync(string? suggested)
    {
        if (_view.CurrentBranch is not { } current)
        {
            _view.Message.Show("Kein Branch ausgecheckt (losgelöster HEAD) – checke zuerst den Branch aus, in den gemergt werden soll.", InfoSeverity.Info);
            return;
        }

        var branches = _view.Refs.Where(item => item.Kind is RefKind.LocalBranch or RefKind.RemoteBranch && item.Name != current && !item.Name.EndsWith("/HEAD", StringComparison.Ordinal))
            .OrderBy(item => item.Kind).ThenBy(item => item.Name, RepositoryNav.NaturalComparer.Instance).Select(item => item.Name).ToList();
        var dialog = new MergeDialog(Root, current, branches, suggested);
        if (await ShowDialog(dialog) && dialog.Request is { } request)
        {
            await MergeAsync(request);
        }
    }

    /// <summary>"Im Ordner" of the toolbar: the repository's folder in Explorer / Finder.</summary>
    public void RevealFolder() => Ui.OpenExternal(Root);

    /// <summary>"Terminal" of the toolbar: a terminal in the repository's folder (RepositoryService.OpenTerminal).</summary>
    public void OpenTerminal()
    {
        try
        {
            RepositoryService.OpenTerminal(Root);
        }
        catch (BusinessException exception)
        {
            _view.Message.ShowError(exception);
        }
    }

    public Task RebaseAsync(string onto, string display) =>
        RunResultAsync($"Rebase auf „{display}“", (token, _) => GitService.RebaseAsync(Root, onto, token));

    public Task CherryPickAsync(string sha) => RunResultAsync($"Cherry-Pick von {Short(sha)}", (token, _) => GitService.CherryPickAsync(Root, sha, token));

    public Task RevertAsync(string sha) => RunResultAsync($"Revert von {Short(sha)}", (token, _) => GitService.RevertAsync(Root, sha, token));

    public async Task InteractiveRebaseAsync(string baseSha)
    {
        await ExclusiveAsync(() => PlanInteractiveRebase(baseSha));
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
            await _view.ShowComparisonAsync(sha, "HEAD", files);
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

        if (await ExclusiveAsync(() => ShowDialog(new StashDialog(Root, status.Staged.Count + status.Unstaged.Count))))
        {
            await _view.RefreshAsync();
        }
    }

    /// <summary>The toolbar's Pop: the newest stash, whichever it is now.</summary>
    public Task PopLatestStashAsync() =>
        RunResultAsync("Pop von stash@{0}", (token, _) => GitService.StashApplyAsync(Root, 0, pop: true, token));

    /// <summary>Applies / pops the stash the list showed – refused by the engine when stash@{n} is another one by now.</summary>
    public Task ApplyStashAsync(StashInfo stash, bool pop) =>
        RunResultAsync(pop ? $"Pop von stash@{{{stash.Index}}}" : $"stash@{{{stash.Index}}} anwenden", (token, _) => GitService.StashApplyAsync(Root, stash, pop, token));

    public async Task DropStashAsync(StashInfo stash)
    {
        if (await Confirm("Stash löschen?", $"„{RepositoryNav.StashText(stash.Message)}“ (stash@{{{stash.Index}}}) wird gelöscht. Seine Änderungen sind danach weg.", "Löschen", true))
        {
            await RunAsync($"stash@{{{stash.Index}}} löschen", token => GitService.StashDropAsync(Root, stash, token));
        }
    }

    // ---- working tree -------------------------------------------------------------------------------------------------

    public Task StageAsync(IReadOnlyList<string> paths) => RunAsync("Stagen", token => GitService.StageAsync(Root, paths, token));

    public Task UnstageAsync(IReadOnlyList<string> paths) => RunAsync("Zurücknehmen", token => GitService.UnstageAsync(Root, paths, token));

    public Task StageAllAsync() => RunAsync("Alle stagen", token => GitService.StageAllAsync(Root, token));

    public Task UnstageAllAsync() => RunAsync("Alle zurücknehmen", token => GitService.UnstageAllAsync(Root, token));

    /// <summary>
    /// "Änderungen verwerfen" of unstaged rows: only the working tree's change goes back to the index – what is staged of the same file stays
    /// (GitService.DiscardWorkingTreeAsync); untracked files are deleted.
    /// </summary>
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
            await RunAsync("Verwerfen", token => GitService.DiscardWorkingTreeAsync(Root, files.Select(file => file.Path).ToList(), token));
        }
    }

    /// <summary>
    /// The WIP row's "Alle Änderungen verwerfen (auch gestagte) …": every changed file of the working tree AND the index goes back to HEAD,
    /// new files (untracked or staged as new) are deleted. The question says that the staged changes go too.
    /// </summary>
    public async Task DiscardAllAsync()
    {
        if (_view.Status is not { } status)
        {
            return;
        }

        var files = status.Unstaged.Concat(status.Staged).DistinctBy(file => file.Path).ToList();
        if (files.Count == 0)
        {
            return;
        }

        var added = files.Count(file => file.Kind is FileChangeKind.Untracked or FileChangeKind.Added);
        var what = files.Count == 1 ? $"„{files[0].Path}“" : $"{files.Count} Dateien";
        var staged = status.Staged.Count > 0 ? " – gestagte und nicht gestagte" : "";
        var message = $"Alle Änderungen an {what}{staged} gehen verloren{(added > 0 ? ", neue Dateien werden gelöscht" : "")}. Das kann nicht rückgängig gemacht werden.";
        if (await Confirm("Alle Änderungen verwerfen?", message, "Alle verwerfen", true))
        {
            await RunAsync("Verwerfen", token => GitService.DiscardAsync(Root, files.Select(file => file.Path).ToList(), token));
        }
    }

    /// <summary>
    /// Commits (one at a time: a second Ctrl/Cmd+Enter while one runs is ignored). The message boxes empty as soon as git committed – not
    /// after the refresh – and only when they still hold the committed message: what the person typed meanwhile stays.
    /// </summary>
    public async Task<bool> CommitAsync(CommitRequest request)
    {
        if (_committing)
        {
            return false;
        }

        _committing = true;
        var panel = _view.StagingPanel;
        var summary = panel.SummaryBox.Text;
        var description = panel.DescriptionBox.Text;
        try
        {
            return await RunAsync(request.Amend ? "Amend" : "Commit", async token =>
            {
                await GitService.CreateCommitAsync(Root, request, token);
                if (panel.SummaryBox.Text == summary && panel.DescriptionBox.Text == description)
                {
                    panel.ClearMessage();
                }
            });
        }
        finally
        {
            _committing = false;
        }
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
        await ExclusiveAsync(() => ResolveConflict(path));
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
