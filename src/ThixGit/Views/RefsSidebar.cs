using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>The sections of the refs sidebar.</summary>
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

/// <summary>One entry of the sidebar with what it stands for (exactly one of the sources is set, by kind).</summary>
public sealed record SidebarItem(SidebarItemKind Kind, string Name, string? Sha)
{
    public GitRef? Ref { get; init; }

    public StashInfo? Stash { get; init; }

    public PullRequestInfo? PullRequest { get; init; }

    public SubmoduleInfo? Submodule { get; init; }

    public WorktreeInfo? Worktree { get; init; }

    internal string Key => $"{Kind}:{Name}";
}

/// <summary>What the sidebar shows; <see cref="PullRequests"/> null = no hoster account matches the remote (the section is hidden).</summary>
public sealed record RefsSidebarData
{
    public IReadOnlyList<GitRef> Refs { get; init; } = [];

    public IReadOnlyList<StashInfo> Stashes { get; init; } = [];

    public IReadOnlyList<RemoteInfo> Remotes { get; init; } = [];

    public IReadOnlyList<PullRequestInfo>? PullRequests { get; init; }

    /// <summary>Why the pull requests could not be loaded (shown in their section).</summary>
    public string? PullRequestProblem { get; init; }

    public IReadOnlyList<SubmoduleInfo> Submodules { get; init; } = [];

    public IReadOnlyList<WorktreeInfo> Worktrees { get; init; } = [];
}

/// <summary>
/// The left column of a repository view: LOKAL, REMOTE (one group per remote), PULL REQUESTS (when an account matches the remote), TAGS,
/// STASHES, SUBMODULE, WORKTREES – collapsible sections with counts, ahead/behind badges (↑2 ↓1), a filter box, icons. A click selects (the
/// view selects the commit in the graph), a double click activates (checkout, apply stash, open worktree), a right click asks the view for
/// the menu. All state is per instance.
/// </summary>
public sealed class RefsSidebar : UserControl
{
    /// <summary>At most this many entries per section are drawn (the filter finds the rest).</summary>
    public const int MaxItemsPerSection = 400;

    private readonly StackPanel _sections = new() { Margin = new Thickness(6, 2, 6, 16) };
    private readonly HashSet<SidebarSection> _collapsed = [];
    private readonly HashSet<string> _collapsedRemotes = [];
    private readonly Dictionary<string, Border> _rows = [];
    private RefsSidebarData _data = new();
    private string? _selectedKey;

    public RefsSidebar()
    {
        FilterBox.TextChanged += (_, _) => Rebuild();
        AutomationProperties.SetName(FilterBox, "Seitenleiste filtern");
        FilterBox.Margin = new Thickness(12, 12, 12, 8);
        var scroll = new ScrollViewer { Content = _sections, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var dock = new DockPanel();
        DockPanel.SetDock(FilterBox, Dock.Top);
        dock.Children.Add(FilterBox);
        dock.Children.Add(scroll);
        Content = dock;
        this.Use(BackgroundProperty, "Mat.Surface2");
        AutomationProperties.SetName(this, "Branches, Tags und Stashes");
    }

    public TextBox FilterBox { get; } = new TextBox { Watermark = "Filtern" }.Themed("MatSearchBox");

    /// <summary>The items drawn per section right now (after the filter; tests).</summary>
    public Dictionary<SidebarSection, List<SidebarItem>> Shown { get; } = [];

    /// <summary>The counts in the section headers (all items, not only the filtered ones).</summary>
    public Dictionary<SidebarSection, int> Counts { get; } = [];

    public SidebarItem? SelectedItem { get; private set; }

    public event EventHandler<SidebarItem>? ItemSelected;

    public event EventHandler<SidebarItem>? ItemActivated;

    public event EventHandler<(SidebarItem Item, Control Anchor)>? ItemContextRequested;

    public void Update(RefsSidebarData data)
    {
        _data = data;
        Rebuild();
    }

    public bool IsCollapsed(SidebarSection section) => _collapsed.Contains(section);

    public void SetCollapsed(SidebarSection section, bool collapsed)
    {
        if (collapsed ? _collapsed.Add(section) : _collapsed.Remove(section))
        {
            Rebuild();
        }
    }

    /// <summary>Marks an item as selected (the graph selected its commit) without raising events.</summary>
    public void Select(SidebarItem? item)
    {
        _selectedKey = item?.Key;
        SelectedItem = item;
        foreach (var (key, row) in _rows)
        {
            Paint(row, key == _selectedKey, hover: false);
        }
    }

    /// <summary>The control of an item (tests: context menus, clicks).</summary>
    public Control? RowOf(SidebarItem item) => _rows.GetValueOrDefault(item.Key);

    /// <summary>Raises what a double click raises (tests).</summary>
    public void Activate(SidebarItem item) => ItemActivated?.Invoke(this, item);

    private void Rebuild()
    {
        _sections.Children.Clear();
        _rows.Clear();
        Shown.Clear();
        Counts.Clear();
        var filter = (FilterBox.Text ?? "").Trim();
        bool Matches(string text) => filter.Length == 0 || text.Contains(filter, StringComparison.OrdinalIgnoreCase);

        var locals = _data.Refs.Where(item => item.Kind == RefKind.LocalBranch).OrderByDescending(item => item.IsCurrent).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => new SidebarItem(SidebarItemKind.LocalBranch, item.Name, item.TargetSha) { Ref = item }).ToList();
        AddSection(SidebarSection.Local, "Lokal", locals, locals.Where(item => Matches(item.Name)).ToList());

        var remotes = _data.Refs.Where(item => item.Kind == RefKind.RemoteBranch).ToList();
        var remoteNames = _data.Remotes.Select(remote => remote.Name).Union(remotes.Select(item => item.Remote ?? "").Where(name => name.Length > 0)).ToList();
        var remoteItems = remotes.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => new SidebarItem(SidebarItemKind.RemoteBranch, item.Name, item.TargetSha) { Ref = item }).ToList();
        AddRemoteSection(remoteNames, remoteItems, remoteItems.Where(item => Matches(item.Name)).ToList());

        if (_data.PullRequests is { } pulls)
        {
            var items = pulls.OrderByDescending(pull => pull.UpdatedAt)
                .Select(pull => new SidebarItem(SidebarItemKind.PullRequest, $"#{pull.Number} {pull.Title}", null) { PullRequest = pull }).ToList();
            AddSection(SidebarSection.PullRequests, "Pull Requests", items, items.Where(item => Matches(item.Name) || Matches(item.PullRequest!.SourceBranch)).ToList(),
                _data.PullRequestProblem ?? (items.Count == 0 ? "Keine offenen Pull Requests" : null));
        }

        var tags = _data.Refs.Where(item => item.Kind == RefKind.Tag).OrderByDescending(item => item.Name, NaturalComparer.Instance)
            .Select(item => new SidebarItem(SidebarItemKind.Tag, item.Name, item.TargetSha) { Ref = item }).ToList();
        AddSection(SidebarSection.Tags, "Tags", tags, tags.Where(item => Matches(item.Name)).ToList());

        var stashes = _data.Stashes.Select(stash => new SidebarItem(SidebarItemKind.Stash, $"stash@{{{stash.Index}}}", stash.Sha) { Stash = stash }).ToList();
        AddSection(SidebarSection.Stashes, "Stashes", stashes, stashes.Where(item => Matches(item.Stash!.Message) || Matches(item.Name)).ToList());

        if (_data.Submodules.Count > 0)
        {
            var submodules = _data.Submodules.Select(module => new SidebarItem(SidebarItemKind.Submodule, module.Path, module.Sha) { Submodule = module }).ToList();
            AddSection(SidebarSection.Submodules, "Submodule", submodules, submodules.Where(item => Matches(item.Name)).ToList());
        }

        if (_data.Worktrees.Count > 1)
        {
            var worktrees = _data.Worktrees.Select(tree => new SidebarItem(SidebarItemKind.Worktree, tree.Path, tree.HeadSha) { Worktree = tree }).ToList();
            AddSection(SidebarSection.Worktrees, "Worktrees", worktrees, worktrees.Where(item => Matches(item.Name) || Matches(item.Worktree!.Branch ?? "")).ToList());
        }

        SelectedItem = _selectedKey is null ? null : Shown.Values.SelectMany(list => list).FirstOrDefault(item => item.Key == _selectedKey);
    }

    private void AddSection(SidebarSection section, string title, List<SidebarItem> all, List<SidebarItem> shown, string? emptyText = null)
    {
        Counts[section] = all.Count;
        Shown[section] = shown;
        var collapsed = _collapsed.Contains(section);
        _sections.Children.Add(SectionHeader(section, title, all.Count, collapsed));
        if (collapsed)
        {
            return;
        }

        if (shown.Count == 0)
        {
            var empty = RepoUi.Faint(emptyText ?? (all.Count == 0 ? EmptyText(section) : "Kein Treffer"));
            empty.Margin = new Thickness(30, 2, 8, 6);
            empty.TextWrapping = TextWrapping.Wrap;
            _sections.Children.Add(empty);
            return;
        }

        foreach (var item in shown.Take(MaxItemsPerSection))
        {
            _sections.Children.Add(Row(item, indent: 0));
        }

        AddMore(shown.Count);
    }

    private void AddRemoteSection(List<string> remoteNames, List<SidebarItem> all, List<SidebarItem> shown)
    {
        Counts[SidebarSection.Remote] = all.Count;
        Shown[SidebarSection.Remote] = shown;
        var collapsed = _collapsed.Contains(SidebarSection.Remote);
        _sections.Children.Add(SectionHeader(SidebarSection.Remote, "Remote", all.Count, collapsed));
        if (collapsed)
        {
            return;
        }

        if (remoteNames.Count == 0)
        {
            var empty = RepoUi.Faint(EmptyText(SidebarSection.Remote));
            empty.Margin = new Thickness(30, 2, 8, 6);
            _sections.Children.Add(empty);
            return;
        }

        foreach (var remote in remoteNames)
        {
            var branches = shown.Where(item => item.Ref!.Remote == remote).ToList();
            var open = !_collapsedRemotes.Contains(remote);
            _sections.Children.Add(RemoteHeader(remote, all.Count(item => item.Ref!.Remote == remote), open));
            if (!open)
            {
                continue;
            }

            foreach (var item in branches.Take(MaxItemsPerSection))
            {
                _sections.Children.Add(Row(item, indent: 16));
            }

            AddMore(branches.Count);
        }
    }

    private void AddMore(int count)
    {
        if (count <= MaxItemsPerSection)
        {
            return;
        }

        var more = RepoUi.Faint($"… und {count - MaxItemsPerSection} weitere – filtern hilft");
        more.Margin = new Thickness(30, 2, 8, 6);
        _sections.Children.Add(more);
    }

    private static string EmptyText(SidebarSection section) => section switch
    {
        SidebarSection.Local => "Noch keine Branches",
        SidebarSection.Remote => "Kein Remote eingerichtet",
        SidebarSection.Tags => "Keine Tags",
        SidebarSection.Stashes => "Keine Stashes",
        _ => "Leer",
    };

    private Control SectionHeader(SidebarSection section, string title, int count, bool collapsed)
    {
        var chevron = new MatIcon { Icon = collapsed ? "chevron-right" : "chevron-down", Size = 13, VerticalAlignment = VerticalAlignment.Center }
            .Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        var caption = RepoUi.Caption(title);
        var countText = RepoUi.Faint(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        countText.Margin = new Thickness(0, 0, 4, 0);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Height = 30, Margin = new Thickness(0, 8, 0, 2) };
        chevron.Margin = new Thickness(6, 0, 8, 0);
        grid.Children.Add(chevron);
        Grid.SetColumn(caption, 1);
        grid.Children.Add(caption);
        Grid.SetColumn(countText, 2);
        grid.Children.Add(countText);
        var header = new Border { Child = grid, Cursor = new Cursor(StandardCursorType.Hand) }.Use(Border.CornerRadiusProperty, "Mat.RadiusSm");
        header.Use(Border.BackgroundProperty, "Mat.Surface2");
        header.PointerEntered += (_, _) => header.Use(Border.BackgroundProperty, "Mat.Surface3");
        header.PointerExited += (_, _) => header.Use(Border.BackgroundProperty, "Mat.Surface2");
        header.Tapped += (_, _) => SetCollapsed(section, !collapsed);
        AutomationProperties.SetName(header, $"{title} ({count}) – {(collapsed ? "aufklappen" : "zuklappen")}");
        return header;
    }

    private Control RemoteHeader(string remote, int count, bool open)
    {
        var chevron = new MatIcon { Icon = open ? "chevron-down" : "chevron-right", Size = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 6, 0) }
            .Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        var icon = new MatIcon { Icon = "cloud", Size = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        var name = new TextBlock { Text = remote, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.FontSizeProperty, "Mat.FontSizeSm");
        var countText = RepoUi.Faint(count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        countText.Margin = new Thickness(0, 0, 4, 0);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Height = 28 };
        grid.Children.Add(chevron);
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);
        Grid.SetColumn(countText, 3);
        grid.Children.Add(countText);
        var header = new Border { Child = grid, Cursor = new Cursor(StandardCursorType.Hand) }.Use(Border.CornerRadiusProperty, "Mat.RadiusSm").Use(Border.BackgroundProperty, "Mat.Surface2");
        header.PointerEntered += (_, _) => header.Use(Border.BackgroundProperty, "Mat.Surface3");
        header.PointerExited += (_, _) => header.Use(Border.BackgroundProperty, "Mat.Surface2");
        header.Tapped += (_, _) =>
        {
            if (!_collapsedRemotes.Remove(remote))
            {
                _collapsedRemotes.Add(remote);
            }

            Rebuild();
        };
        AutomationProperties.SetName(header, $"Remote {remote}");
        return header;
    }

    private Border Row(SidebarItem item, double indent)
    {
        var (icon, text, tip) = Describe(item);
        var isCurrent = item.Ref?.IsCurrent == true || item.Worktree?.IsCurrent == true;
        var iconControl = new MatIcon { Icon = isCurrent ? "check" : icon, Size = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10 + indent, 0, 9, 0) }
            .Use(MatIcon.ForegroundProperty, isCurrent ? "Mat.AccentText" : "Mat.TextMuted");
        var name = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontWeight = isCurrent ? FontWeight.SemiBold : FontWeight.Normal }
            .Use(TextBlock.FontSizeProperty, "Mat.FontSizeSm").Use(TextBlock.ForegroundProperty, "Mat.Text");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Height = 28 };
        grid.Children.Add(iconControl);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        if (Badges(item) is { } badges)
        {
            Grid.SetColumn(badges, 2);
            grid.Children.Add(badges);
        }

        var row = new Border { Child = grid };
        row.Use(Border.CornerRadiusProperty, "Mat.RadiusSm");
        Paint(row, item.Key == _selectedKey, hover: false);
        ToolTip.SetTip(row, tip);
        AutomationProperties.SetName(row, text);
        row.PointerEntered += (_, _) => Paint(row, item.Key == _selectedKey, hover: true);
        row.PointerExited += (_, _) => Paint(row, item.Key == _selectedKey, hover: false);
        row.Tapped += (_, _) =>
        {
            Select(item);
            ItemSelected?.Invoke(this, item);
        };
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

    private static void Paint(Border row, bool selected, bool hover) =>
        row.Use(Border.BackgroundProperty, selected ? "Mat.AccentSoft" : hover ? "Mat.Surface3" : "Mat.Surface2");

    private static (string Icon, string Text, string Tip) Describe(SidebarItem item)
    {
        switch (item.Kind)
        {
            case SidebarItemKind.LocalBranch:
                var local = item.Ref!;
                var upstream = local.Upstream is null ? "kein Upstream" : local.IsUpstreamGone ? $"{local.Upstream} (auf dem Remote gelöscht)" : local.Upstream;
                return ("git", local.Name, $"{local.Name}\nUpstream: {upstream}\nDoppelklick: auschecken");
            case SidebarItemKind.RemoteBranch:
                var remote = item.Ref!;
                var shortName = remote.Remote is { } prefix && remote.Name.StartsWith(prefix + "/", StringComparison.Ordinal) ? remote.Name[(prefix.Length + 1)..] : remote.Name;
                return ("git", shortName, $"{remote.Name}\nDoppelklick: als lokalen Branch auschecken");
            case SidebarItemKind.PullRequest:
                var pull = item.PullRequest!;
                return ("share", item.Name, $"#{pull.Number} {pull.Title}\n{pull.SourceBranch} → {pull.TargetBranch} · {pull.Author}{(pull.IsDraft ? " · Entwurf" : "")}\nDoppelklick: im Browser öffnen");
            case SidebarItemKind.Tag:
                var tag = item.Ref!;
                return ("tag", tag.Name, tag.TagMessage is { Length: > 0 } message ? $"{tag.Name}\n{message.Trim()}" : tag.Name);
            case SidebarItemKind.Stash:
                var stash = item.Stash!;
                return ("archive", StashText(stash.Message), $"{item.Name} · {Ui.FormatDateTime(stash.When)}\n{stash.Message}\nDoppelklick: anwenden");
            case SidebarItemKind.Submodule:
                var module = item.Submodule!;
                return ("box", module.Path, $"{module.Path}\n{module.Url}\n{SubmoduleStateText(module.State)}");
            default:
                var tree = item.Worktree!;
                var folder = Path.GetFileName(tree.Path.TrimEnd('/', '\\'));
                return ("folder", tree.Branch is { } branch ? $"{branch}  ·  {folder}" : folder,
                    $"{tree.Path}\n{(tree.IsMain ? "Haupt-Arbeitskopie" : "Weitere Arbeitskopie")}{(tree.IsLocked ? " · gesperrt" : "")}\nDoppelklick: öffnen");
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

    private static string SubmoduleStateText(Core.Git.SubmoduleState state) => state switch
    {
        Core.Git.SubmoduleState.Modified => "Auf einem anderen Commit als eingetragen",
        Core.Git.SubmoduleState.NotInitialized => "Nicht initialisiert",
        Core.Git.SubmoduleState.Conflict => "Konflikt",
        _ => "Aktuell",
    };

    private static StackPanel? Badges(SidebarItem item)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        if (item.Ref is { Kind: RefKind.LocalBranch } branch)
        {
            if (branch.Ahead > 0)
            {
                panel.Children.Add(Badge($"↑{branch.Ahead}", $"{Texts.Count(branch.Ahead, "Commit", "Commits")} noch nicht gepusht"));
            }

            if (branch.Behind > 0)
            {
                panel.Children.Add(Badge($"↓{branch.Behind}", $"{Texts.Count(branch.Behind, "Commit", "Commits")} auf dem Remote, noch nicht geholt"));
            }

            if (branch.IsUpstreamGone)
            {
                panel.Children.Add(Badge("weg", "Der Upstream wurde auf dem Remote gelöscht"));
            }
        }
        else if (item.PullRequest is { IsDraft: true })
        {
            panel.Children.Add(Badge("Entwurf", "Entwurf"));
        }
        else if (item.Submodule is { State: not Core.Git.SubmoduleState.Current } module)
        {
            panel.Children.Add(Badge(module.State == Core.Git.SubmoduleState.NotInitialized ? "neu" : "≠", SubmoduleStateText(module.State)));
        }
        else if (item.Stash is { } stash)
        {
            panel.Children.Add(RepoUi.Faint(Texts.Ago(stash.When)));
        }

        return panel.Children.Count == 0 ? null : panel;
    }

    private static Border Badge(string text, string tip)
    {
        var badge = new Border
        {
            Padding = new Thickness(6, 1),
            Child = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold }.Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs").Use(TextBlock.ForegroundProperty, "Mat.TextMuted"),
        }.Use(Border.BackgroundProperty, "Mat.Surface3").Use(Border.CornerRadiusProperty, "Mat.RadiusPill");
        ToolTip.SetTip(badge, tip);
        return badge;
    }

    /// <summary>Tag names with numbers in order (v1.10 after v1.9).</summary>
    private sealed class NaturalComparer : IComparer<string>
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
