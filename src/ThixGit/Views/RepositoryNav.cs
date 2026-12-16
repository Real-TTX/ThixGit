using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>The groups of a repository in the menu.</summary>
public enum SidebarSection
{
    Local,
    Remote,
    PullRequests,
    Tags,
    Stashes,
    Submodules,
    Worktrees,
}

public enum SidebarItemKind
{
    LocalBranch,
    RemoteBranch,
    PullRequest,
    Tag,
    Stash,
    Submodule,
    Worktree,
}

/// <summary>One entry of a group with what it stands for (exactly one of the sources is set, by kind).</summary>
public sealed record SidebarItem(SidebarItemKind Kind, string Name, string? Sha)
{
    public GitRef? Ref { get; init; }

    public StashInfo? Stash { get; init; }

    public PullRequestInfo? PullRequest { get; init; }

    public SubmoduleInfo? Submodule { get; init; }

    public WorktreeInfo? Worktree { get; init; }

    internal string Key => $"{Kind}:{Name}";
}

/// <summary>What the groups show; <see cref="PullRequests"/> null = no hoster account matches the remote (the group is hidden).</summary>
public sealed record RepositoryNavData
{
    public IReadOnlyList<GitRef> Refs { get; init; } = [];

    public IReadOnlyList<StashInfo> Stashes { get; init; } = [];

    public IReadOnlyList<RemoteInfo> Remotes { get; init; } = [];

    public IReadOnlyList<PullRequestInfo>? PullRequests { get; init; }

    /// <summary>Why the pull requests could not be loaded (shown in their group).</summary>
    public string? PullRequestProblem { get; init; }

    public IReadOnlyList<SubmoduleInfo> Submodules { get; init; } = [];

    public IReadOnlyList<WorktreeInfo> Worktrees { get; init; } = [];

    /// <summary>The same entries (a refresh that changed nothing builds nothing again).</summary>
    public bool SameAs(RepositoryNavData other) =>
        Refs.SequenceEqual(other.Refs) && Stashes.SequenceEqual(other.Stashes) && Remotes.SequenceEqual(other.Remotes)
        && (PullRequests is null ? other.PullRequests is null : other.PullRequests is not null && PullRequests.SequenceEqual(other.PullRequests))
        && PullRequestProblem == other.PullRequestProblem && Submodules.SequenceEqual(other.Submodules) && Worktrees.SequenceEqual(other.Worktrees);
}

/// <summary>
/// The part of the menu that belongs to the open repository (layout 2: one column instead of the menu plus a refs sidebar): the workspace like
/// SourceTree's – Änderungen with the number of changed files, Verlauf –, the Pull Requests (when an account matches the remote), then the
/// groups Branches (✓ the current one in bold, ↑/↓), Remotes (one sub group per remote), Tags, Stashes, Submodule, Worktrees: MatDesktop's menu
/// items with numbers at the right, folded per repository (remembered), a filter only in a group of more than 15 entries. A click selects
/// (the view shows the commit in Verlauf), a double click activates (checkout, apply, open), a right click asks the view for the menu.
/// Folded to a rail: the workspace and the groups as icons, a group's entries as a popup menu. All state per instance.
/// </summary>
public sealed class RepositoryNav : UserControl
{
    public const string ChangesKey = "changes";
    public const string HistoryKey = "history";

    /// <summary>At most this many entries per group are drawn (the filter finds the rest).</summary>
    public const int MaxItemsPerSection = 400;

    /// <summary>A group with more entries than this gets a filter box.</summary>
    public const int FilterThreshold = 15;

    private static readonly SidebarSection[] Order =
        [SidebarSection.PullRequests, SidebarSection.Local, SidebarSection.Remote, SidebarSection.Tags, SidebarSection.Stashes, SidebarSection.Submodules, SidebarSection.Worktrees];

    private readonly string _root;
    private readonly StackPanel _groups = new() { Spacing = 1 };
    private readonly Border _line = new() { Height = 1, Margin = new Thickness(12, 8, 12, 8) };
    private readonly HashSet<string> _collapsed;
    private readonly Dictionary<SidebarSection, Group> _groupOf = [];
    private readonly Dictionary<string, MatNavItem> _rows = [];
    private readonly Border _changesPill = NavEntry.Pill("0");

    /// <summary>The slot at the right of "Änderungen": NavEntry hides it while folded, the pill inside shows only with changes.</summary>
    private readonly Panel _changesSlot = new();
    private readonly Ellipse _changesDot = NavEntry.Dot();
    private RepositoryNavData _data = new();
    private bool _built;
    private string? _selectedKey;
    private string? _workspace = HistoryKey;
    private bool _isFolded;

    public RepositoryNav(string root)
    {
        _root = root;
        _collapsed = [.. RepositoryService.CollapsedNavGroups(root) ?? DefaultCollapsed];
        _line.Use(Border.BackgroundProperty, "Mat.Border");
        _changesPill.IsVisible = false;
        _changesSlot.Children.Add(_changesPill);
        ChangesItem = NavEntry.Create("edit", T("Änderungen", "Changes"), _changesSlot, _changesDot);
        HistoryItem = NavEntry.Create("clock", T("Verlauf", "History"));
        ToolTip.SetTip(ChangesItem, T("Änderungen: Dateien stagen und committen", "Changes: stage and commit files"));
        ToolTip.SetTip(HistoryItem, T("Verlauf: der Commit-Graph", "History: the commit graph"));
        ChangesItem.Click += (_, _) => RequestWorkspace(ChangesKey);
        HistoryItem.Click += (_, _) => RequestWorkspace(HistoryKey);
        // the workspace (SourceTree's) apart from the groups by a line – in the full menu and in the rail
        Content = new StackPanel { Spacing = 2, Children = { ChangesItem, HistoryItem, _line, _groups } };
        AutomationProperties.SetName(this, "Repository");
        Paint();
    }

    /// <summary>The groups folded by default (a repository without a remembered state).</summary>
    public static IReadOnlyList<string> DefaultCollapsed { get; } = [nameof(SidebarSection.Tags), nameof(SidebarSection.Stashes)];

    public MatNavItem ChangesItem { get; }

    public MatNavItem HistoryItem { get; }

    /// <summary>The entries drawn per group right now (after the filter; tests).</summary>
    public Dictionary<SidebarSection, List<SidebarItem>> Shown { get; } = [];

    /// <summary>The numbers of the groups (all entries, not only the filtered ones).</summary>
    public Dictionary<SidebarSection, int> Counts { get; } = [];

    public SidebarItem? SelectedItem { get; private set; }

    /// <summary>The number beside "Änderungen".</summary>
    public string? ChangesText => _changesPill.IsVisible ? ((TextBlock)_changesPill.Child!).Text : null;

    /// <summary>The menu is folded to a rail: only the icons.</summary>
    public bool IsFolded
    {
        get => _isFolded;
        set
        {
            if (_isFolded == value)
            {
                return;
            }

            _isFolded = value;
            Rebuild();
        }
    }

    /// <summary>"Änderungen" or "Verlauf" was chosen (<see cref="ChangesKey"/>, <see cref="HistoryKey"/>).</summary>
    public event EventHandler<string>? WorkspaceRequested;

    public event EventHandler<SidebarItem>? ItemSelected;

    public event EventHandler<SidebarItem>? ItemActivated;

    public event EventHandler<(SidebarItem Item, Control Anchor)>? ItemContextRequested;

    public void Update(RepositoryNavData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (_built && data.SameAs(_data))
        {
            return;
        }

        _data = data;
        // a refresh in the background (auto fetch, the watcher) must not take the cursor out of a group's filter box
        var typing = _groupOf.Values.FirstOrDefault(group => group.Filter.IsFocused);
        var caret = typing?.Filter.CaretIndex ?? 0;
        Rebuild();
        if (typing is { Filter.IsVisible: true } && !typing.Filter.IsFocused)
        {
            typing.Filter.Focus();
            typing.Filter.CaretIndex = Math.Min(caret, (typing.Filter.Text ?? "").Length);
        }
    }

    /// <summary>The number of changed files beside "Änderungen" (a warning with conflicts or while a merge / rebase runs).</summary>
    public void SetChanges(int files, int conflicts, bool operationRunning)
    {
        var state = conflicts > 0 || operationRunning ? TabBadgeState.Warning : files > 0 ? TabBadgeState.Accent : TabBadgeState.Quiet;
        NavEntry.SetPill(_changesPill, files.ToString(System.Globalization.CultureInfo.InvariantCulture), state);
        // the pill itself: only with changes; its slot (NavEntry) hides while the menu is folded – the dot stands for it there
        _changesPill.IsVisible = files > 0;
        _changesDot.Tag = files > 0 || operationRunning;
        _changesDot.Use(Shape.FillProperty, state == TabBadgeState.Warning ? "Mat.Warning" : "Mat.Accent");
        _changesDot.IsVisible = _isFolded && _changesDot.Tag is true;
        ToolTip.SetTip(ChangesItem, conflicts > 0
            ? F("Änderungen: {0} zu lösen", "Changes: {0} to resolve", Texts.Count(conflicts, T("Konflikt", "conflict"), T("Konflikte", "conflicts")))
            : files > 0 ? F("Änderungen: {0} geändert", "Changes: {0} changed", Texts.Count(files, T("Datei", "file"), T("Dateien", "files"))) : T("Änderungen: die Arbeitskopie ist sauber", "Changes: the working tree is clean"));
    }

    /// <summary>Which part of the repository shows (the view's tab): Änderungen, Verlauf or null (a tab opened later).</summary>
    public void SetWorkspace(string? key)
    {
        _workspace = key;
        if (key == ChangesKey)
        {
            _selectedKey = null;
            SelectedItem = null;
        }

        Paint();
    }

    /// <summary>The menu does not stand for the repository's view now (another page shows): nothing is current until <see cref="Activate"/>.</summary>
    public void ClearCurrent()
    {
        IsActive = false;
        Paint();
    }

    /// <summary>The repository's view is the page (again): the tab shown is marked.</summary>
    public void Activate(string? workspace)
    {
        IsActive = true;
        SetWorkspace(workspace);
    }

    /// <summary>The repository's view is the page: its tab (and a chosen entry) is marked as current.</summary>
    public bool IsActive { get; private set; } = true;

    public bool IsCollapsed(SidebarSection section) => _collapsed.Contains(section.ToString());

    public void SetCollapsed(SidebarSection section, bool collapsed) => SetCollapsed(section.ToString(), collapsed);

    /// <summary>Marks an entry as selected without raising events.</summary>
    public void Select(SidebarItem? item)
    {
        _selectedKey = item?.Key;
        SelectedItem = item;
        Paint();
    }

    /// <summary>The menu item of an entry (tests: context menus, clicks).</summary>
    public MatNavItem? RowOf(SidebarItem item) => _rows.GetValueOrDefault(item.Key);

    /// <summary>The header of a group (tests).</summary>
    public MatNavItem? HeaderOf(SidebarSection section) => _groupOf.TryGetValue(section, out var group) && group.Panel.Parent is not null ? group.Header : null;

    /// <summary>The filter box of a group (null: the group is small enough without one).</summary>
    public TextBox? FilterOf(SidebarSection section) => _groupOf.TryGetValue(section, out var group) && group.Filter.IsVisible ? group.Filter : null;

    /// <summary>What a click raises (tests).</summary>
    public void Choose(SidebarItem item)
    {
        IsActive = true;
        Select(item);
        ItemSelected?.Invoke(this, item);
    }

    /// <summary>What a double click raises (tests).</summary>
    public void Activate(SidebarItem item) => ItemActivated?.Invoke(this, item);

    private void RequestWorkspace(string key)
    {
        _selectedKey = null;
        SelectedItem = null;
        _workspace = key;
        IsActive = true;
        Paint();
        WorkspaceRequested?.Invoke(this, key);
    }

    private void SetCollapsed(string key, bool collapsed)
    {
        if (collapsed ? _collapsed.Add(key) : _collapsed.Remove(key))
        {
            RepositoryService.RememberCollapsedNavGroups(_root, _collapsed);
            Rebuild();
        }
    }

    private void Paint()
    {
        ChangesItem.IsCurrent = IsActive && _workspace == ChangesKey;
        HistoryItem.IsCurrent = IsActive && _workspace == HistoryKey && _selectedKey is null;
        foreach (var (key, row) in _rows)
        {
            row.IsCurrent = IsActive && _workspace != ChangesKey && key == _selectedKey;
        }
    }

    // ---- building -----------------------------------------------------------------------------------------------------

    private void Rebuild()
    {
        _built = true;
        _groups.Children.Clear();
        _rows.Clear();
        Shown.Clear();
        Counts.Clear();
        ChangesItem.IsFolded = HistoryItem.IsFolded = _isFolded;
        _changesDot.IsVisible = _isFolded && _changesDot.Tag is true;
        foreach (var section in Order)
        {
            var all = Entries(section);
            if (all is null)
            {
                continue;
            }

            Counts[section] = all.Count;
            if (all.Count == 0 && section is SidebarSection.Tags or SidebarSection.Stashes)
            {
                // empty tags and stashes take no row (the counts stay for whoever asks)
                Shown[section] = [];
                continue;
            }

            if (all.Count == 0 && section == SidebarSection.Remote && _data.Remotes.Count == 0)
            {
                // no remote: one quiet line instead of a group
                if (!_isFolded)
                {
                    var none = Note(T("Kein Remote eingerichtet", "No remote set up"));
                    none.Margin = new Thickness(14, 4, 8, 4);
                    _groups.Children.Add(none);
                }

                Shown[section] = [];
                continue;
            }

            var group = GroupOf(section);
            _groups.Children.Add(group.Panel);
            BuildGroup(group, all);
        }

        SelectedItem = _selectedKey is null ? null : Shown.Values.SelectMany(list => list).FirstOrDefault(item => item.Key == _selectedKey) ?? SelectedItem;
        Paint();
    }

    /// <summary>The entries of a group (null: the group is not shown – no account for pull requests, no submodules, one worktree).</summary>
    private List<SidebarItem>? Entries(SidebarSection section)
    {
        switch (section)
        {
            case SidebarSection.PullRequests:
                return _data.PullRequests?.OrderByDescending(pull => pull.UpdatedAt)
                    .Select(pull => new SidebarItem(SidebarItemKind.PullRequest, $"#{pull.Number} {pull.Title}", null) { PullRequest = pull }).ToList();
            case SidebarSection.Local:
                return _data.Refs.Where(item => item.Kind == RefKind.LocalBranch).OrderByDescending(item => item.IsCurrent).ThenBy(item => item.Name, NaturalComparer.Instance)
                    .Select(item => new SidebarItem(SidebarItemKind.LocalBranch, item.Name, item.TargetSha) { Ref = item }).ToList();
            case SidebarSection.Remote:
                return _data.Refs.Where(item => item.Kind == RefKind.RemoteBranch).OrderBy(item => item.Name, NaturalComparer.Instance)
                    .Select(item => new SidebarItem(SidebarItemKind.RemoteBranch, item.Name, item.TargetSha) { Ref = item }).ToList();
            case SidebarSection.Tags:
                return _data.Refs.Where(item => item.Kind == RefKind.Tag).OrderByDescending(item => item.Name, NaturalComparer.Instance)
                    .Select(item => new SidebarItem(SidebarItemKind.Tag, item.Name, item.TargetSha) { Ref = item }).ToList();
            case SidebarSection.Stashes:
                return _data.Stashes.Select(stash => new SidebarItem(SidebarItemKind.Stash, $"stash@{{{stash.Index}}}", stash.Sha) { Stash = stash }).ToList();
            case SidebarSection.Submodules:
                return _data.Submodules.Count == 0 ? null
                    : _data.Submodules.Select(module => new SidebarItem(SidebarItemKind.Submodule, module.Path, module.Sha) { Submodule = module }).ToList();
            default:
                return _data.Worktrees.Count <= 1 ? null
                    : _data.Worktrees.Select(tree => new SidebarItem(SidebarItemKind.Worktree, tree.Path, tree.HeadSha) { Worktree = tree }).ToList();
        }
    }

    private void BuildGroup(Group group, List<SidebarItem> all)
    {
        var section = group.Section;
        var collapsed = IsCollapsed(section);
        group.Header.IsFolded = _isFolded;
        group.Count.Text = all.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        group.Chevron.Icon = collapsed ? "chevron-right" : "chevron-down";
        AutomationProperties.SetName(group.Header, $"{group.Title} ({all.Count}) – {(collapsed ? T("aufklappen", "expand") : T("zuklappen", "collapse"))}");
        ToolTip.SetTip(group.Header, _isFolded ? $"{group.Title} ({all.Count})" : null);
        group.Entries.Children.Clear();
        group.Filter.IsVisible = !_isFolded && !collapsed && all.Count > FilterThreshold;
        if (!group.Filter.IsVisible && (group.Filter.Text ?? "").Length > 0)
        {
            group.Filter.Text = "";
        }

        var filter = group.Filter.IsVisible ? (group.Filter.Text ?? "").Trim() : "";
        var shown = filter.Length == 0 ? all : all.Where(item => Matches(item, filter)).ToList();
        Shown[section] = shown;
        group.Entries.IsVisible = !_isFolded && !collapsed;
        if (_isFolded || collapsed)
        {
            return;
        }

        if (section == SidebarSection.PullRequests && _data.PullRequestProblem is { } problem)
        {
            group.Entries.Children.Add(Note(problem));
            return;
        }

        if (section == SidebarSection.Remote)
        {
            BuildRemotes(group, all, shown);
            return;
        }

        if (shown.Count == 0)
        {
            group.Entries.Children.Add(Note(all.Count == 0 ? EmptyText(section) : T("Kein Treffer", "No match")));
            return;
        }

        foreach (var item in shown.Take(MaxItemsPerSection))
        {
            group.Entries.Children.Add(Row(item, 14));
        }

        AddMore(group, shown.Count);
    }

    private void BuildRemotes(Group group, List<SidebarItem> all, List<SidebarItem> shown)
    {
        var names = _data.Remotes.Select(remote => remote.Name).Union(all.Select(item => item.Ref!.Remote ?? "").Where(name => name.Length > 0)).ToList();
        if (names.Count == 0)
        {
            group.Entries.Children.Add(Note(EmptyText(SidebarSection.Remote)));
            return;
        }

        foreach (var remote in names)
        {
            var key = $"remote:{remote}";
            var open = !_collapsed.Contains(key);
            var count = NavEntry.Count(all.Count(item => item.Ref!.Remote == remote).ToString(System.Globalization.CultureInfo.InvariantCulture));
            var chevron = new MatIcon { Icon = open ? "chevron-down" : "chevron-right", Size = 13, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
            var header = NavEntry.Create("server", remote, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { count, chevron } }, small: true);
            header.Margin = new Thickness(14, 0, 0, 0);
            header.FontWeight = FontWeight.SemiBold;
            AutomationProperties.SetName(header, $"Remote {remote}");
            header.Click += (_, _) => SetCollapsed(key, open);
            group.Entries.Children.Add(header);
            if (!open)
            {
                continue;
            }

            var branches = shown.Where(item => item.Ref!.Remote == remote).ToList();
            foreach (var item in branches.Take(MaxItemsPerSection))
            {
                group.Entries.Children.Add(Row(item, 28));
            }

            AddMore(group, branches.Count);
        }
    }

    private Group GroupOf(SidebarSection section)
    {
        if (_groupOf.TryGetValue(section, out var known))
        {
            return known;
        }

        var (icon, title) = section switch
        {
            SidebarSection.PullRequests => ("share", T("Pull Requests", "Pull requests")),
            SidebarSection.Local => ("git", "Branches"),
            SidebarSection.Remote => ("network", "Remotes"),
            SidebarSection.Tags => ("tag", "Tags"),
            SidebarSection.Stashes => ("archive", "Stashes"),
            SidebarSection.Submodules => ("box", T("Submodule", "Submodules")),
            _ => ("folder", "Worktrees"),
        };
        var count = NavEntry.Count();
        var chevron = new MatIcon { Size = 14, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        var header = NavEntry.Create(icon, title, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { count, chevron } });
        var filter = new TextBox { Watermark = F("{0} filtern", "Filter {0}", IsGerman ? title : title.ToLowerInvariant()), Margin = new Thickness(14, 2, 4, 4), IsVisible = false }.Themed("MatSearchBox");
        AutomationProperties.SetName(filter, F("{0} filtern", "Filter {0}", IsGerman ? title : title.ToLowerInvariant()));
        var entries = new StackPanel { Spacing = 1 };
        var group = new Group(section, title, header, count, chevron, filter, entries, new StackPanel { Spacing = 1, Children = { header, filter, entries } });
        header.Click += (_, _) =>
        {
            if (_isFolded)
            {
                ShowFoldedMenu(group);
                return;
            }

            SetCollapsed(section, !IsCollapsed(section));
        };
        filter.TextChanged += (_, _) =>
        {
            if (Entries(section) is { } all)
            {
                BuildGroup(group, all);
                Paint();
            }
        };
        _groupOf[section] = group;
        return group;
    }

    /// <summary>Folded to a rail: a group's entries as a popup menu (a click selects like the entry would).</summary>
    private void ShowFoldedMenu(Group group)
    {
        var all = Entries(group.Section) ?? [];
        var menu = new MenuFlyout { Placement = PlacementMode.RightEdgeAlignedTop };
        foreach (var item in all.Take(40))
        {
            var (icon, text, _) = Describe(item);
            var entry = RepoUi.Item(item.Kind == SidebarItemKind.RemoteBranch ? item.Name : text, item.Ref?.IsCurrent == true ? "check" : icon, () => Choose(item));
            menu.Items.Add(entry);
        }

        if (all.Count > 40)
        {
            menu.Items.Add(RepoUi.Item(F("… und {0} weitere – Menü öffnen ({1}+B)", "… and {0} more – open the menu ({1}+B)", all.Count - 40, Ui.CommandKey.Name), null, null, enabled: false));
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add(RepoUi.Item(EmptyText(group.Section), null, null, enabled: false));
        }

        menu.ShowAt(group.Header);
    }

    private MatNavItem Row(SidebarItem item, double indent)
    {
        var (icon, text, tip) = Describe(item);
        var isCurrent = item.Ref?.IsCurrent == true || item.Worktree?.IsCurrent == true;
        var row = NavEntry.Create(isCurrent ? "check" : icon, text, Badges(item), small: true);
        row.Margin = new Thickness(indent, 0, 0, 0);
        if (isCurrent)
        {
            row.FontWeight = FontWeight.SemiBold;
        }

        ToolTip.SetTip(row, tip);
        AutomationProperties.SetName(row, text);
        row.Click += (_, _) => Choose(item);
        row.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            ItemActivated?.Invoke(this, item);
        };
        row.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            Select(item);
            ItemContextRequested?.Invoke(this, (item, row));
        };
        _rows[item.Key] = row;
        return row;
    }

    private static bool Matches(SidebarItem item, string filter) =>
        item.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || item.Stash?.Message.Contains(filter, StringComparison.OrdinalIgnoreCase) == true
        || item.PullRequest?.SourceBranch.Contains(filter, StringComparison.OrdinalIgnoreCase) == true
        || item.Worktree?.Branch?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;

    private static void AddMore(Group group, int count)
    {
        if (count > MaxItemsPerSection)
        {
            group.Entries.Children.Add(Note(F("… und {0} weitere – filtern hilft", "… and {0} more – filtering helps", count - MaxItemsPerSection)));
        }
    }

    private static TextBlock Note(string text)
    {
        var note = RepoUi.Faint(text);
        note.Margin = new Thickness(40, 2, 8, 6);
        note.TextWrapping = TextWrapping.Wrap;
        return note;
    }

    private static string EmptyText(SidebarSection section) => section switch
    {
        SidebarSection.Local => T("Noch keine Branches", "No branches yet"),
        SidebarSection.Remote => T("Kein Remote eingerichtet", "No remote set up"),
        SidebarSection.Tags => T("Keine Tags", "No tags"),
        SidebarSection.Stashes => T("Keine Stashes", "No stashes"),
        SidebarSection.PullRequests => T("Keine offenen Pull Requests", "No open pull requests"),
        _ => T("Leer", "Empty"),
    };

    internal static (string Icon, string Text, string Tip) Describe(SidebarItem item)
    {
        switch (item.Kind)
        {
            case SidebarItemKind.LocalBranch:
                var local = item.Ref!;
                var upstream = local.Upstream is null ? T("kein Upstream", "no upstream") : local.IsUpstreamGone ? F("{0} (auf dem Remote gelöscht)", "{0} (deleted on the remote)", local.Upstream) : local.Upstream;
                return ("git", local.Name, F("{0}\nUpstream: {1}\nKlick: im Verlauf zeigen · Doppelklick: auschecken", "{0}\nUpstream: {1}\nClick: show in history · Double-click: check out", local.Name, upstream));
            case SidebarItemKind.RemoteBranch:
                var remote = item.Ref!;
                var shortName = remote.Remote is { } prefix && remote.Name.StartsWith(prefix + "/", StringComparison.Ordinal) ? remote.Name[(prefix.Length + 1)..] : remote.Name;
                return ("cloud", shortName, F("{0}\nDoppelklick: als lokalen Branch auschecken", "{0}\nDouble-click: check out as a local branch", remote.Name));
            case SidebarItemKind.PullRequest:
                var pull = item.PullRequest!;
                return ("share", item.Name, $"#{pull.Number} {pull.Title}\n{pull.SourceBranch} → {pull.TargetBranch} · {pull.Author}{(pull.IsDraft ? T(" · Entwurf", " · Draft") : "")}\n{T("Doppelklick: im Browser öffnen", "Double-click: open in browser")}");
            case SidebarItemKind.Tag:
                var tag = item.Ref!;
                return ("tag", tag.Name, tag.TagMessage is { Length: > 0 } message ? $"{tag.Name}\n{message.Trim()}" : tag.Name);
            case SidebarItemKind.Stash:
                var stash = item.Stash!;
                return ("archive", StashText(stash.Message), $"{item.Name} · {Ui.FormatDateTime(stash.When)}\n{stash.Message}\n{T("Doppelklick: anwenden", "Double-click: apply")}");
            case SidebarItemKind.Submodule:
                var module = item.Submodule!;
                return ("box", module.Path, $"{module.Path}\n{module.Url}\n{SubmoduleStateText(module.State)}\n{T("Doppelklick: öffnen", "Double-click: open")}");
            default:
                var tree = item.Worktree!;
                var folder = System.IO.Path.GetFileName(tree.Path.TrimEnd('/', '\\'));
                return ("folder", tree.Branch is { } branch ? $"{branch}  ·  {folder}" : folder,
                    $"{tree.Path}\n{(tree.IsMain ? T("Haupt-Arbeitskopie", "Main worktree") : T("Weitere Arbeitskopie", "Linked worktree"))}{(tree.IsLocked ? T(" · gesperrt", " · locked") : "")}\n{T("Doppelklick: öffnen", "Double-click: open")}");
        }
    }

    /// <summary>"WIP on main: 1a2b3c4 Subject" → "Subject" (git's default message is long and says little).</summary>
    internal static string StashText(string message)
    {
        foreach (var prefix in new[] { "WIP on ", "On " })
        {
            if (message.StartsWith(prefix, StringComparison.Ordinal) && message.IndexOf(": ", StringComparison.Ordinal) is var colon and > 0)
            {
                var rest = message[(colon + 2)..];
                return prefix == "WIP on " && rest.Length > 8 && rest[7] == ' ' && rest[..7].All(Uri.IsHexDigit) ? rest[8..] : rest;
            }
        }

        return message;
    }

    private static string SubmoduleStateText(SubmoduleState state) => state switch
    {
        SubmoduleState.Modified => T("Auf einem anderen Commit als eingetragen", "On a different commit than recorded"),
        SubmoduleState.NotInitialized => T("Nicht initialisiert", "Not initialized"),
        SubmoduleState.Conflict => T("Konflikt", "Conflict"),
        _ => T("Aktuell", "Up to date"),
    };

    private static StackPanel? Badges(SidebarItem item)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (item.Ref is { Kind: RefKind.LocalBranch } branch)
        {
            // to push in the accent, to pull in info's blue – told apart at a glance
            if (branch.Ahead > 0)
            {
                panel.Children.Add(NavEntry.Pill($"↑{branch.Ahead}", F("{0} noch nicht gepusht", "{0} not pushed yet", Texts.Count(branch.Ahead, T("Commit", "commit"), T("Commits", "commits"))), TabBadgeState.Accent));
            }

            if (branch.Behind > 0)
            {
                panel.Children.Add(NavEntry.Pill($"↓{branch.Behind}", F("{0} auf dem Remote, noch nicht geholt", "{0} on the remote, not pulled yet", Texts.Count(branch.Behind, T("Commit", "commit"), T("Commits", "commits"))), TabBadgeState.Info));
            }

            if (branch.IsUpstreamGone)
            {
                panel.Children.Add(NavEntry.Pill(T("weg", "gone"), T("Der Upstream wurde auf dem Remote gelöscht", "The upstream was deleted on the remote"), TabBadgeState.Warning));
            }
        }
        else if (item.PullRequest is { IsDraft: true })
        {
            // a small icon, not a word: the title keeps the room (the whole title is the tooltip)
            var draft = new MatIcon { Icon = "edit", Size = 13, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
            ToolTip.SetTip(draft, T("Entwurf", "Draft"));
            AutomationProperties.SetName(draft, T("Entwurf", "Draft"));
            panel.Children.Add(draft);
        }
        else if (item.Submodule is { State: not SubmoduleState.Current } module)
        {
            panel.Children.Add(NavEntry.Pill(module.State == SubmoduleState.NotInitialized ? T("neu", "new") : "≠", SubmoduleStateText(module.State)));
        }
        else if (item.Stash is { } stash)
        {
            panel.Children.Add(RepoUi.Faint(Texts.Ago(stash.When)));
        }

        return panel.Children.Count == 0 ? null : panel;
    }

    /// <summary>One group: its header (icon, title, number, chevron), the filter and the entries.</summary>
    private sealed record Group(SidebarSection Section, string Title, MatNavItem Header, TextBlock Count, MatIcon Chevron, TextBox Filter, StackPanel Entries, StackPanel Panel);

    /// <summary>Names with numbers in order (v1.10 after v1.9, feature/2 before feature/10).</summary>
    internal sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? left, string? right)
        {
            left ??= "";
            right ??= "";
            int i = 0, j = 0;
            while (i < left.Length && j < right.Length)
            {
                if (char.IsDigit(left[i]) && char.IsDigit(right[j]))
                {
                    var startI = i;
                    var startJ = j;
                    while (i < left.Length && char.IsDigit(left[i]))
                    {
                        i++;
                    }

                    while (j < right.Length && char.IsDigit(right[j]))
                    {
                        j++;
                    }

                    var numberI = left[startI..i].TrimStart('0');
                    var numberJ = right[startJ..j].TrimStart('0');
                    var byLength = numberI.Length.CompareTo(numberJ.Length);
                    if (byLength != 0)
                    {
                        return byLength;
                    }

                    var byDigits = string.CompareOrdinal(numberI, numberJ);
                    if (byDigits != 0)
                    {
                        return byDigits;
                    }

                    continue;
                }

                var byChar = char.ToLowerInvariant(left[i]).CompareTo(char.ToLowerInvariant(right[j]));
                if (byChar != 0)
                {
                    return byChar;
                }

                i++;
                j++;
            }

            return (left.Length - i).CompareTo(right.Length - j);
        }
    }
}
