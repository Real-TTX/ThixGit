using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Graph;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>Reading the repository: status, refs, stashes, remotes, the log in pages of 2000, pull requests – and the rows of the graph.</summary>
public sealed partial class RepositoryView
{
    /// <summary>Commits per page of the log (the next page loads when the graph scrolls near the end).</summary>
    public const int PageSize = 2000;

    private const string GraphLayoutWip = GraphLayout.WorkInProgressSha;

    private readonly List<CommitInfo> _commits = [];

    /// <summary>One loader of the history at a time: a refresh and the next page never interleave (the commits and rows stay one piece).</summary>
    private readonly SemaphoreSlim _historyGate = new(1, 1);
    private IReadOnlyList<GraphRow> _rows = [];
    private bool _rowsBuilt;
    private string? _rowsWorkInProgressHead;

    /// <summary>The refs (with HEAD) the loaded commits were read for: the log is read again only when they changed.</summary>
    private string? _historyKey;

    /// <summary>How many commits the next full read should bring at least (a page that could not be appended asks for it).</summary>
    private int _wantedCount;

    private Task? _refreshTask;

    /// <summary>Counts the changes reported (writes, the watcher, refresh requests); a load reads everything up to the count it started at.</summary>
    private int _changeVersion;
    private int _loadVersion;
    private long _loadStartedAt;
    private long _writeEndedAt;

    /// <summary>How late the FileSystemWatcher may deliver the file events of a write of this view (they belong to the write).</summary>
    private static readonly long OwnWriteSlack = System.Diagnostics.Stopwatch.Frequency / 4;
    private bool _hasMore;
    private bool _loadingMore;
    private bool _selectWipAfterRefresh;
    private bool _pullRequestsLoaded;
    private string _search = "";
    private int _pullRequestVersion;

    public WorkingTreeStatus? Status { get; private set; }

    public IReadOnlyList<GitRef> Refs { get; private set; } = [];

    public IReadOnlyList<StashInfo> Stashes { get; private set; } = [];

    public IReadOnlyList<RemoteInfo> Remotes { get; private set; } = [];

    public IReadOnlyList<SubmoduleInfo> Submodules { get; private set; } = [];

    public IReadOnlyList<WorktreeInfo> Worktrees { get; private set; } = [];

    /// <summary>The commits loaded so far (in the order of the graph).</summary>
    public IReadOnlyList<CommitInfo> Commits => _commits;

    /// <summary>The hoster repository the origin remote belongs to (null: no account matches).</summary>
    public HostedRepository? Hosted { get; private set; }

    public IReadOnlyList<PullRequestInfo>? PullRequests { get; private set; }

    /// <summary>The last refresh could not read the repository (the message says why).</summary>
    public bool HasLoadError { get; private set; }

    /// <summary>
    /// Reads the repository again (F5, after every action, when GitService or the watcher report a change): status, refs, stashes, remotes,
    /// submodules, worktrees – and the commits (as many as are loaded) only when a ref or HEAD moved; the selection and the scroll position
    /// stay. A call while a load runs makes it run once more afterwards (only then: changes reported before a load started are in it).
    /// Never throws: errors go to the message.
    /// </summary>
    public Task RefreshAsync()
    {
        Interlocked.Increment(ref _changeVersion);
        return StartRefresh();
    }

    /// <summary>Starts the load loop unless it runs (it then sees the newer change count and loads once more).</summary>
    private Task StartRefresh()
    {
        if (_detached && _refreshTask is not null)
        {
            return _refreshTask;
        }

        if (_refreshTask is { IsCompleted: false })
        {
            return _refreshTask;
        }

        _refreshTask = RefreshLoopAsync();
        return _refreshTask;
    }

    private async Task RefreshLoopAsync()
    {
        int version;
        do
        {
            version = Volatile.Read(ref _changeVersion);
            _loadVersion = version;
            _loadStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            await LoadOnceAsync();
        }
        while (!_detached && Volatile.Read(ref _changeVersion) != version);
    }

    /// <summary>A change was reported (a write of GitService): one refresh soon covers it and every other change of the moment.</summary>
    private void NoteChange()
    {
        var version = Interlocked.Increment(ref _changeVersion);
        Ui.Post(() => ScheduleRefresh(version));
    }

    /// <summary>A git write of this view ended (the refresh after it follows).</summary>
    internal void NoteWriteEnded() => _writeEndedAt = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>
    /// The watcher's burst: nothing to do when a load started after its last file event (that load saw it) – nor for the late events of a
    /// write of this view (git's index, HEAD, refs) when a load started after the write.
    /// </summary>
    private void NoteWatcherBurst(long lastEvent)
    {
        if (_detached || lastEvent < _loadStartedAt)
        {
            return;
        }

        if (_writeEndedAt > 0 && _loadStartedAt >= _writeEndedAt && lastEvent - _writeEndedAt < OwnWriteSlack)
        {
            return;
        }

        ScheduleRefresh(Interlocked.Increment(ref _changeVersion));
    }

    /// <summary>Several changes in a row (a write, then the watcher) become one refresh: 120 ms later, unless a load started meanwhile.</summary>
    private void ScheduleRefresh(int version)
    {
        if (_detached)
        {
            return;
        }

        _ = RefreshSoonAsync(version);
    }

    private async Task RefreshSoonAsync(int version)
    {
        await Task.Delay(120);
        if (!_detached && _loadVersion < version)
        {
            await StartRefresh();
        }
    }

    /// <summary>How many times the repository was read (tests: one action, one read).</summary>
    internal int LoadCount { get; private set; }

    private async Task LoadOnceAsync()
    {
        LoadCount++;
        await _historyGate.WaitAsync();
        try
        {
            var status = GitService.StatusAsync(Root);
            var refs = GitService.RefsAsync(Root);
            var stashes = GitService.StashesAsync(Root);
            var remotes = GitService.RemotesAsync(Root);
            var submodules = GitService.SubmodulesAsync(Root);
            var worktrees = GitService.WorktreesAsync(Root);
            var count = Math.Max(Math.Max(PageSize, _commits.Count), _wantedCount);
            // the first load reads the log at once; later ones only when the refs say the history moved
            var firstLog = _historyKey is null ? ReadLogAsync(count) : null;
            await Task.WhenAll(status, refs, stashes, remotes, submodules, worktrees);
            var key = HistoryKey(refs.Result);
            IReadOnlyList<CommitInfo>? log = null;
            if (firstLog is not null)
            {
                log = await firstLog;
            }
            else if (key != _historyKey || _wantedCount > _commits.Count)
            {
                log = await ReadLogAsync(count);
            }

            if (_detached)
            {
                return;
            }

            // the layout (100k commits take a while) off the UI thread – only when the commits or the WIP row changed
            var workInProgressHead = WorkInProgressHead(status.Result);
            IReadOnlyList<GraphRow>? rows = null;
            if (log is not null || !_rowsBuilt || workInProgressHead != _rowsWorkInProgressHead)
            {
                var commits = log ?? _commits.ToArray();
                rows = await Task.Run(() => GraphLayout.Build(GraphCommits.From(commits), workInProgressHead));
                if (_detached)
                {
                    return;
                }
            }

            HasLoadError = false;
            Status = status.Result;
            Refs = refs.Result;
            Stashes = stashes.Result;
            Remotes = remotes.Result;
            Submodules = submodules.Result;
            Worktrees = worktrees.Result;
            if (log is not null)
            {
                _commits.Clear();
                _commits.AddRange(log);
                _hasMore = log.Count >= count;
                _historyKey = key;
                _wantedCount = 0;
            }

            if (rows is not null)
            {
                _rows = rows;
                _rowsWorkInProgressHead = workInProgressHead;
                _rowsBuilt = true;
            }

            Apply();
        }
        catch (Exception exception)
        {
            HasLoadError = true;
            if (!_detached)
            {
                Message.ShowError(exception);
            }

            return;
        }
        finally
        {
            _historyGate.Release();
        }

        if (!_pullRequestsLoaded)
        {
            _pullRequestsLoaded = true;
            await ReloadPullRequestsAsync();
        }

        await UpdateUndoAsync();
    }


    /// <summary>Puts what was read into the toolbar, the menu, the graph, the tab Änderungen and the commit below the graph.</summary>
    private void Apply()
    {
        var status = Status!;
        var branch = status.Branch;
        if (branch != CurrentBranch)
        {
            CurrentBranch = branch;
            TitleChanged?.Invoke(this, EventArgs.Empty);
        }

        Toolbar.SetAheadBehind(status.Ahead, status.Behind, status.Upstream is not null);
        ApplyToolbarState(Actions.IsBusy);

        var origin = Remotes.FirstOrDefault(remote => remote.Name == "origin") ?? Remotes.FirstOrDefault();
        var hosted = origin is null ? null : HostingService.Match(origin.FetchUrl);
        if (hosted?.FullName != Hosted?.FullName || hosted?.Account.Id != Hosted?.Account.Id)
        {
            Hosted = hosted;
            PullRequests = null;
            _pullRequestsLoaded = false;
        }

        UpdateNav();
        SyncStashTabs();
        Banner.Update(status);
        StagingPanel.Update(status);
        Changes.Update(status);
        ApplyChangesCount(status);
        ApplyRows();

        var selected = Graph.SelectedSha;
        var keep = selected is not null && Graph.IndexOf(selected) >= 0;
        if (_selectWipAfterRefresh && Graph.IndexOf(GraphLayoutWip) >= 0)
        {
            _selectWipAfterRefresh = false;
            Graph.SelectedSha = GraphLayoutWip;
            ShowChanges();
        }
        else if (!keep)
        {
            // the first load (or the WIP row went away): WIP when there are changes, else HEAD
            Graph.SelectedSha = Graph.IndexOf(GraphLayoutWip) >= 0 ? GraphLayoutWip : status.HeadSha is { } head && Graph.IndexOf(head) >= 0 ? head : null;
            if (!_shownBefore && Graph.SelectedSha is { } first)
            {
                Graph.ScrollIntoView(first);
            }
        }

        // the first look: a repository with changes (or without commits) opens on Änderungen – like the staging panel of before
        if (!_shownBefore && (Commits.Count == 0 || Graph.SelectedSha == GraphLayoutWip))
        {
            ShowChanges();
        }

        _shownBefore = true;
        _emptyGraph.IsVisible = Commits.Count == 0;

        // below the graph: the new state even when the selection stayed (SelectionChanged did not fire)
        var entry = Graph.SelectedEntry;
        if (entry?.IsWorkInProgress == true || (entry is null && Commits.Count == 0))
        {
            ShowWorkInProgressDetails();
        }
        else if (_wipDetails.IsVisible || (entry is not null && HistoryInspector.Details.Sha is null && HistoryInspector.Details.Comparison is null))
        {
            _ = ShowSelectionAsync();
        }

        // an open working-tree / index diff follows the repository (its Stage / Discard must never work on what is no longer there)
        if (Changes.Diff.Mode == DiffPaneMode.Diff)
        {
            _ = Changes.Diff.RefreshForRepositoryAsync(status);
        }

        // a conflicted file shown: read again (it may have been edited), gone when it is no longer conflicted
        if (Changes.Conflict.File is { } conflicted)
        {
            if (status.Conflicted.FirstOrDefault(file => file.Path == conflicted.Path) is { } still)
            {
                _ = Changes.Conflict.ShowAsync(still);
            }
            else
            {
                Changes.HideConflict();
                if (StagingPanel.ActiveFile is { Kind: ChangeListKind.Conflicted })
                {
                    StagingPanel.ClearActive();
                }
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool _shownBefore;

    private string? _pullRequestProblem;

    /// <summary>The number of the tab Änderungen and of the menu's "Änderungen" (files changed; a warning with conflicts or an operation).</summary>
    private void ApplyChangesCount(WorkingTreeStatus status)
    {
        var files = status.Staged.Concat(status.Unstaged).Concat(status.Conflicted).Select(file => file.Path).Distinct().Count();
        var operation = status.Operation is not RepositoryOperation.None and not RepositoryOperation.Bisect;
        Nav.SetChanges(files, status.Conflicted.Count, operation);
        _changesTab.Badge = files > 0 ? files.ToString(System.Globalization.CultureInfo.InvariantCulture) : operation ? "!" : null;
        _changesTab.BadgeState = status.Conflicted.Count > 0 || operation ? TabBadgeState.Warning : TabBadgeState.Accent;
        _changesTab.Tip = status.Conflicted.Count > 0
            ? F("{0} zu lösen", "{0} to resolve", Texts.Count(status.Conflicted.Count, T("Konflikt", "conflict"), T("Konflikte", "conflicts")))
            : files > 0 ? F("{0} geändert", "{0} changed", Texts.Count(files, T("Datei", "file"), T("Dateien", "files"))) : T("Die Arbeitskopie ist sauber", "The working tree is clean");
    }

    /// <summary>The changed files of the working tree and the index (the picker's dot, tests).</summary>
    public int ChangedFileCount => Status is { } status ? status.Staged.Concat(status.Unstaged).Concat(status.Conflicted).Select(file => file.Path).Distinct().Count() : 0;

    /// <summary>After an action with conflicts: select the WIP row and show the tab Änderungen at the next refresh.</summary>
    internal void SelectWorkInProgressAfterRefresh() => _selectWipAfterRefresh = true;

    private void UpdateNav() => Nav.Update(new RepositoryNavData
    {
        Refs = Refs,
        Stashes = Stashes,
        Remotes = Remotes,
        PullRequests = Hosted is null ? null : PullRequests ?? [],
        PullRequestProblem = Hosted is null ? null : _pullRequestProblem ?? (PullRequests is null ? T("Lädt …", "Loading …") : null),
        Submodules = Submodules,
        Worktrees = Worktrees,
    });


    /// <summary>The open pull requests at the hoster of origin (when an account matches) – in the background, errors in their section.</summary>
    internal async Task ReloadPullRequestsAsync()
    {
        if (Hosted is not { } hosted || AccessPolicy.IsNetworkDisabled)
        {
            _pullRequestProblem = Hosted is null ? null : T("Netzwerk ist per Richtlinie aus", "Network is turned off by policy");
            UpdateNav();
            return;
        }

        var version = ++_pullRequestVersion;
        try
        {
            var pulls = await HostingService.PullRequestsAsync(hosted);
            if (version == _pullRequestVersion && !_detached)
            {
                PullRequests = pulls;
                _pullRequestProblem = null;
            }
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            if (version == _pullRequestVersion)
            {
                _pullRequestProblem = exception.Message;
                Log.Warning($"Pull requests of {hosted.FullName}: {exception.Message}");
            }
        }

        if (!_detached)
        {
            UpdateNav();
        }
    }

    /// <summary>
    /// The next page of the log when the graph scrolls near its end – never at the same time as a refresh (the history gate). When the refs
    /// moved since the loaded commits were read, "--skip" would not continue them: then the whole history is read again with one page more.
    /// </summary>
    private async Task LoadMoreAsync()
    {
        if (!_hasMore || _loadingMore || _detached)
        {
            return;
        }

        _loadingMore = true;
        var readAgain = false;
        await _historyGate.WaitAsync();
        try
        {
            if (_hasMore && !_detached && _historyKey is not null)
            {
                var skip = _commits.Count;
                var more = ReadLogAsync(PageSize, skip);
                var refs = GitService.RefsAsync(Root);
                await Task.WhenAll(more, refs);
                if (HistoryKey(refs.Result) != _historyKey)
                {
                    _wantedCount = _commits.Count + PageSize;
                    readAgain = true;
                }
                else if (!_detached)
                {
                    var known = _commits.Select(commit => commit.Sha).ToHashSet(StringComparer.Ordinal);
                    var commits = _commits.Concat(more.Result.Where(commit => known.Add(commit.Sha))).ToArray();
                    var head = _rowsWorkInProgressHead;
                    var rows = await Task.Run(() => GraphLayout.Build(GraphCommits.From(commits), head));
                    if (!_detached)
                    {
                        _commits.Clear();
                        _commits.AddRange(commits);
                        _hasMore = more.Result.Count >= PageSize;
                        _rows = rows;
                        ApplyRows();
                    }
                }
            }
        }
        catch (Exception exception)
        {
            Message.ShowError(exception);
        }
        finally
        {
            _historyGate.Release();
            _loadingMore = false;
        }

        if (readAgain)
        {
            await RefreshAsync();
        }
    }

    /// <summary>The log read off the UI thread (parsing 100k commits takes a while).</summary>
    private Task<IReadOnlyList<CommitInfo>> ReadLogAsync(int count, int skip = 0) =>
        Task.Run(() => GitService.LogAsync(Root, new LogQuery { Skip = skip, Count = count }));

    /// <summary>What the log depends on: every branch, remote branch and tag with its commit, which one is checked out, a detached HEAD.</summary>
    internal static string HistoryKey(IReadOnlyList<GitRef> refs)
    {
        var key = new System.Text.StringBuilder(refs.Count * 64);
        foreach (var item in refs)
        {
            key.Append(item.FullName).Append('\u001f').Append(item.TargetSha).Append('\u001f').Append(item.IsCurrent ? '*' : ' ').Append('\n');
        }

        return key.ToString();
    }

    /// <summary>
    /// The head the WIP row points to, null without one. A merge or rebase in progress keeps the WIP row even when nothing differs from HEAD
    /// (taking "ours" everywhere): it is where it ends.
    /// </summary>
    private static string? WorkInProgressHead(WorkingTreeStatus status) =>
        (!status.IsClean || status.Operation != RepositoryOperation.None) && status.HeadSha is { } head ? head : null;

    /// <summary>The graph settings changed (remote branches, tags, stashes shown): the chips are built again, the layout stays.</summary>
    public void ApplyGraphSettings() => ApplyRows();

    /// <summary>Builds the entries from the rows (again after a search change – the layout stays).</summary>
    private void ApplyRows()
    {
        var bySha = new Dictionary<string, CommitInfo>(_commits.Count, StringComparer.Ordinal);
        foreach (var commit in _commits)
        {
            bySha.TryAdd(commit.Sha, commit);
        }

        var labels = Labels();
        var entries = new List<GraphEntry>(_rows.Count);
        foreach (var row in _rows)
        {
            if (row.IsWorkInProgress)
            {
                entries.Add(new GraphEntry { Row = row, IsWorkInProgress = true, WorkInProgressText = WorkInProgressText(Status) });
                continue;
            }

            var commit = bySha.GetValueOrDefault(row.Sha);
            entries.Add(new GraphEntry
            {
                Row = row,
                Commit = commit,
                Refs = labels.GetValueOrDefault(row.Sha) ?? [],
                IsDimmed = _search.Length > 0 && commit is not null && !Matches(commit, _search),
            });
        }

        Graph.Highlight = _search.Length > 0 ? _search : null;
        Graph.Items = entries;
    }

    /// <summary>The chips per commit: branches (a remote one merged into its local branch on the same commit), tags, stashes at their base, HEAD.</summary>
    private Dictionary<string, List<GraphRefLabel>> Labels()
    {
        var labels = new Dictionary<string, List<GraphRefLabel>>(StringComparer.Ordinal);
        void Add(string sha, GraphRefLabel label)
        {
            if (!labels.TryGetValue(sha, out var list))
            {
                labels[sha] = list = [];
            }

            list.Add(label);
        }

        // Einstellungen › Git: remote branches, tags and stashes can be hidden in the graph (the sidebar keeps them)
        var settings = SettingsService.Get();
        var locals = Refs.Where(item => item.Kind == RefKind.LocalBranch).ToList();
        foreach (var item in Refs)
        {
            switch (item.Kind)
            {
                case RefKind.RemoteBranch when !settings.GraphShowRemoteBranches:
                case RefKind.Tag when !settings.GraphShowTags:
                    break;
                case RefKind.LocalBranch:
                    Add(item.TargetSha, new GraphRefLabel(item.Name, RefKind.LocalBranch, item.IsCurrent, false));
                    break;
                case RefKind.RemoteBranch:
                    var tracked = locals.Any(local => local.Upstream == item.Name && local.TargetSha == item.TargetSha);
                    Add(item.TargetSha, new GraphRefLabel(item.Name, RefKind.RemoteBranch, false, tracked));
                    break;
                case RefKind.Tag:
                    Add(item.TargetSha, new GraphRefLabel(item.Name, RefKind.Tag, false, false));
                    break;
                case RefKind.Head:
                    Add(item.TargetSha, new GraphRefLabel("HEAD", RefKind.Head, true, false));
                    break;
            }
        }

        foreach (var stash in settings.GraphShowStashes ? Stashes : [])
        {
            Add(stash.BaseSha, new GraphRefLabel($"stash@{{{stash.Index}}}", RefKind.Stash, false, false));
        }

        return labels;
    }

    /// <summary>"// WIP   ✎ 3   + 1   − 2": changed, new and deleted files of the working tree and the index.</summary>
    internal static string WorkInProgressText(WorkingTreeStatus? status)
    {
        if (status is null)
        {
            return "// WIP";
        }

        var files = status.Staged.Concat(status.Unstaged).Concat(status.Conflicted)
            .GroupBy(file => file.Path)
            .Select(group => group.Any(file => file.Kind == FileChangeKind.Conflicted) ? FileChangeKind.Conflicted : group.First().Kind)
            .ToList();
        var changed = files.Count(kind => kind is FileChangeKind.Modified or FileChangeKind.Renamed or FileChangeKind.Copied or FileChangeKind.TypeChanged or FileChangeKind.Conflicted);
        var added = files.Count(kind => kind is FileChangeKind.Added or FileChangeKind.Untracked);
        var deleted = files.Count(kind => kind == FileChangeKind.Deleted);
        var text = "// WIP";
        if (changed > 0)
        {
            text += $"   ✎ {changed}";
        }

        if (added > 0)
        {
            text += $"   + {added}";
        }

        if (deleted > 0)
        {
            text += $"   − {deleted}";
        }

        return text;
    }

    private static bool Matches(CommitInfo commit, string search) =>
        commit.Subject.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || commit.Body.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || commit.Author.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || commit.Author.Email.Contains(search, StringComparison.OrdinalIgnoreCase)
        || commit.Sha.StartsWith(search, StringComparison.OrdinalIgnoreCase);

    /// <summary>The search of the toolbar: highlights the text in the graph and dims the commits that do not match.</summary>
    public void ApplySearch(string text)
    {
        text = text.Trim();
        if (text == _search)
        {
            return;
        }

        _search = text;
        ApplyRows();
    }

    /// <summary>Enter in the search: the next (Shift: previous) matching commit after the selection.</summary>
    public void SelectNextMatch(bool backwards = false)
    {
        if (_search.Length == 0)
        {
            return;
        }

        var items = Graph.Items;
        var start = Graph.SelectedSha is { } selected ? Graph.IndexOf(selected) : -1;
        for (var step = 1; step <= items.Count; step++)
        {
            var index = ((backwards ? start - step : start + step) % items.Count + items.Count) % items.Count;
            if (items[index].Commit is { } commit && Matches(commit, _search))
            {
                Graph.SelectedSha = commit.Sha;
                Graph.ScrollIntoView(commit.Sha);
                return;
            }
        }

        Message.Show(_hasMore ? F("„{0}“ kommt in den geladenen Commits nicht vor – scroll weiter, um ältere zu laden.", "“{0}” is not in the loaded commits – scroll on to load older ones.", _search) : F("Kein Commit passt zu „{0}“.", "No commit matches “{0}”.", _search), InfoSeverity.Info);
    }

    /// <summary>Rückgängig / Wiederholen of the toolbar: UndoService's next entries and why they cannot run now.</summary>
    private async Task UpdateUndoAsync()
    {
        if (_detached)
        {
            return;
        }

        var undo = UndoService.NextUndo(Root);
        var redo = UndoService.NextRedo(Root);
        string? whyNotUndo = null;
        string? whyNotRedo = null;
        try
        {
            whyNotUndo = undo is null ? null : await UndoService.WhyNotUndoAsync(Root);
            whyNotRedo = redo is null ? null : await UndoService.WhyNotRedoAsync(Root);
        }
        catch (Exception exception) when (exception is GitException or BusinessException)
        {
            Log.Warning($"Undo state of {Root}: {exception.Message}");
        }

        Toolbar.SetUndo(undo?.Description, whyNotUndo, redo?.Description, whyNotRedo);
        if (Actions.IsBusy)
        {
            Toolbar.SetBusy(true);
        }

        if (Actions.IsWriting)
        {
            // what the toolbar would undo changes with the write that runs: the refresh after it enables them again
            Toolbar.UndoButton.IsEnabled = Toolbar.RedoButton.IsEnabled = false;
        }
    }

    private void ApplyToolbarState(bool busy)
    {
        var status = Status;
        Toolbar.SetBusy(busy);
        Toolbar.SetStashState(status is { IsClean: false } && status.Conflicted.Count == 0, Stashes.Count > 0, busy);
        var network = !AccessPolicy.IsNetworkDisabled && Remotes.Count > 0;
        Toolbar.FetchButton.IsEnabled = !busy && network;
        Toolbar.PullButton.IsEnabled = Toolbar.PullMenuButton.IsEnabled = !busy && network;
        Toolbar.PushButton.IsEnabled = !busy && network && status?.Branch is not null;
    }
}
