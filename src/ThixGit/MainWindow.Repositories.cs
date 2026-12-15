using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Views;

namespace ThixGit;

/// <summary>
/// The open repositories of the main window: one menu entry each below "Repositories" (its name, the branch under it, a close "×"; a middle
/// click or Ctrl/Cmd+W closes it), one <see cref="RepositoryView"/> each – kept alive while the tab is open, so switching does not reload it.
/// Opening watches the repository for the auto fetch, closing lets go of it; the tabs and the one shown last are remembered
/// (RepositoryService.RememberOpenRepositories) and come back at the next start.
/// </summary>
public partial class MainWindow
{
    private readonly List<RepositoryTab> _tabs = [];
    private bool _restored;
    private bool _restoring;

    /// <summary>The open repositories in tab order (their roots).</summary>
    public IReadOnlyList<string> OpenRepositories => _tabs.Select(tab => tab.Root).ToList();

    /// <summary>The view of an open repository (null: not open).</summary>
    public RepositoryView? ViewOf(string root) => Find(root)?.View;

    /// <summary>The menu entry of an open repository (null: not open).</summary>
    public MatNavItem? NavItemOf(string root) => Find(root)?.Item;

    /// <summary>The branch line under the name of an open repository's entry.</summary>
    public string? BranchTextOf(string root) => Find(root)?.BranchLine;

    /// <summary>The close button of an open repository's entry (tests).</summary>
    public Button? CloseButtonOf(string root) => Find(root)?.CloseButton;

    private RepositoryTab? CurrentTab => _tabs.FirstOrDefault(tab => tab.Item.IsCurrent && PageHost.Content == tab.View);

    /// <summary>Opens the repository of the list as a tab (or shows its tab when it is open already).</summary>
    public RepositoryView? OpenRepository(RepositoryRecord record)
    {
        if (RepositoryService.LocalPath(record) is not { } root)
        {
            return null;
        }

        return OpenRepository(root, record);
    }

    /// <summary>
    /// Opens the repository in <paramref name="root"/> as a tab (or shows its tab when it is open already) and – with <paramref name="select"/> –
    /// shows it. Marks it opened and watches it for the auto fetch.
    /// </summary>
    public RepositoryView OpenRepository(string root, RepositoryRecord? record = null, bool select = true)
    {
        if (Find(root) is { } open)
        {
            if (select)
            {
                ShowTab(open);
            }

            return open.View;
        }

        record ??= RepositoryService.FindByPath(root);
        var view = new RepositoryView(root, record);
        var tab = new RepositoryTab(root, view, record?.Id);
        tab.Item = CreateNavItem(tab);
        tab.Item.IsEnabled = !IsGitMissing;
        tab.Item.Opacity = IsGitMissing ? 0.4 : 1;
        view.TitleChanged += (_, _) => Ui.Post(() => RefreshTab(tab));
        // "Öffnen" on a worktree or submodule of the sidebar: a tab of its own
        view.OpenRepositoryRequested += (_, path) => Ui.Post(() => OpenRepository(path));
        _tabs.Add(tab);
        RebuildNav();
        AutoFetchService.Watch(root);
        if (record is not null)
        {
            try
            {
                RepositoryService.MarkOpened(record.Id);
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Marking a repository opened failed: {exception.Message}");
            }
        }

        RefreshTab(tab);
        _ = LoadBranchAsync(tab);
        if (select)
        {
            ShowTab(tab);
        }
        else
        {
            RememberTabs();
        }

        return view;
    }

    /// <summary>Shows the tab of an open repository (false: it is not open).</summary>
    public bool ShowRepository(string root)
    {
        if (Find(root) is not { } tab)
        {
            return false;
        }

        ShowTab(tab);
        return true;
    }

    /// <summary>Closes the tab of a repository: the view stops watching, the auto fetch lets go; the neighbour tab (or the list) shows.</summary>
    public void CloseRepository(string root)
    {
        if (Find(root) is not { } tab)
        {
            return;
        }

        var index = _tabs.IndexOf(tab);
        var wasShown = PageHost.Content == tab.View;
        tab.View.Detach();
        AutoFetchService.Unwatch(tab.Root);
        _tabs.Remove(tab);
        RebuildNav();
        if (wasShown)
        {
            if (_tabs.Count > 0)
            {
                ShowTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
                return;
            }

            ShowRepositories();
            return;
        }

        RememberTabs();
    }

    private void ShowTab(RepositoryTab tab)
    {
        if (IsGitMissing)
        {
            return;
        }

        Sidebar.Select(tab.Item);
        PageHost.Content = tab.View;
        RefreshTab(tab);
        RememberTabs();
    }

    private void ShowNeighbourTab(int step)
    {
        var index = CurrentTab is { } current ? _tabs.IndexOf(current) : step > 0 ? -1 : 0;
        ShowTab(_tabs[((index + step) % _tabs.Count + _tabs.Count) % _tabs.Count]);
    }

    /// <summary>A folder as the tabs compare it: full, without a trailing separator.</summary>
    private static string NormalizeRoot(string root)
    {
        var full = Path.GetFullPath(root.Trim());
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 || trimmed.EndsWith(':') ? full : trimmed;
    }

    private RepositoryTab? Find(string root)
    {
        var key = NormalizeRoot(root);
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return _tabs.FirstOrDefault(tab => string.Equals(NormalizeRoot(tab.Root), key, comparison));
    }

    /// <summary>The tabs of the last session (only folders that are still repositories here) and the one shown last.</summary>
    private void RestoreTabs()
    {
        _restored = true;
        _restoring = true;
        var settings = SettingsService.Get();
        try
        {
            foreach (var root in settings.OpenRepositories)
            {
                if (RepositoryService.FindByPath(root) is { } record && RepositoryService.ExistsHere(record))
                {
                    OpenRepository(root, record, select: false);
                }
            }
        }
        finally
        {
            _restoring = false;
        }

        if (settings.LastSelectedRepository.Length > 0 && Find(settings.LastSelectedRepository) is { } last)
        {
            ShowTab(last);
            return;
        }

        ShowRepositories();
    }

    /// <summary>Remembers the open tabs and the one shown (not while the last session's tabs come back).</summary>
    private void RememberTabs()
    {
        if (_restoring || !_restored)
        {
            return;
        }

        var roots = _tabs.Select(tab => tab.Root).ToList();
        var shown = CurrentTab?.Root;
        var remembered = SettingsService.Get();
        if (remembered.OpenRepositories.SequenceEqual(roots.Select(NormalizeRoot)) &&
            remembered.LastSelectedRepository == (shown is null ? "" : NormalizeRoot(shown)))
        {
            return;
        }

        RepositoryService.RememberOpenRepositories(roots, shown);
    }

    /// <summary>The branch before the view knows it (one status read when the tab opens).</summary>
    private async Task LoadBranchAsync(RepositoryTab tab)
    {
        try
        {
            var status = await GitService.StatusAsync(tab.Root);
            tab.FallbackBranch = status.Branch ?? (status.HeadSha is { Length: >= 7 } sha ? $"({sha[..7]})" : null);
        }
        catch (Exception exception) when (exception is BusinessException or GitException or IOException or InvalidOperationException)
        {
            tab.FallbackBranch = null;
        }

        RefreshTab(tab);
    }

    private void RefreshTabs()
    {
        foreach (var tab in _tabs)
        {
            RefreshTab(tab);
        }
    }

    /// <summary>Name, branch, colour and the close button of a tab's entry (folded: only the icon, the name as its tooltip).</summary>
    private void RefreshTab(RepositoryTab tab)
    {
        var record = tab.RecordId is { } id ? RepositoryService.Get(id) : null;
        if (record is not null && !Equals(record, tab.View.Record))
        {
            tab.View.UpdateRecord(record); // renamed, another default branch …: the tab, the toolbar and the actions follow
        }

        tab.Item.Label = tab.View.Title;
        tab.BranchLine = tab.View.CurrentBranch ?? tab.FallbackBranch;
        var folded = Sidebar.IsFolded;
        if (tab.BranchText is { } branch)
        {
            branch.Text = tab.BranchLine ?? "";
            branch.IsVisible = !folded && !string.IsNullOrEmpty(tab.BranchLine);
        }

        if (tab.Icon is { } icon)
        {
            if (record is not null && int.TryParse(record.Color, out var color))
            {
                icon.Foreground = DataColors.Brush(color);
            }
            else
            {
                icon.ClearValue(MatIcon.ForegroundProperty);
            }
        }

        if (tab.CloseButton is { } close)
        {
            var show = !folded && (tab.Item.IsCurrent || tab.Item.IsPointerOver);
            close.IsVisible = !folded;
            AutomationProperties.SetName(close, $"{tab.View.Title} schließen");
            close.Opacity = show ? 1 : 0;
            close.IsHitTestVisible = show;
        }

        tab.Item.Padding = folded ? new Thickness(11, 0) : new Thickness(11, 4, 4, 4);
        tab.Item.Margin = folded ? default : new Thickness(10, 0, 0, 0);
        if (folded)
        {
            tab.Item.ClearValue(MinHeightProperty);
        }
        else
        {
            tab.Item.MinHeight = 46;
        }

        AutomationProperties.SetHelpText(tab.Item, tab.Root);
    }

    /// <summary>
    /// The entry of an open repository: MatDesktop's menu item with a template of its own (the parts keep the names of MatDesktop's template –
    /// Frame, Icon, Label – so its looks for hover, current, folded and focus apply), with the branch under the name and the close button.
    /// </summary>
    private MatNavItem CreateNavItem(RepositoryTab tab)
    {
        var item = new MatNavItem("git", tab.View.Title);
        item.Template = new FuncControlTemplate<MatNavItem>((owner, scope) =>
        {
            var icon = new MatIcon { Name = "Icon", Size = 18, VerticalAlignment = VerticalAlignment.Center };
            icon.Bind(MatIcon.IconProperty, owner.GetObservable(MatNavItem.IconProperty));
            icon.Bind(MatIcon.ForegroundProperty, icon.GetResourceObservable("Mat.TextMuted"), BindingPriority.Template);
            icon.RegisterInNameScope(scope);
            var label = new TextBlock { Name = "Label", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            label.Bind(TextBlock.TextProperty, owner.GetObservable(MatNavItem.LabelProperty));
            label.RegisterInNameScope(scope);
            var branch = new TextBlock { FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
            branch.Themed("MatText.Muted");
            var text = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Children = { label, branch } };
            var close = new Button
            {
                Content = new MatIcon { Icon = "x", Size = 14 },
                Width = 26,
                Height = 26,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Focusable = false,
            }.Themed("MatButton.Icon");
            ToolTip.SetTip(close, $"Schließen ({Ui.CommandKey.Name}+W)");
            AutomationProperties.SetName(close, $"{tab.View.Title} schließen");
            close.Click += (_, e) =>
            {
                e.Handled = true;
                CloseRepository(tab.Root);
            };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(icon);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            Grid.SetColumn(close, 2);
            grid.Children.Add(close);
            var frame = new Border { Name = "Frame", BorderThickness = new Thickness(2), Child = grid };
            // template priority (like MatDesktop's TemplateBinding): the theme's styles for :current and :pointerover tint the frame
            frame.Bind(Border.BackgroundProperty, owner.GetObservable(BackgroundProperty), BindingPriority.Template);
            frame.Bind(Border.CornerRadiusProperty, owner.GetObservable(CornerRadiusProperty), BindingPriority.Template);
            frame.Bind(Decorator.PaddingProperty, owner.GetObservable(PaddingProperty), BindingPriority.Template);
            frame.Bind(MinHeightProperty, owner.GetObservable(MinHeightProperty), BindingPriority.Template);            frame.RegisterInNameScope(scope);
            tab.Icon = icon;
            tab.BranchText = branch;
            tab.CloseButton = close;
            return frame;
        });
        item.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsPointerOverProperty || e.Property == MatNavItem.IsCurrentProperty || e.Property == MatNavItem.IsFoldedProperty)
            {
                RefreshTab(tab);
            }
        };
        item.TemplateApplied += (_, _) => RefreshTab(tab);

        // a middle click closes the tab (like a browser)
        item.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(item).Properties.IsMiddleButtonPressed)
            {
                e.Handled = true;
                CloseRepository(tab.Root);
            }
        }, RoutingStrategies.Tunnel);
        return item;
    }

    /// <summary>One open repository: its folder, its view, its menu entry.</summary>
    private sealed class RepositoryTab(string root, RepositoryView view, Guid? recordId)
    {
        public string Root { get; } = root;

        public RepositoryView View { get; } = view;

        public Guid? RecordId { get; } = recordId;

        public MatNavItem Item { get; set; } = null!;

        public MatIcon? Icon { get; set; }

        public TextBlock? BranchText { get; set; }

        public Button? CloseButton { get; set; }

        public string? FallbackBranch { get; set; }

        public string? BranchLine { get; set; }
    }
}
