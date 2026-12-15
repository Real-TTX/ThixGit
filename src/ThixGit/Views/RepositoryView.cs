using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// One open repository – the main screen of ThixGit, like GitKraken's: the toolbar on top (undo/redo, pull, push, branch, stash, pop, the
/// search, a progress line), the refs sidebar at the left, the commit graph in the middle (a diff takes its place while one is open), and at
/// the right the commit details or – for the WIP row – the staging panel. The columns are resizable (widths remembered) and the right one
/// folds away. Every action goes through <see cref="RepositoryActions"/> (business layer only); the view reads the repository again when
/// GitService reports a change for its root or the RepositoryWatcher sees one (selection and scroll position stay). Several views live at
/// once (one per open repository): nothing is static. <see cref="Detach"/> stops watching.
/// </summary>
public sealed partial class RepositoryView : UserControl, IThixGitPage
{
    private readonly Grid _body;
    private readonly Panel _center = new();
    private readonly Panel _right = new();
    private readonly TextBlock _emptyGraph = RepoUi.Muted("Noch keine Commits – committe rechts die ersten Dateien.", small: false);
    private readonly TextBlock _emptyPanel = RepoUi.Muted("Wähle einen Commit.");
    private readonly GridSplitter _leftSplitter;
    private readonly GridSplitter _rightSplitter;
    private RepositoryWatcher? _watcher;
    private DiffPane? _diffPane;
    private bool _detached;

    public RepositoryView(string root, RepositoryRecord? record)
    {
        Root = root;
        Record = record;
        Title = record?.Name is { Length: > 0 } name ? name : Path.GetFileName(root.TrimEnd('/', '\\'));
        Actions = new RepositoryActions(this);
        Toolbar = new RepositoryToolbar(Title);
        DetailsPanel = new CommitDetailsPanel(root);
        StagingPanel = new StagingPanel(root);
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(this, Title);
        Focusable = true;

        // ---- layout: toolbar, banner, message, the three columns
        var settings = SettingsService.Get();
        IsPanelCollapsed = settings.IsRepositoryPanelCollapsed;
        _body = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(settings.RepositorySidebarWidth, GridUnitType.Pixel) { MinWidth = SettingsService.MinRepositorySidebarWidth },
                new ColumnDefinition(5, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 320 },
                new ColumnDefinition(5, GridUnitType.Pixel),
                new ColumnDefinition(settings.RepositoryPanelWidth, GridUnitType.Pixel) { MinWidth = SettingsService.MinRepositoryPanelWidth },
            },
        };
        _body.Children.Add(Sidebar);
        _leftSplitter = Splitter(1, "Mat.Surface2");
        _rightSplitter = Splitter(3, "Mat.Surface2");
        Graph.Focusable = true;
        // the message gets the room: narrower author and date columns than the graph's defaults (the person can still drag them)
        Graph.Columns = GraphColumns.Default with { RefsWidth = 180, AuthorWidth = 120, DateWidth = 96 };
        _center.Children.Add(Graph);
        _emptyGraph.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyGraph.VerticalAlignment = VerticalAlignment.Center;
        _emptyGraph.IsVisible = false;
        _center.Children.Add(_emptyGraph);
        Grid.SetColumn(_center, 2);
        _body.Children.Add(_center);
        _right.Use(Panel.BackgroundProperty, "Mat.Surface2");
        _right.Children.Add(DetailsPanel);
        _right.Children.Add(StagingPanel);
        _emptyPanel.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyPanel.VerticalAlignment = VerticalAlignment.Center;
        _right.Children.Add(_emptyPanel);
        DetailsPanel.IsVisible = StagingPanel.IsVisible = false;
        Grid.SetColumn(_right, 4);
        _body.Children.Add(_right);
        ApplyPanelCollapsed();

        Message.Margin = new Thickness(16, 10, 16, 0);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        layout.Children.Add(Toolbar);
        Grid.SetRow(Banner, 1);
        layout.Children.Add(Banner);
        Grid.SetRow(Message, 2);
        layout.Children.Add(Message);
        Grid.SetRow(_body, 3);
        layout.Children.Add(_body);
        Content = layout;

        Wire();

        // ---- watching: GitService's writes (any view), the files (git in a terminal, an editor), the background fetch
        GitService.RepositoryChanged += OnRepositoryChanged;
        UndoService.Changed += OnUndoChanged;
        AutoFetchService.Watch(root);
        try
        {
            _watcher = new RepositoryWatcher(root);
            _watcher.Changed += OnWatcherChanged;
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Warning($"No watcher for {root}: {exception.Message}");
        }

        Loading = RefreshAsync();
    }

    public string Root { get; }

    /// <summary>The repository's record (null: opened without one); <see cref="UpdateRecord"/> takes a changed one.</summary>
    public RepositoryRecord? Record { get; private set; }

    /// <summary>The repository's name.</summary>
    public string Title { get; private set; }

    /// <summary>The checked-out branch (null: detached or not loaded yet) – the subtitle in the menu.</summary>
    public string? CurrentBranch { get; private set; }

    /// <summary>The current branch changed (the menu shows it under the name).</summary>
    public event EventHandler? TitleChanged;

    /// <summary>A worktree or submodule should open as its own repository (the window opens a tab; without a listener the folder opens).</summary>
    public event EventHandler<string>? OpenRepositoryRequested;

    /// <summary>The first load (tests and snapshots wait for it).</summary>
    public Task Loading { get; }

    public RepositoryToolbar Toolbar { get; }

    public RefsSidebar Sidebar { get; } = new();

    public CommitGraphView Graph { get; } = new();

    public CommitDetailsPanel DetailsPanel { get; }

    public StagingPanel StagingPanel { get; }

    public OperationBanner Banner { get; } = new();

    public RepositoryMessage Message { get; } = new();

    /// <summary>The diff in the centre (made at the first file click).</summary>
    public DiffPane DiffPane => _diffPane ??= CreateDiffPane();

    public bool IsDiffShown => _diffPane?.IsVisible == true;

    public bool IsPanelCollapsed { get; private set; }

    /// <summary>The staging panel is shown (WIP row selected, or no commit yet).</summary>
    public bool IsStagingShown => StagingPanel.IsVisible;

    internal RepositoryActions Actions { get; }

    /// <summary>The context menu opened last (tests, snapshots).</summary>
    internal ContextMenu? LastMenu { get; private set; }

    void IThixGitPage.Refresh() => _ = RefreshAsync();

    /// <summary>
    /// The record was changed (name, default branch … in Repositories): the tab's name, the toolbar and what the actions read (the target of
    /// a new pull request) follow. Raises <see cref="TitleChanged"/> when the name changed.
    /// </summary>
    public void UpdateRecord(RepositoryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        Record = record;
        var title = record.Name is { Length: > 0 } name ? name : Path.GetFileName(Root.TrimEnd('/', '\\'));
        if (title == Title)
        {
            return;
        }

        Title = title;
        Toolbar.RepositoryName.Text = title;
        AutomationProperties.SetName(this, title);
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FocusSearch()
    {
        Toolbar.SearchBox.Focus();
        Toolbar.SearchBox.SelectAll();
    }

    /// <summary>Stops watching (the tab was closed): the static events, the file watcher, the background fetch, a running action.</summary>
    public void Detach()
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        GitService.RepositoryChanged -= OnRepositoryChanged;
        UndoService.Changed -= OnUndoChanged;
        AutoFetchService.Unwatch(Root);
        Actions.Cancel();
        if (_watcher is { } watcher)
        {
            watcher.Changed -= OnWatcherChanged;
            watcher.Dispose();
            _watcher = null;
        }

        TitleChanged = null;
        OpenRepositoryRequested = null;
    }

    /// <summary>Opens a worktree or submodule (a tab when the window listens, else the folder).</summary>
    public void OpenRepository(string path)
    {
        if (OpenRepositoryRequested is { } open)
        {
            open(this, path);
            return;
        }

        Ui.OpenExternal(path);
    }

    /// <summary>Folds the right panel away or shows it again (remembered).</summary>
    public void TogglePanel()
    {
        IsPanelCollapsed = !IsPanelCollapsed;
        ApplyPanelCollapsed();
        SettingsService.Remember(settings => settings with { IsRepositoryPanelCollapsed = IsPanelCollapsed });
    }

    /// <summary>The widths of the side columns now (tests).</summary>
    public (double Sidebar, double Panel) ColumnWidths => (_body.ColumnDefinitions[0].Width.Value, _body.ColumnDefinitions[4].Width.Value);

    /// <summary>Sets the widths of the side columns as dragging the splitters does, and remembers them.</summary>
    public void SetColumnWidths(double sidebar, double panel)
    {
        var width = Math.Clamp(sidebar, SettingsService.MinRepositorySidebarWidth, SettingsService.MaxRepositoryColumnWidth);
        var panelWidth = Math.Clamp(panel, SettingsService.MinRepositoryPanelWidth, SettingsService.MaxRepositoryColumnWidth);
        _body.ColumnDefinitions[0].Width = new GridLength(width);
        _body.ColumnDefinitions[4].Width = new GridLength(panelWidth);
        RememberWidths(width, panelWidth);
    }

    // ---- wiring -------------------------------------------------------------------------------------------------------

    private void Wire()
    {
        Toolbar.UndoRequested += (_, _) => _ = Actions.UndoAsync();
        Toolbar.RedoRequested += (_, _) => _ = Actions.RedoAsync();
        Toolbar.FetchRequested += (_, _) => _ = FetchAndReloadAsync();
        Toolbar.PullRequested += (_, mode) => _ = Actions.PullAsync(mode);
        Toolbar.PushRequested += (_, _) => _ = Actions.PushCurrentAsync();
        Toolbar.BranchRequested += (_, _) => _ = CreateBranchFromSelectionAsync();
        Toolbar.StashRequested += (_, _) => _ = Actions.StashAsync();
        Toolbar.PopRequested += (_, _) => _ = Actions.ApplyStashAsync(0, pop: true);
        Toolbar.PanelToggled += (_, _) => TogglePanel();
        Toolbar.CancelRequested += (_, _) => Actions.Cancel();
        Toolbar.CheckoutRequested += (_, branch) => _ = Actions.CheckoutAsync(branch);
        Toolbar.SearchChanged += (_, text) => ApplySearch(text);
        Toolbar.SearchNext += (_, backwards) => SelectNextMatch(backwards);

        Graph.SelectionChanged += (_, _) => _ = ShowSelectionAsync();
        Graph.ItemClicked += (_, _) => OnGraphClicked();
        Graph.ItemActivated += (_, entry) => OnGraphActivated(entry);
        Graph.ContextRequested += (_, request) => ShowContextMenu(request.Entry, request.Label, request.Where);
        Graph.RefDropped += (_, drop) => ShowDropMenu(drop.Dragged, drop.Target, drop.TargetLabel);
        Graph.NearEnd += (_, _) => _ = LoadMoreAsync();

        Sidebar.ItemSelected += (_, item) => OnSidebarSelected(item);
        Sidebar.ItemActivated += (_, item) => OnSidebarActivated(item);
        Sidebar.ItemContextRequested += (_, request) => OnSidebarContext(request.Item, request.Anchor);

        DetailsPanel.FileActivated += (_, file) => _ = ShowFileDiffAsync(file, ChangeListKind.Commit, DetailsPanel.Sha);
        DetailsPanel.ParentActivated += (_, sha) => SelectCommit(sha);
        DetailsPanel.Failed += (_, exception) => Message.ShowError(exception);
        DetailsPanel.Files.FileContextRequested += (_, request) => OpenMenu(RepositoryMenus.File(this, request.File, ChangeListKind.Commit, DetailsPanel.Sha), request.Anchor);

        StagingPanel.StageRequested += (_, paths) => _ = Actions.StageAsync(paths);
        StagingPanel.UnstageRequested += (_, paths) => _ = Actions.UnstageAsync(paths);
        StagingPanel.DiscardRequested += (_, files) => _ = Actions.DiscardAsync(files);
        StagingPanel.StageAllRequested += (_, _) => _ = Actions.StageAllAsync();
        StagingPanel.UnstageAllRequested += (_, _) => _ = Actions.UnstageAllAsync();
        StagingPanel.ResolveRequested += (_, file) => _ = Actions.ResolveInEditorAsync(file.Path);
        StagingPanel.SideRequested += (_, request) => _ = Actions.ResolveWithAsync(request.File.Path, request.Side);
        StagingPanel.MarkResolvedRequested += (_, file) => _ = Actions.MarkResolvedAsync(file.Path);
        StagingPanel.FileActivated += (_, request) => _ = ShowFileDiffAsync(request.File, request.Kind, null);
        StagingPanel.FileContextRequested += (_, request) => OpenMenu(RepositoryMenus.File(this, request.File, request.Kind, null), request.Anchor);
        StagingPanel.CommitRequested += (_, request) => _ = Actions.CommitAsync(request);
        StagingPanel.Failed += (_, exception) => Message.ShowError(exception);

        Banner.ContinueRequested += (_, _) => _ = Actions.ContinueAsync();
        Banner.SkipRequested += (_, _) => _ = Actions.SkipAsync();
        Banner.AbortRequested += (_, _) => _ = Actions.AbortAsync();

        KeyDown += OnKeyDown;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            _ = RefreshAsync();
        }
        else if (e.Key == Key.F && e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier))
        {
            e.Handled = true;
            FocusSearch();
        }
        else if (e.Key == Key.Escape && IsDiffShown)
        {
            e.Handled = true;
            CloseDiff();
        }
    }

    private void OnRepositoryChanged(object? sender, (string Root, RepositoryChangeKind Kind) change)
    {
        if (SamePath(change.Root, Root))
        {
            NoteChange();
        }
    }

    private void OnWatcherChanged(object? sender, RepositoryChangeKind kind)
    {
        // read here, on the watcher's thread: the time of the burst's last file event (a load that started later has seen it)
        var lastEvent = sender is RepositoryWatcher watcher ? watcher.LastEventTimestamp : System.Diagnostics.Stopwatch.GetTimestamp();
        Ui.Post(() => NoteWatcherBurst(lastEvent));
    }

    private void OnUndoChanged(object? sender, string root)
    {
        if (SamePath(root, Root))
        {
            Ui.Post(() => _ = UpdateUndoAsync());
        }
    }

    internal static bool SamePath(string left, string right)
    {
        static string Normalize(string path) => Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
        try
        {
            return string.Equals(Normalize(left), Normalize(right), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    // ---- graph, sidebar, panels -------------------------------------------------------------------------------------------

    private void OnGraphActivated(GraphEntry entry)
    {
        // a double click on a row with one branch that is not checked out: check it out (like the sidebar)
        var branches = entry.Refs.Where(label => label.Kind == RefKind.LocalBranch).ToList();
        if (branches.Count == 1 && !branches[0].IsCurrent)
        {
            _ = Actions.CheckoutAsync(branches[0].Name);
        }
    }

    /// <summary>A click on a row: a comparison in the panel gives way to the row's own details again (also when the row stayed selected).</summary>
    private void OnGraphClicked()
    {
        if (DetailsPanel.IsVisible && DetailsPanel.Comparison is not null)
        {
            _ = ShowSelectionAsync();
        }
    }

    /// <summary>
    /// The menu of a row of the graph or of a chip on it (what a right click, the menu key or Shift+F10 opens) – at <paramref name="where"/>
    /// (relative to the graph), else at the pointer.
    /// </summary>
    internal void ShowContextMenu(GraphEntry entry, GraphRefLabel? label, Point? where = null)
    {
        Graph.SelectedSha = entry.Sha;
        ContextMenu? menu = label?.Kind switch
        {
            RefKind.LocalBranch when Refs.FirstOrDefault(item => item.Kind == RefKind.LocalBranch && item.Name == label.Name) is { } branch => RepositoryMenus.LocalBranch(this, branch),
            RefKind.RemoteBranch when Refs.FirstOrDefault(item => item.Kind == RefKind.RemoteBranch && item.Name == label.Name) is { } remote => RepositoryMenus.RemoteBranch(this, remote),
            RefKind.Tag when Refs.FirstOrDefault(item => item.Kind == RefKind.Tag && item.Name == label.Name) is { } tag => RepositoryMenus.Tag(this, tag),
            RefKind.Stash when Stashes.FirstOrDefault(stash => $"stash@{{{stash.Index}}}" == label.Name) is { } stash => RepositoryMenus.Stash(this, stash),
            _ => null,
        };
        menu ??= entry.IsWorkInProgress ? RepositoryMenus.WorkInProgress(this) : entry.Commit is { } commit ? RepositoryMenus.Commit(this, commit) : null;
        if (menu is not null)
        {
            OpenMenu(menu, Graph, where);
        }
    }

    /// <summary>The menu after a branch chip was dropped onto another row (Merge / Rebase / Zurücksetzen).</summary>
    internal void ShowDropMenu(GraphRefLabel dragged, GraphEntry target, GraphRefLabel? targetLabel)
    {
        var menu = RepositoryMenus.Drop(this, dragged, target, targetLabel);
        if (menu.Items.Count > 0)
        {
            OpenMenu(menu, Graph);
        }
    }

    private void OnSidebarSelected(SidebarItem item)
    {
        switch (item.Kind)
        {
            case SidebarItemKind.Stash when item.Stash is { } stash:
                _ = ShowStashAsync(stash);
                break;
            case SidebarItemKind.PullRequest when item.PullRequest is { } pull:
                var source = Refs.FirstOrDefault(entry => entry.Name == pull.SourceBranch || entry.Name == $"origin/{pull.SourceBranch}");
                if (source is not null)
                {
                    SelectCommit(source.TargetSha);
                }

                break;
            default:
                if (item.Sha is { } sha)
                {
                    SelectCommit(sha);
                }

                break;
        }
    }

    private void OnSidebarActivated(SidebarItem item)
    {
        switch (item.Kind)
        {
            case SidebarItemKind.LocalBranch when item.Ref is { IsCurrent: false } branch:
                _ = Actions.CheckoutAsync(branch.Name);
                break;
            case SidebarItemKind.RemoteBranch when item.Ref is { } remote:
                _ = Actions.CheckoutAsync(remote.Name);
                break;
            case SidebarItemKind.Stash when item.Stash is { } stash:
                _ = Actions.ApplyStashAsync(stash.Index, pop: false);
                break;
            case SidebarItemKind.Worktree when item.Worktree is { IsCurrent: false } worktree:
                OpenRepository(worktree.Path);
                break;
            case SidebarItemKind.Submodule when item.Submodule is { } module:
                OpenRepository(Path.Combine(Root, module.Path.Replace('/', Path.DirectorySeparatorChar)));
                break;
            case SidebarItemKind.PullRequest when item.PullRequest is { } pull:
                Actions.OpenPullRequest(pull);
                break;
        }
    }

    private void OnSidebarContext(SidebarItem item, Control anchor)
    {
        ContextMenu? menu = item.Kind switch
        {
            SidebarItemKind.LocalBranch => RepositoryMenus.LocalBranch(this, item.Ref!),
            SidebarItemKind.RemoteBranch => RepositoryMenus.RemoteBranch(this, item.Ref!),
            SidebarItemKind.Tag => RepositoryMenus.Tag(this, item.Ref!),
            SidebarItemKind.Stash => RepositoryMenus.Stash(this, item.Stash!),
            SidebarItemKind.PullRequest => RepositoryMenus.PullRequest(this, item.PullRequest!),
            SidebarItemKind.Worktree => RepositoryMenus.Worktree(this, item.Worktree!),
            SidebarItemKind.Submodule => RepositoryMenus.Submodule(this, item.Submodule!),
            _ => null,
        };
        if (menu is not null)
        {
            OpenMenu(menu, anchor);
        }
    }

    /// <summary>Opens a context menu at the pointer over the control, or at a point of it (the keyboard), and keeps it for tests.</summary>
    private void OpenMenu(ContextMenu menu, Control anchor, Point? where = null)
    {
        LastMenu = menu;
        if (TopLevel.GetTopLevel(this) is null)
        {
            return;
        }

        menu.PlacementTarget = anchor;
        if (where is { } point)
        {
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.PlacementRect = new Rect(point, new Size(1, 1));
        }
        else
        {
            menu.Placement = anchor == Graph ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
        }

        menu.Open(anchor);
    }

    /// <summary>Selects a commit in the graph (scrolls to it); a commit not loaded yet is shown in the panel at least.</summary>
    public void SelectCommit(string sha)
    {
        var entry = Graph.Items.FirstOrDefault(item => item.Sha == sha || (sha.Length >= 7 && item.Sha.StartsWith(sha, StringComparison.Ordinal)));
        if (entry is null)
        {
            _ = ShowDetailsAsync(sha, 0);
            return;
        }

        Graph.SelectedSha = entry.Sha;
        Graph.ScrollIntoView(entry.Sha);
    }

    /// <summary>Selects the WIP row (after a conflict, the next refresh brings it).</summary>
    public void SelectWorkInProgress() => Graph.SelectedSha = GraphLayoutWip;

    private async Task CreateBranchFromSelectionAsync()
    {
        if (Graph.SelectedEntry is { Commit: { } commit })
        {
            await Actions.CreateBranchAsync(commit.Sha, $"{commit.ShortSha} „{commit.Subject}“");
            return;
        }

        await Actions.CreateBranchAsync("HEAD", CurrentBranch is null ? "HEAD" : $"„{CurrentBranch}“");
    }

    private async Task FetchAndReloadAsync()
    {
        await Actions.FetchAsync();
        await ReloadPullRequestsAsync();
    }

    // ---- right panel and centre ---------------------------------------------------------------------------------------------

    /// <summary>Shows what belongs to the selected row: the staging panel for WIP (or an empty repository), the details of a commit.</summary>
    private async Task ShowSelectionAsync()
    {
        var entry = Graph.SelectedEntry;
        if (Commits.Count == 0 || entry?.IsWorkInProgress == true)
        {
            ShowPanel(StagingPanel);
            if (Status is { } status)
            {
                StagingPanel.Update(status);
            }

            return;
        }

        if (entry?.Commit is { } commit)
        {
            await ShowDetailsAsync(commit.Sha, entry.Row.Color);
            return;
        }

        ShowPanel(null);
    }

    private async Task ShowDetailsAsync(string sha, int color, bool force = false)
    {
        ShowPanel(DetailsPanel);
        await DetailsPanel.ShowAsync(sha, color, force);
    }

    /// <summary>The changes of a stash in the right panel (a stash is a commit on top of its base).</summary>
    public Task ShowStashAsync(StashInfo stash) => ShowDetailsAsync(stash.Sha, 0);

    /// <summary>The files that differ between a commit and HEAD, in the right panel.</summary>
    internal void ShowComparison(string from, string to, IReadOnlyList<FileChange> files)
    {
        ShowPanel(DetailsPanel);
        DetailsPanel.ShowComparison(from, to, files);
    }

    private void ShowPanel(Control? panel)
    {
        DetailsPanel.IsVisible = panel == DetailsPanel;
        StagingPanel.IsVisible = panel == StagingPanel;
        _emptyPanel.IsVisible = panel is null;
    }

    /// <summary>Opens the diff of a file in the centre (the graph hides until the diff closes).</summary>
    public async Task ShowFileDiffAsync(FileChange file, ChangeListKind kind, string? sha)
    {
        var (request, actions) = kind switch
        {
            ChangeListKind.Unstaged => (new DiffRequest(DiffSource.WorkingTree, file.Path, file.OldPath), DiffActions.Stage | DiffActions.Discard),
            ChangeListKind.Staged => (new DiffRequest(DiffSource.Index, file.Path, file.OldPath), DiffActions.Unstage),
            ChangeListKind.Conflicted => (new DiffRequest(DiffSource.WorkingTree, file.Path), DiffActions.None),
            _ when DetailsPanel.Comparison is { } comparison => (new DiffRequest(DiffSource.Range, file.Path, file.OldPath, Sha: comparison.To, FromSha: comparison.From), DiffActions.None),
            _ => (new DiffRequest(DiffSource.Commit, file.Path, file.OldPath, Sha: sha), DiffActions.None),
        };

        // Einstellungen › Git: context lines and "Leerzeichen ignorieren" of a new diff (the pane can change both for the file it shows)
        var settings = SettingsService.Get();
        request = request with { ContextLines = settings.DiffContextLines, IgnoreWhitespace = settings.DiffIgnoreWhitespace };
        await ShowInDiffPaneAsync(pane => pane.ShowAsync(request, actions));
    }

    public Task ShowFileHistoryAsync(string path) => ShowInDiffPaneAsync(pane => pane.ShowHistoryAsync(path));

    public Task ShowBlameAsync(string path, string? sha) => ShowInDiffPaneAsync(pane => pane.ShowBlameAsync(path, sha));

    private async Task ShowInDiffPaneAsync(Func<DiffPane, Task> show)
    {
        var pane = DiffPane;
        pane.IsVisible = true;
        Graph.IsVisible = false;
        _emptyGraph.IsVisible = false;
        try
        {
            await show(pane);
        }
        catch (Exception exception)
        {
            Message.ShowError(exception);
        }
    }

    /// <summary>Closes the diff: the graph is back (with its selection).</summary>
    public void CloseDiff()
    {
        if (_diffPane is { } pane)
        {
            pane.IsVisible = false;
        }

        Graph.IsVisible = true;
        _emptyGraph.IsVisible = Commits.Count == 0;
        Graph.Focus();
    }

    private DiffPane CreateDiffPane()
    {
        var pane = new DiffPane(Root) { IsVisible = false, RunWrite = work => Actions.SerializeAsync(work) };
        pane.Closed += (_, _) => CloseDiff();
        pane.CommitActivated += (_, sha) =>
        {
            CloseDiff();
            SelectCommit(sha);
        };
        _center.Children.Add(pane);
        return pane;
    }

    // ---- columns ------------------------------------------------------------------------------------------------------------

    private GridSplitter Splitter(int column, string background)
    {
        var splitter = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Width = 5,
            MinWidth = 5,
        }.Use(GridSplitter.BackgroundProperty, background);
        AutomationProperties.SetName(splitter, "Spaltenbreite");
        splitter.DragCompleted += (_, _) => RememberWidths();
        Grid.SetColumn(splitter, column);
        _body.Children.Add(splitter);
        var line = RepoUi.Line(vertical: true);
        line.HorizontalAlignment = column == 1 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Grid.SetColumn(line, column);
        _body.Children.Add(line);
        return splitter;
    }

    private void RememberWidths(double? givenSidebar = null, double? givenPanel = null)
    {
        static double Measured(ColumnDefinition column) => column.ActualWidth > 0 ? column.ActualWidth : column.Width.Value;
        var sidebar = givenSidebar ?? Measured(_body.ColumnDefinitions[0]);
        var panel = givenPanel ?? Measured(_body.ColumnDefinitions[4]);
        // keep fixed pixel widths (the splitter may turn them into stars)
        _body.ColumnDefinitions[0].Width = new GridLength(sidebar);
        _body.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        if (!IsPanelCollapsed)
        {
            _body.ColumnDefinitions[4].Width = new GridLength(panel);
        }

        SettingsService.Remember(settings => settings with
        {
            RepositorySidebarWidth = sidebar,
            RepositoryPanelWidth = IsPanelCollapsed ? settings.RepositoryPanelWidth : panel,
        });
    }

    private void ApplyPanelCollapsed()
    {
        var panelColumn = _body.ColumnDefinitions[4];
        if (IsPanelCollapsed)
        {
            panelColumn.MinWidth = 0;
            panelColumn.Width = new GridLength(0);
            _body.ColumnDefinitions[3].Width = new GridLength(0);
        }
        else
        {
            panelColumn.MinWidth = SettingsService.MinRepositoryPanelWidth;
            panelColumn.Width = new GridLength(SettingsService.Get().RepositoryPanelWidth);
            _body.ColumnDefinitions[3].Width = new GridLength(5);
        }

        _right.IsVisible = !IsPanelCollapsed;
        _rightSplitter.IsVisible = !IsPanelCollapsed;
        Toolbar.PanelButton.Opacity = IsPanelCollapsed ? 0.55 : 1;
    }

    internal void SetBusy(bool busy) => ApplyToolbarState(busy);

    /// <summary>A write runs (or waits for its turn): commit, the banner and Rückgängig / Wiederholen wait for it.</summary>
    internal void SetWriting(bool writing)
    {
        StagingPanel.SetBusy(writing);
        Banner.SetBusy(writing);
        if (writing)
        {
            Toolbar.UndoButton.IsEnabled = Toolbar.RedoButton.IsEnabled = false;
        }
    }
}
