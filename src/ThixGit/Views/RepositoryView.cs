using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// One open repository – the main screen of ThixGit, layout 2 (SourceTree's workspace with GitKraken's graph): the toolbar on top (undo/redo,
/// fetch, pull, push, branch, merge, stash, pop, tag, folder, terminal, the search, a progress line), the message, then tabs
/// (<see cref="ContentTabs"/>): <b>Verlauf</b> – the commit graph over the full width and below it (a splitter, height remembered) the
/// selected commit like SourceTree (<see cref="CommitInspector"/>: header and files at the left, the diff of the chosen file at the right) –,
/// <b>Änderungen</b> – SourceTree's File Status (<see cref="ChangesView"/>: banner, conflicts / staged / unstaged, the diff with hunk and line
/// staging, the commit area) – and closable tabs for what is opened: a commit, a stash, a comparison, a file's history or blame, a pull
/// request. The repository's groups (branches, remotes, tags, stashes …) are the window's menu (<see cref="Nav"/>, placed by MainWindow).
/// Every action goes through <see cref="RepositoryActions"/> (business layer only); the view reads the repository again when GitService
/// reports a change for its root or the RepositoryWatcher sees one (selection and scroll position stay). Several views live at once: nothing
/// is static. <see cref="Detach"/> stops watching.
/// </summary>
public sealed partial class RepositoryView : UserControl, IThixGitPage
{
    public const string HistoryTabKey = "history";
    public const string ChangesTabKey = "changes";

    private readonly Panel _graphHost = new();
    private readonly Grid _historyGrid;
    private readonly Panel _detailsHost = new();
    private readonly TextBlock _emptyGraph = RepoUi.Muted(T("Noch keine Commits – committe im Tab „Änderungen“ die ersten Dateien.", "No commits yet – commit the first files in the tab “Changes”."), small: false);
    private readonly StackPanel _wipDetails;
    private readonly TextBlock _wipText = RepoUi.Muted("", small: false);
    private readonly ContentTab _historyTab;
    private readonly ContentTab _changesTab;
    private RepositoryWatcher? _watcher;
    private bool _detached;

    public RepositoryView(string root, RepositoryRecord? record)
    {
        Root = root;
        Record = record;
        Title = record?.Name is { Length: > 0 } name ? name : Path.GetFileName(root.TrimEnd('/', '\\'));
        Actions = new RepositoryActions(this);
        Toolbar = new RepositoryToolbar();
        Nav = new RepositoryNav(root);
        HistoryInspector = new CommitInspector(root);
        HistoryInspector.Details.OpenInTabButton.IsVisible = true;
        StagingPanel = new StagingPanel(root);
        Changes = new ChangesView(StagingPanel, Banner, new DiffPane(root) { RunWrite = work => Actions.SerializeAsync(work) });
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(this, Title);
        Focusable = true;

        // ---- Verlauf: the graph over the full width, the selected commit below it
        Graph.Focusable = true;
        Graph.Columns = GraphColumns.Default with { RefsWidth = 200, AuthorWidth = 140, DateWidth = 110 };
        _graphHost.Children.Add(Graph);
        _emptyGraph.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyGraph.VerticalAlignment = VerticalAlignment.Center;
        _emptyGraph.IsVisible = false;
        _graphHost.Children.Add(_emptyGraph);

        var toChanges = PageLayout.Button("edit", T("Zu den Änderungen", "Go to changes"));
        toChanges.HorizontalAlignment = HorizontalAlignment.Center;
        toChanges.Click += (_, _) => ShowChanges();
        _wipText.HorizontalAlignment = HorizontalAlignment.Center;
        _wipDetails = new StackPanel
        {
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Children =
            {
                new TextBlock { Text = T("Nicht committete Änderungen", "Uncommitted changes"), HorizontalAlignment = HorizontalAlignment.Center, FontWeight = Avalonia.Media.FontWeight.SemiBold }
                    .Use(TextBlock.FontSizeProperty, "Mat.FontSizeLg"),
                _wipText,
                toChanges,
            },
        };
        _detailsHost.Children.Add(HistoryInspector);
        _detailsHost.Children.Add(_wipDetails);
        _detailsHost.Use(Panel.BackgroundProperty, "Mat.Surface");

        // the details take a share of the height (40 % by default): a laptop window keeps the graph's rows, a tall one gives the details more
        var share = SettingsService.Get().HistoryDetailsShare;
        _historyGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(1 - share, GridUnitType.Star) { MinHeight = MinGraphHeight },
                new RowDefinition(5, GridUnitType.Pixel),
                new RowDefinition(share, GridUnitType.Star) { MinHeight = MinDetailsHeight },
            },
        };
        _historyGrid.Children.Add(_graphHost);
        var splitter = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Height = 5,
            MinHeight = 5,
        }.Use(GridSplitter.BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(splitter, T("Höhe der Commit-Details", "Height of the commit details"));
        splitter.DragCompleted += (_, _) => RememberDetailsShare();
        Grid.SetRow(splitter, 1);
        _historyGrid.Children.Add(splitter);
        var line = RepoUi.Line();
        line.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(line, 1);
        _historyGrid.Children.Add(line);
        Grid.SetRow(_detailsHost, 2);
        _historyGrid.Children.Add(_detailsHost);

        // ---- the tabs
        _historyTab = Tabs.Add(new ContentTab(HistoryTabKey, "clock", T("Verlauf", "History"), _historyGrid, isClosable: false));
        _changesTab = Tabs.Add(new ContentTab(ChangesTabKey, "edit", T("Änderungen", "Changes"), Changes, isClosable: false), select: false);
        _historyTab.Tip = T("Der Commit-Graph und der gewählte Commit", "The commit graph and the chosen commit");
        _changesTab.Tip = T("Die Arbeitskopie: stagen, committen", "The working tree: stage, commit");
        _historyTab.FocusTarget = () => Graph;
        _changesTab.FocusTarget = () => StagingPanel.ActiveFile is { Kind: var kind }
            ? kind switch { ChangeListKind.Staged => StagingPanel.Staged.List, ChangeListKind.Conflicted => StagingPanel.Conflicts.List, _ => StagingPanel.Unstaged.List }
            : StagingPanel.Unstaged.List;

        Message.Margin = new Thickness(16, 10, 16, 6);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        layout.Children.Add(Toolbar);
        Grid.SetRow(Message, 1);
        layout.Children.Add(Message);
        Grid.SetRow(Tabs, 2);
        layout.Children.Add(Tabs);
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

    /// <summary>The checked-out branch (null: detached or not loaded yet) – shown in the title bar's picker.</summary>
    public string? CurrentBranch { get; private set; }

    /// <summary>The name or the current branch changed (the title bar shows both).</summary>
    public event EventHandler? TitleChanged;

    /// <summary>The repository was read again (status, refs): the title bar's state dot follows.</summary>
    public event EventHandler? StateChanged;

    /// <summary>A worktree or submodule should open as its own repository (the window switches to it; without a listener the folder opens).</summary>
    public event EventHandler<string>? OpenRepositoryRequested;

    /// <summary>The first load (tests and snapshots wait for it).</summary>
    public Task Loading { get; }

    public RepositoryToolbar Toolbar { get; }

    /// <summary>The repository's part of the window's menu (MainWindow shows the one of the open repository).</summary>
    public RepositoryNav Nav { get; }

    /// <summary>The tabs: Verlauf, Änderungen and what was opened.</summary>
    public ContentTabs Tabs { get; } = new();

    public CommitGraphView Graph { get; } = new();

    /// <summary>The selected commit below the graph.</summary>
    public CommitInspector HistoryInspector { get; }

    /// <summary>The header and files of the selected commit (below the graph).</summary>
    public CommitDetailsPanel DetailsPanel => HistoryInspector.Details;

    /// <summary>The tab Änderungen.</summary>
    public ChangesView Changes { get; }

    public StagingPanel StagingPanel { get; }

    public OperationBanner Banner { get; } = new();

    public RepositoryMessage Message { get; } = new();

    /// <summary>The diff of the tab shown: Änderungen (with staging), the commit below the graph, or the one of a tab opened later.</summary>
    public DiffPane DiffPane => Tabs.Selected?.Content switch
    {
        ChangesView changes => changes.Diff,
        CommitInspector inspector => inspector.Diff,
        DiffPane pane => pane,
        _ => HistoryInspector.Diff,
    };

    /// <summary>The diff of the tab shown has a file (not the empty pane).</summary>
    public bool IsDiffShown => DiffPane.Mode != DiffPaneMode.Empty;

    /// <summary>The tab Änderungen is shown.</summary>
    public bool IsStagingShown => Tabs.Selected == _changesTab;

    /// <summary>The tab Verlauf is shown.</summary>
    public bool IsHistoryShown => Tabs.Selected == _historyTab;

    internal RepositoryActions Actions { get; }

    /// <summary>The context menu opened last (tests, snapshots).</summary>
    internal ContextMenu? LastMenu { get; private set; }

    void IThixGitPage.Refresh() => _ = RefreshAsync();

    /// <summary>
    /// The record was changed (name, default branch … in Repositories): the title, the picker and what the actions read (the target of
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
        AutomationProperties.SetName(this, title);
        TitleChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FocusSearch()
    {
        ShowHistory();
        Toolbar.SearchBox.Focus();
        Toolbar.SearchBox.SelectAll();
    }

    /// <summary>The view is the page again: its part of the menu marks the tab shown.</summary>
    public void SyncNav()
    {
        if (Tabs.Selected is { } tab)
        {
            OnTabSelected(tab);
            Nav.Activate(tab == _changesTab ? RepositoryNav.ChangesKey : tab == _historyTab ? RepositoryNav.HistoryKey : null);
        }
    }

    /// <summary>Shows the tab Verlauf.</summary>
    public void ShowHistory() => Tabs.Select(_historyTab);

    /// <summary>Shows the tab Änderungen.</summary>
    public void ShowChanges() => Tabs.Select(_changesTab);

    /// <summary>Stops watching (the window let go of the view): the static events, the file watcher, the background fetch.</summary>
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
        // a running action (a push, a pull) is not cancelled: it ends in the background – killing git midway would leave locks behind
        if (_watcher is { } watcher)
        {
            watcher.Changed -= OnWatcherChanged;
            watcher.Dispose();
            _watcher = null;
        }

        TitleChanged = null;
        StateChanged = null;
        OpenRepositoryRequested = null;
    }

    /// <summary>The view was let go of (<see cref="Detach"/>).</summary>
    public bool IsDetached => _detached;

    /// <summary>Opens a worktree or submodule (the window switches to it when it listens, else the folder opens).</summary>
    public void OpenRepository(string path)
    {
        if (OpenRepositoryRequested is { } open)
        {
            open(this, path);
            return;
        }

        Ui.OpenExternal(path);
    }

    /// <summary>The graph keeps at least this height, the details below it too.</summary>
    public const double MinGraphHeight = 160, MinDetailsHeight = 180;

    /// <summary>The share of the tab Verlauf the commit details take now (tests).</summary>
    public double DetailsShare => _historyGrid.RowDefinitions[2].Height.Value;

    /// <summary>Sets the share of the commit details as dragging the splitter does, and remembers it.</summary>
    public void SetDetailsShare(double share)
    {
        RememberDetailsShare(Math.Clamp(share, SettingsService.MinHistoryDetailsShare, SettingsService.MaxHistoryDetailsShare));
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
        Toolbar.MergeRequested += (_, _) => _ = Actions.MergeWithDialogAsync(SelectedBranchName());
        Toolbar.StashRequested += (_, _) => _ = Actions.StashAsync();
        Toolbar.PopRequested += (_, _) => _ = Actions.PopLatestStashAsync();
        Toolbar.TagRequested += (_, _) => _ = CreateTagAtSelectionAsync();
        Toolbar.RevealRequested += (_, _) => Actions.RevealFolder();
        Toolbar.TerminalRequested += (_, _) => Actions.OpenTerminal();
        Toolbar.CancelRequested += (_, _) => Actions.Cancel();
        Toolbar.SearchChanged += (_, text) => ApplySearch(text);
        Toolbar.SearchNext += (_, backwards) => SelectNextMatch(backwards);

        Graph.SelectionChanged += (_, _) => _ = ShowSelectionAsync();
        Graph.ItemClicked += (_, entry) => OnGraphClicked(entry);
        Graph.ItemActivated += (_, entry) => OnGraphActivated(entry);
        Graph.ContextRequested += (_, request) => ShowContextMenu(request.Entry, request.Label, request.Where);
        Graph.RefDropped += (_, drop) => ShowDropMenu(drop.Dragged, drop.Target, drop.TargetLabel);
        Graph.NearEnd += (_, _) => _ = LoadMoreAsync();

        Nav.WorkspaceRequested += (_, key) =>
        {
            if (key == RepositoryNav.ChangesKey)
            {
                ShowChanges();
            }
            else
            {
                ShowHistory();
            }
        };
        Nav.ItemSelected += (_, item) => OnNavSelected(item);
        Nav.ItemActivated += (_, item) => OnNavActivated(item);
        Nav.ItemContextRequested += (_, request) => OnNavContext(request.Item, request.Anchor);

        Tabs.SelectionChanged += (_, tab) => OnTabSelected(tab);

        WireInspector(HistoryInspector);
        DetailsPanel.OpenInTabRequested += (_, _) =>
        {
            if (DetailsPanel.Sha is { } sha)
            {
                _ = OpenCommitTabAsync(sha);
            }
        };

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
        StagingPanel.CommitRequested += (_, request) => _ = CommitAsync(request);
        StagingPanel.Failed += (_, exception) => Message.ShowError(exception);
        Changes.Diff.Closed += (_, _) =>
        {
            Changes.Diff.Clear();
            StagingPanel.ClearActive();
        };
        Changes.Diff.CommitActivated += (_, sha) => SelectCommit(sha);
        Changes.Conflict.ResolveRequested += (_, file) => _ = Actions.ResolveInEditorAsync(file.Path);
        Changes.Conflict.SideRequested += (_, request) => _ = Actions.ResolveWithAsync(request.File.Path, request.Side);
        Changes.Conflict.MarkResolvedRequested += (_, file) => _ = Actions.MarkResolvedAsync(file.Path);

        Banner.ContinueRequested += (_, _) => _ = Actions.ContinueAsync();
        Banner.SkipRequested += (_, _) => _ = Actions.SkipAsync();
        Banner.AbortRequested += (_, _) => _ = Actions.AbortAsync();

        KeyDown += OnKeyDown;
    }

    /// <summary>The wiring of a commit's header, files and diff – below the graph and in a tab of its own.</summary>
    private void WireInspector(CommitInspector inspector)
    {
        inspector.Details.ParentActivated += (_, sha) => SelectCommit(sha);
        inspector.Details.Failed += (_, exception) => Message.ShowError(exception);
        inspector.Details.Files.FileContextRequested += (_, request) =>
            OpenMenu(RepositoryMenus.CommitFile(this, inspector, request.File), request.Anchor);
        inspector.Diff.CommitActivated += (_, sha) => SelectCommit(sha);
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
        else if (Tabs.HandleKey(e))
        {
            e.Handled = true;
        }
    }

    private void OnTabSelected(ContentTab tab)
    {
        Nav.SetWorkspace(tab == _changesTab ? RepositoryNav.ChangesKey : tab == _historyTab ? RepositoryNav.HistoryKey : null);
        Toolbar.SetSearchEnabled(tab == _historyTab);
        if (tab == _changesTab)
        {
            StagingPanel.SyncPushAfterCommit();
            if (Status is { } status)
            {
                StagingPanel.Update(status);
                Changes.Update(status);
            }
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

    /// <summary>One folder however it is spelt (symbolic links resolved on macOS, GitParsers.SamePath).</summary>
    internal static bool SamePath(string left, string right) => GitParsers.SamePath(left, right);

    // ---- graph and menu ---------------------------------------------------------------------------------------------------

    private void OnGraphClicked(GraphEntry entry)
    {
        // the WIP row leads to the tab Änderungen (SourceTree's "Uncommitted changes")
        if (entry.IsWorkInProgress)
        {
            ShowChanges();
        }
    }

    /// <summary>
    /// A double click (or Enter): on a branch chip that is not checked out – checkout; on the WIP row – the tab Änderungen; on a commit – the
    /// commit in a tab of its own.
    /// </summary>
    private void OnGraphActivated(GraphEntry entry)
    {
        if (Graph.ActivatedLabel is { Kind: RefKind.LocalBranch, IsCurrent: false } branch)
        {
            _ = Actions.CheckoutAsync(branch.Name);
            return;
        }

        if (entry.IsWorkInProgress)
        {
            ShowChanges();
            return;
        }

        if (entry.Commit is { } commit)
        {
            _ = OpenCommitTabAsync(commit.Sha, entry.Row.Color);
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

    /// <summary>A click on an entry of the menu: a branch, tag or remote branch shows its commit in Verlauf; a stash and a pull request open a tab.</summary>
    private void OnNavSelected(SidebarItem item)
    {
        switch (item.Kind)
        {
            case SidebarItemKind.Stash when item.Stash is { } stash:
                _ = ShowStashAsync(stash);
                break;
            case SidebarItemKind.PullRequest when item.PullRequest is { } pull:
                OpenPullRequestTab(pull);
                break;
            case SidebarItemKind.Submodule:
                break;
            default:
                if (item.Sha is { } sha)
                {
                    ShowHistory();
                    SelectCommit(sha);
                }

                break;
        }
    }

    private void OnNavActivated(SidebarItem item)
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
                _ = Actions.ApplyStashAsync(stash, pop: false);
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

    private void OnNavContext(SidebarItem item, Control anchor)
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
        if (TopLevel.GetTopLevel(anchor) is null)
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

    /// <summary>
    /// Shows the tab Verlauf and selects a commit in the graph (scrolls to it); a commit not loaded yet is shown below the graph at least. Every
    /// jump to a commit goes through here – from a file's history or blame tab, a parent, the menu – so the graph is always what shows.
    /// </summary>
    public void SelectCommit(string sha)
    {
        ShowHistory();
        var entry = Graph.Items.FirstOrDefault(item => item.Sha == sha || (sha.Length >= 7 && item.Sha.StartsWith(sha, StringComparison.Ordinal)));
        if (entry is null)
        {
            _ = ShowDetailsAsync(sha, 0);
            return;
        }

        Graph.SelectedSha = entry.Sha;
        Graph.ScrollIntoView(entry.Sha);
    }

    /// <summary>Selects the WIP row and shows the tab Änderungen.</summary>
    public void SelectWorkInProgress()
    {
        Graph.SelectedSha = GraphLayoutWip;
        ShowChanges();
    }

    private async Task CreateBranchFromSelectionAsync()
    {
        if (Graph.SelectedEntry is { Commit: { } commit })
        {
            await Actions.CreateBranchAsync(commit.Sha, F("{0} „{1}“", "{0} “{1}”", commit.ShortSha, commit.Subject));
            return;
        }

        await Actions.CreateBranchAsync("HEAD", CurrentBranch is null ? "HEAD" : F("„{0}“", "“{0}”", CurrentBranch));
    }

    /// <summary>"Tag …" of the toolbar: at the commit selected in the graph, else at HEAD.</summary>
    private async Task CreateTagAtSelectionAsync()
    {
        if (Graph.SelectedEntry is { Commit: { } commit })
        {
            await Actions.CreateTagAsync(commit.Sha, F("{0} „{1}“", "{0} “{1}”", commit.ShortSha, commit.Subject));
            return;
        }

        if (Status?.HeadSha is { } head)
        {
            await Actions.CreateTagAsync(head, CurrentBranch is null ? "HEAD" : F("„{0}“", "“{0}”", CurrentBranch));
        }
    }

    /// <summary>The branch of the selected row that is not checked out (offered first by "Merge …").</summary>
    private string? SelectedBranchName() =>
        Graph.SelectedEntry?.Refs.FirstOrDefault(label => label.Kind is RefKind.LocalBranch or RefKind.RemoteBranch && !label.IsCurrent)?.Name;

    private async Task FetchAndReloadAsync()
    {
        await Actions.FetchAsync();
        await ReloadPullRequestsAsync();
    }

    /// <summary>
    /// Commits; with "Sofort pushen" (the setting, read now – another open repository may have changed it) the branch is pushed right after.
    /// Never after an Amend: the amended commit replaces one that may be pushed already – a plain push would be refused.
    /// </summary>
    private async Task CommitAsync(CommitRequest request)
    {
        var push = SettingsService.Get().PushAfterCommit;
        if (!await Actions.CommitAsync(request) || !push)
        {
            return;
        }

        if (request.Amend)
        {
            Message.Show(T("Amend committet – nicht automatisch gepusht: der geänderte Commit ersetzt einen, der vielleicht schon gepusht ist. Push bei Bedarf selbst (mit Force).", "Amend committed – not pushed automatically: the amended commit replaces one that may already be pushed. Push it yourself if needed (with force)."), InfoSeverity.Info);
            return;
        }

        if (!AccessPolicy.IsNetworkDisabled && Remotes.Count > 0)
        {
            await Actions.PushCurrentAsync();
        }
    }

    // ---- what shows ------------------------------------------------------------------------------------------------------

    /// <summary>Shows what belongs to the selected row below the graph: the commit, or for the WIP row a pointer to the tab Änderungen.</summary>
    private async Task ShowSelectionAsync()
    {
        var entry = Graph.SelectedEntry;
        if (entry?.IsWorkInProgress == true)
        {
            ShowWorkInProgressDetails();
            return;
        }

        if (entry?.Commit is { } commit)
        {
            await ShowDetailsAsync(commit.Sha, entry.Row.Color);
        }
    }

    private void ShowWorkInProgressDetails()
    {
        HistoryInspector.IsVisible = false;
        _wipDetails.IsVisible = true;
        var files = Status is { } status ? status.Staged.Concat(status.Unstaged).Concat(status.Conflicted).Select(file => file.Path).Distinct().Count() : 0;
        _wipText.Text = files == 0 ? T("Die Arbeitskopie ist sauber.", "The working tree is clean.") : F("{0} geändert – stagen und committen im Tab „Änderungen“.", "{0} changed – stage and commit in the tab “Changes”.", Texts.Count(files, T("Datei ist", "file is"), T("Dateien sind", "files are")));
    }

    private async Task ShowDetailsAsync(string sha, int color, bool force = false)
    {
        _wipDetails.IsVisible = false;
        HistoryInspector.IsVisible = true;
        await HistoryInspector.ShowAsync(sha, color, force);
    }

    /// <summary>A stash in a tab of its own (a stash is a commit on top of its base).</summary>
    public Task ShowStashAsync(StashInfo stash)
    {
        ArgumentNullException.ThrowIfNull(stash);
        var (inspector, isNew) = InspectorTab($"stash:{stash.Sha}", "archive", $"stash@{{{stash.Index}}}", RepositoryNav.StashText(stash.Message));
        return isNew ? inspector.ShowAsync(stash.Sha, 0) : Task.CompletedTask;
    }

    /// <summary>
    /// The stash tabs follow the stashes (after a refresh): a new stash moves the numbers – the title follows; a stash that was popped or
    /// dropped is gone – its tab closes.
    /// </summary>
    private void SyncStashTabs()
    {
        foreach (var tab in Tabs.Tabs.Where(tab => tab.Key.StartsWith("stash:", StringComparison.Ordinal)).ToList())
        {
            var sha = tab.Key["stash:".Length..];
            if (Stashes.FirstOrDefault(stash => stash.Sha == sha) is { } stash)
            {
                tab.Title = $"stash@{{{stash.Index}}}";
                tab.Tip = RepositoryNav.StashText(stash.Message);
            }
            else
            {
                Tabs.Close(tab);
            }
        }
    }

    /// <summary>A commit in a tab of its own (a double click in the graph, "In neuem Tab öffnen").</summary>
    public Task OpenCommitTabAsync(string sha, int laneColor = 0)
    {
        var commit = Commits.FirstOrDefault(item => item.Sha == sha);
        var title = $"Commit {sha[..Math.Min(7, sha.Length)]}";
        var (inspector, isNew) = InspectorTab($"commit:{sha}", "circle", title, commit?.Subject);
        return isNew ? inspector.ShowAsync(sha, laneColor) : Task.CompletedTask;
    }

    /// <summary>The files that differ between a commit and another ("Mit HEAD vergleichen"), in a tab of their own.</summary>
    internal Task ShowComparisonAsync(string from, string to, IReadOnlyList<FileChange> files)
    {
        var title = $"{Short(from)} ↔ {Short(to)}";
        var (inspector, _) = InspectorTab($"compare:{from}:{to}", "columns", title, F("Vergleich {0}", "Comparison {0}", title));
        return inspector.ShowComparisonAsync(from, to, files);
    }

    /// <summary>A pull request in a tab of its own ("PR #14").</summary>
    public void OpenPullRequestTab(PullRequestInfo pull)
    {
        ArgumentNullException.ThrowIfNull(pull);
        var source = PullRequestSource(pull);
        var content = new PullRequestView(pull, source is not null);
        content.OpenRequested += (_, _) => Actions.OpenPullRequest(pull);
        content.CheckoutRequested += (_, _) =>
        {
            if (PullRequestSource(pull) is { } branch)
            {
                _ = Actions.CheckoutAsync(branch.Name);
            }
        };
        content.ShowRequested += (_, _) =>
        {
            if (PullRequestSource(pull) is { } branch)
            {
                ShowHistory();
                SelectCommit(branch.TargetSha);
            }
        };
        content.CopyRequested += (_, _) => _ = Actions.CopyAsync(pull.WebUrl);
        var tab = Tabs.Add(new ContentTab($"pull:{pull.Number}", "share", $"PR #{pull.Number}", content, isClosable: true));
        tab.Tip = $"#{pull.Number} {pull.Title}";
    }

    private GitRef? PullRequestSource(PullRequestInfo pull) =>
        Refs.FirstOrDefault(entry => entry.Kind == RefKind.LocalBranch && entry.Name == pull.SourceBranch)
        ?? Refs.FirstOrDefault(entry => entry.Kind == RefKind.RemoteBranch && entry.Name == $"origin/{pull.SourceBranch}");

    /// <summary>A tab with a commit inspector (opened before: that tab is selected – false).</summary>
    private (CommitInspector Inspector, bool IsNew) InspectorTab(string key, string icon, string title, string? tip)
    {
        if (Tabs.Find(key) is { Content: CommitInspector open } existing)
        {
            Tabs.Select(existing);
            return (open, false);
        }

        var inspector = new CommitInspector(Root);
        WireInspector(inspector);
        var tab = Tabs.Add(new ContentTab(key, icon, title, inspector, isClosable: true));
        tab.Tip = tip;
        tab.FocusTarget = () => inspector.Details.Files.List;
        return (inspector, true);
    }

    /// <summary>
    /// The diff of a file: a working-tree / index / conflicted file in the tab Änderungen (with staging), a file of a commit below the graph (or in
    /// the tab of that commit when one is open).
    /// </summary>
    public async Task ShowFileDiffAsync(FileChange file, ChangeListKind kind, string? sha)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (kind == ChangeListKind.Commit)
        {
            await ShowCommitFileAsync(file, sha);
            return;
        }

        if (kind == ChangeListKind.Conflicted)
        {
            // never git's combined diff ("@@@", two "+" columns): the blocks and the ways to solve them
            ShowChanges();
            StagingPanel.MarkActive(file, kind);
            await Changes.ShowConflictAsync(file);
            return;
        }

        Changes.HideConflict();
        var (request, actions) = kind switch
        {
            ChangeListKind.Unstaged => (new DiffRequest(DiffSource.WorkingTree, file.Path, file.OldPath), DiffActions.Stage | DiffActions.Discard),
            ChangeListKind.Staged => (new DiffRequest(DiffSource.Index, file.Path, file.OldPath), DiffActions.Unstage),
            _ => (new DiffRequest(DiffSource.WorkingTree, file.Path), DiffActions.None),
        };

        // Einstellungen › Git: context lines and "Leerzeichen ignorieren" of a new diff (the pane can change both for the file it shows)
        var settings = SettingsService.Get();
        request = request with { ContextLines = settings.DiffContextLines, IgnoreWhitespace = settings.DiffIgnoreWhitespace };
        ShowChanges();
        StagingPanel.MarkActive(file, kind);
        try
        {
            await Changes.Diff.ShowAsync(request, actions);
        }
        catch (Exception exception)
        {
            Message.ShowError(exception);
        }
    }

    private async Task ShowCommitFileAsync(FileChange file, string? sha)
    {
        var inspector = Tabs.Selected?.Content is CommitInspector open && (sha is null || open.Details.Sha == sha || open.Details.Comparison is not null)
            ? open
            : HistoryInspector;
        try
        {
            if (inspector == HistoryInspector)
            {
                ShowHistory();
                if (sha is not null && HistoryInspector.Details.Sha != sha)
                {
                    await ShowDetailsAsync(sha, 0);
                }
            }

            await inspector.ShowFileAsync(file);
        }
        catch (Exception exception)
        {
            Message.ShowError(exception);
        }
    }

    /// <summary>The commits that changed a file, in a tab of its own ("login.js – Verlauf").</summary>
    public Task ShowFileHistoryAsync(string path) =>
        ShowInPaneTabAsync($"history:{path}", "file-text", F("{0} – Verlauf", "{0} – History", RepoUi.SplitPath(path).Name), path, pane => pane.ShowHistoryAsync(path));

    /// <summary>Who wrote which line of a file, in a tab of its own ("login.js – Blame").</summary>
    public Task ShowBlameAsync(string path, string? sha) =>
        ShowInPaneTabAsync($"blame:{path}:{sha}", "user", $"{RepoUi.SplitPath(path).Name} – Blame", sha is null ? path : F("{0} bei {1}", "{0} at {1}", path, Short(sha)), pane => pane.ShowBlameAsync(path, sha));

    private async Task ShowInPaneTabAsync(string key, string icon, string title, string tip, Func<DiffPane, Task> show)
    {
        if (Tabs.Find(key) is { } open)
        {
            Tabs.Select(open);
            return;
        }

        // the tab's × and Ctrl/Cmd+W close it: the pane needs no × of its own
        var pane = new DiffPane(Root) { RunWrite = work => Actions.SerializeAsync(work), CanClose = false };
        var tab = Tabs.Add(new ContentTab(key, icon, title, pane, isClosable: true));
        tab.Tip = tip;
        pane.Closed += (_, _) => Tabs.Close(tab);
        pane.CommitActivated += (_, sha) => SelectCommit(sha);
        try
        {
            await show(pane);
        }
        catch (Exception exception)
        {
            Message.ShowError(exception);
        }
    }

    /// <summary>Clears the diff of the tab shown (a tab opened for a file's history or blame closes).</summary>
    public void CloseDiff()
    {
        if (Tabs.Selected is { IsClosable: true, Content: ThixGit.Views.DiffPane })
        {
            Tabs.CloseSelected();
            return;
        }

        DiffPane.Clear();
        if (IsStagingShown)
        {
            Changes.HideConflict();
            StagingPanel.ClearActive();
        }
    }

    /// <summary>After the splitter was dragged (or a share given): both rows become shares again – the window may grow or shrink later.</summary>
    private void RememberDetailsShare(double? given = null)
    {
        var graph = _historyGrid.RowDefinitions[0];
        var details = _historyGrid.RowDefinitions[2];
        var total = graph.ActualHeight + details.ActualHeight;
        var share = given ?? (total > 0 ? details.ActualHeight / total : details.Height.Value);
        share = Math.Clamp(share, SettingsService.MinHistoryDetailsShare, SettingsService.MaxHistoryDetailsShare);
        graph.Height = new GridLength(1 - share, GridUnitType.Star);
        details.Height = new GridLength(share, GridUnitType.Star);
        SettingsService.Remember(settings => settings with { HistoryDetailsShare = share });
    }

    private static string Short(string sha) => sha.Length > 7 && sha.All(Uri.IsHexDigit) ? sha[..7] : sha;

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
