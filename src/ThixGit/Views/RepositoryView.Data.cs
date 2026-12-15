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
    private IReadOnlyList<GraphRow> _rows = [];
    private Task? _refreshTask;
    private bool _refreshAgain;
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
    /// submodules, worktrees and as many commits as are loaded – the selection and the scroll position stay. Calls while one runs make it
    /// run once more afterwards. Never throws: errors go to the message.
    /// </summary>
    public Task RefreshAsync()
    {
        if (_detached && _refreshTask is not null)
        {
            return _refreshTask;
        }

        if (_refreshTask is { IsCompleted: false })
        {
            _refreshAgain = true;
            return _refreshTask;
        }

        _refreshTask = RefreshLoopAsync();
        return _refreshTask;
    }

    private async Task RefreshLoopAsync()
    {
        do
        {
            _refreshAgain = false;
            await LoadOnceAsync();
        }
        while (_refreshAgain && !_detached);
    }

    private async Task LoadOnceAsync()
    {
        try
        {
            var status = GitService.StatusAsync(Root);
            var refs = GitService.RefsAsync(Root);
            var stashes = GitService.StashesAsync(Root);
            var remotes = GitService.RemotesAsync(Root);
            var submodules = GitService.SubmodulesAsync(Root);
            var worktrees = GitService.WorktreesAsync(Root);
            var count = Math.Max(PageSize, _commits.Count);
            var log = GitService.LogAsync(Root, new LogQuery { Count = count });
            await Task.WhenAll(status, refs, stashes, remotes, submodules, worktrees, log);
            if (_detached)
            {
                return;
            }

            HasLoadError = false;
            Status = status.Result;
            Refs = refs.Result;
            Stashes = stashes.Result;
            Remotes = remotes.Result;
            Submodules = submodules.Result;
            Worktrees = worktrees.Result;
            _commits.Clear();
            _commits.AddRange(log.Result);
            _hasMore = log.Result.Count >= count;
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

        if (!_pullRequestsLoaded)
        {
            _pullRequestsLoaded = true;
            await ReloadPullRequestsAsync();
        }

        await UpdateUndoAsync();
    }

    /// <summary>Puts what was read into the toolbar, sidebar, graph, banner and panel.</summary>
    private void Apply()
    {
        var status = Status!;
        var branch = status.Branch;
        if (branch != CurrentBranch)
        {
            CurrentBranch = branch;
            TitleChanged?.Invoke(this, EventArgs.Empty);
        }

        var locals = Refs.Where(item => item.Kind == RefKind.LocalBranch).OrderByDescending(item => item.IsCurrent).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Toolbar.SetBranches(locals, branch, branch is null ? status.HeadSha : null);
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

        UpdateSidebar();
        Banner.Update(status);
        BuildRows();

        var selected = Graph.SelectedSha;
        var keep = selected is not null && Graph.IndexOf(selected) >= 0;
        if (_selectWipAfterRefresh && Graph.IndexOf(GraphLayoutWip) >= 0)
        {
            _selectWipAfterRefresh = false;
            Graph.SelectedSha = GraphLayoutWip;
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

        _shownBefore = true;
        _emptyGraph.IsVisible = Commits.Count == 0 && !IsDiffShown;

        // the panel shows the new state even when the selection stayed (SelectionChanged did not fire)
        var entry = Graph.SelectedEntry;
        if (Commits.Count == 0 || entry?.IsWorkInProgress == true)
        {
            ShowPanel(StagingPanel);
            StagingPanel.Update(status);
        }
        else if (StagingPanel.IsVisible || (entry is null && !DetailsPanel.IsVisible))
        {
            _ = ShowSelectionAsync();
        }
    }

    private bool _shownBefore;

    /// <summary>After an action with conflicts: select the WIP row at the next refresh.</summary>
    internal void SelectWorkInProgressAfterRefresh() => _selectWipAfterRefresh = true;

    private void UpdateSidebar() => Sidebar.Update(new RefsSidebarData
    {
        Refs = Refs,
        Stashes = Stashes,
        Remotes = Remotes,
        PullRequests = Hosted is null ? null : PullRequests ?? [],
        PullRequestProblem = Hosted is null ? null : _pullRequestProblem ?? (PullRequests is null ? "Lädt …" : null),
        Submodules = Submodules,
        Worktrees = Worktrees,
    });

    private string? _pullRequestProblem;

    /// <summary>The open pull requests at the hoster of origin (when an account matches) – in the background, errors in their section.</summary>
    internal async Task ReloadPullRequestsAsync()
    {
        if (Hosted is not { } hosted || AccessPolicy.IsNetworkDisabled)
        {
            _pullRequestProblem = Hosted is null ? null : "Netzwerk ist per Richtlinie aus";
            UpdateSidebar();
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
            UpdateSidebar();
        }
    }

    /// <summary>The next page of the log when the graph scrolls near its end.</summary>
    private async Task LoadMoreAsync()
    {
        if (!_hasMore || _loadingMore || _detached)
        {
            return;
        }

        _loadingMore = true;
        try
        {
            var more = await GitService.LogAsync(Root, new LogQuery { Skip = _commits.Count, Count = PageSize });
            var known = _commits.Select(commit => commit.Sha).ToHashSet(StringComparer.Ordinal);
            _commits.AddRange(more.Where(commit => known.Add(commit.Sha)));
            _hasMore = more.Count >= PageSize;
            BuildRows();
        }
        catch (Exception exception)
        {
            Message.ShowError(exception);
        }
        finally
        {
            _loadingMore = false;
        }
    }

    /// <summary>The rows of the graph: the layout (with the WIP row when the working tree has changes), the labels, the search.</summary>
    private void BuildRows()
    {
        var status = Status;
        var head = status?.HeadSha;
        // a merge or rebase in progress keeps the WIP row even when nothing differs from HEAD (taking "ours" everywhere): it is where it ends
        var dirty = status is not null && (!status.IsClean || status.Operation != RepositoryOperation.None) && head is not null;
        _rows = GraphLayout.Build(GraphCommits.From(_commits), dirty ? head : null);
        ApplyRows();
    }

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

        Message.Show(_hasMore ? $"„{_search}“ kommt in den geladenen Commits nicht vor – scroll weiter, um ältere zu laden." : $"Kein Commit passt zu „{_search}“.", InfoSeverity.Info);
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
    }

    private void ApplyToolbarState(bool busy)
    {
        var status = Status;
        Toolbar.SetBusy(busy);
        Toolbar.SetStashState(status is { IsClean: false } && status.Conflicted.Count == 0, Stashes.Count > 0, busy);
        var network = !AccessPolicy.IsNetworkDisabled && Remotes.Count > 0;
        Toolbar.PullButton.IsEnabled = Toolbar.PullMenuButton.IsEnabled = !busy && network;
        Toolbar.PushButton.IsEnabled = !busy && network && status?.Branch is not null;
    }
}
