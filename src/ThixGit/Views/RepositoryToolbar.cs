using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Git;

namespace ThixGit.Views;

/// <summary>
/// The toolbar of a repository view (like GitKraken's, calmer): at the left the repository and the branch picker; in the middle Rückgängig /
/// Wiederholen (UndoService's description as tooltip, the reason when it is not possible), Pull (a split button: Abrufen, Fast-Forward,
/// Merge, Rebase), Push, Branch, Stash, Pop; at the right the search of the graph and the switch of the right panel. Below it a progress
/// line while a network action runs, with Abbrechen. Raises requests only – the view acts.
/// </summary>
public sealed class RepositoryToolbar : UserControl
{
    private readonly TextBlock _branchText = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 200 };
    private readonly MenuFlyout _branchMenu = new() { Placement = PlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBlock _pullLabel;
    private readonly TextBlock _pushLabel;
    private readonly Border _progressLine;

    public RepositoryToolbar(string title)
    {
        RepositoryName.Text = title;
        RepositoryName.Use(TextBlock.FontSizeProperty, "Mat.FontSizeLg").Use(TextBlock.ForegroundProperty, "Mat.Text");
        BranchButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new MatIcon { Icon = "git", Size = 14, VerticalAlignment = VerticalAlignment.Center },
                _branchText,
                new MatIcon { Icon = "chevron-down", Size = 12, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        BranchButton.Flyout = _branchMenu;
        AutomationProperties.SetName(BranchButton, "Branch wechseln");
        ToolTip.SetTip(BranchButton, "Branch wechseln");
        var identity = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Children = { RepositoryName, BranchButton } };

        _pullLabel = (TextBlock)((StackPanel)PullButton.Content!).Children[1];
        _pushLabel = (TextBlock)((StackPanel)PushButton.Content!).Children[1];
        PullMenuButton.Flyout = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Items =
            {
                RepoUi.Item("Abrufen (alle Remotes)", "refresh", () => FetchRequested?.Invoke(this, EventArgs.Empty)),
                RepoUi.Separator(),
                RepoUi.Item("Pull (nur Fast-Forward)", "download", () => PullRequested?.Invoke(this, PullMode.FastForwardOnly)),
                RepoUi.Item("Pull (Merge)", "download", () => PullRequested?.Invoke(this, PullMode.Merge)),
                RepoUi.Item("Pull (Rebase)", "download", () => PullRequested?.Invoke(this, PullMode.Rebase)),
            },
        };
        var pull = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, Children = { PullButton, PullMenuButton } };

        UndoButton.Click += (_, _) => UndoRequested?.Invoke(this, EventArgs.Empty);
        RedoButton.Click += (_, _) => RedoRequested?.Invoke(this, EventArgs.Empty);
        PullButton.Click += (_, _) => PullRequested?.Invoke(this, SettingsService.Get().PullMode); // Einstellungen › Git › Pull
        PushButton.Click += (_, _) => PushRequested?.Invoke(this, EventArgs.Empty);
        BranchCreateButton.Click += (_, _) => BranchRequested?.Invoke(this, EventArgs.Empty);
        StashButton.Click += (_, _) => StashRequested?.Invoke(this, EventArgs.Empty);
        PopButton.Click += (_, _) => PopRequested?.Invoke(this, EventArgs.Empty);
        PanelButton.Click += (_, _) => PanelToggled?.Invoke(this, EventArgs.Empty);
        CancelButton.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        SearchBox.TextChanged += (_, _) => SearchChanged?.Invoke(this, (SearchBox.Text ?? "").Trim());
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SearchNext?.Invoke(this, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            }
            else if (e.Key == Key.Escape && (SearchBox.Text ?? "").Length > 0)
            {
                e.Handled = true;
                SearchBox.Text = "";
            }
        };
        AutomationProperties.SetName(SearchBox, "Commits suchen");
        ToolTip.SetTip(SearchBox, $"Nachricht, Autor oder SHA – Enter springt zum nächsten Treffer ({Ui.CommandKey.Name}+F)");

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { UndoButton, RedoButton, Gap(), pull, PushButton, Gap(), BranchCreateButton, StashButton, PopButton },
        };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { SearchBox, PanelButton } };

        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(18, 6, 14, 6), MinHeight = 52 };
        bar.Children.Add(identity);
        Grid.SetColumn(actions, 1);
        bar.Children.Add(actions);
        Grid.SetColumn(right, 2);
        bar.Children.Add(right);

        // the progress line: what runs, git's phase, a bar (empty = indeterminate) and Abbrechen
        var progressDock = new DockPanel { Margin = new Thickness(18, 6, 14, 6) };
        DockPanel.SetDock(CancelButton, Dock.Right);
        progressDock.Children.Add(CancelButton);
        Progress.Width = 220;
        Progress.Margin = new Thickness(16, 0, 16, 0);
        Progress.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(Progress, Dock.Right);
        progressDock.Children.Add(Progress);
        ProgressText.VerticalAlignment = VerticalAlignment.Center;
        progressDock.Children.Add(ProgressText);
        _progressLine = new Border { Child = progressDock, IsVisible = false, BorderThickness = new Thickness(0, 1, 0, 0) }
            .Use(Border.BackgroundProperty, "Mat.Surface2").Use(Border.BorderBrushProperty, "Mat.Border");

        var layout = new StackPanel { Children = { bar, _progressLine, RepoUi.Line() } };
        Content = layout;
        this.Use(BackgroundProperty, "Mat.Surface");
    }

    public TextBlock RepositoryName { get; } = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 };

    public Button BranchButton { get; } = new Button { Padding = new Thickness(0, 2), MinHeight = 22, Margin = new Thickness(-2, 2, 0, 0) }.Themed("MatButton.Ghost");

    public Button UndoButton { get; } = RepoUi.ToolButton("undo", "Rückgängig");

    public Button RedoButton { get; } = RepoUi.ToolButton("redo", "Wiederholen");

    public Button PullButton { get; } = RepoUi.ToolButton("download", "Pull", "Pull (Merge, Fast-Forward wenn möglich)");

    public Button PullMenuButton { get; } = PullMenu();

    public Button PushButton { get; } = RepoUi.ToolButton("upload", "Push");

    public Button BranchCreateButton { get; } = RepoUi.ToolButton("git", "Branch", "Neuen Branch erstellen");

    public Button StashButton { get; } = RepoUi.ToolButton("archive", "Stash", "Änderungen stashen");

    public Button PopButton { get; } = RepoUi.ToolButton("folder-open", "Pop", "Letzten Stash zurückholen (Pop)");

    public Button PanelButton { get; } = RepoUi.IconButton("sidebar", "Rechte Spalte ein-/ausblenden", 34, 18);

    public TextBox SearchBox { get; } = new TextBox { Width = 230, Watermark = "Commits suchen" }.Themed("MatSearchBox");

    public ProgressBar Progress { get; } = new ProgressBar { Minimum = 0, Maximum = 100 }.Themed("MatProgress");

    public TextBlock ProgressText { get; } = RepoUi.Muted();

    public Button CancelButton { get; } = RepoUi.SmallButton("x", "Abbrechen");

    public bool IsProgressVisible => _progressLine.IsVisible;

    /// <summary>The branches the picker offers (tests).</summary>
    public IReadOnlyList<string> PickerBranches { get; private set; } = [];

    public event EventHandler? UndoRequested;

    public event EventHandler? RedoRequested;

    public event EventHandler<PullMode>? PullRequested;

    public event EventHandler? FetchRequested;

    public event EventHandler? PushRequested;

    public event EventHandler? BranchRequested;

    public event EventHandler? StashRequested;

    public event EventHandler? PopRequested;

    public event EventHandler? PanelToggled;

    public event EventHandler? CancelRequested;

    public event EventHandler<string>? SearchChanged;

    /// <summary>Enter in the search (true: Shift+Enter, backwards).</summary>
    public event EventHandler<bool>? SearchNext;

    public event EventHandler<string>? CheckoutRequested;

    /// <summary>The branch picker: the local branches (the current one ticked) and "Neuer Branch …".</summary>
    public void SetBranches(IReadOnlyList<GitRef> locals, string? current, string? detachedSha)
    {
        _branchText.Text = current ?? (detachedSha is { Length: >= 7 } sha ? $"HEAD ({sha[..7]})" : "Kein Branch");
        PickerBranches = locals.Select(branch => branch.Name).ToList();
        _branchMenu.Items.Clear();
        foreach (var branch in locals.Take(40))
        {
            var name = branch.Name;
            var item = RepoUi.Item(name, branch.IsCurrent ? "check" : null, branch.IsCurrent ? null : () => CheckoutRequested?.Invoke(this, name), enabled: !branch.IsCurrent);
            _branchMenu.Items.Add(item);
        }

        if (locals.Count > 40)
        {
            _branchMenu.Items.Add(RepoUi.Item($"… und {locals.Count - 40} weitere in der Seitenleiste", null, null, enabled: false));
        }

        if (_branchMenu.Items.Count > 0)
        {
            _branchMenu.Items.Add(RepoUi.Separator());
        }

        _branchMenu.Items.Add(RepoUi.Item("Neuer Branch …", "plus", () => BranchRequested?.Invoke(this, EventArgs.Empty)));
    }

    /// <summary>"Pull ↓2" and "Push ↑1" – what is waiting on either side.</summary>
    public void SetAheadBehind(int ahead, int behind, bool hasUpstream)
    {
        _pullLabel.Text = behind > 0 ? $"Pull ↓{behind}" : "Pull";
        _pushLabel.Text = ahead > 0 ? $"Push ↑{ahead}" : "Push";
        ToolTip.SetTip(PushButton, hasUpstream ? ahead > 0 ? $"{Texts.Count(ahead, "Commit", "Commits")} pushen" : "Push" : "Push … (noch kein Upstream)");
    }

    /// <summary>Rückgängig / Wiederholen: what they would do, or why they cannot.</summary>
    public void SetUndo(string? undo, string? whyNotUndo, string? redo, string? whyNotRedo)
    {
        UndoButton.IsEnabled = undo is not null && whyNotUndo is null;
        RedoButton.IsEnabled = redo is not null && whyNotRedo is null;
        ToolTip.SetTip(UndoButton, undo is null ? "Nichts rückgängig zu machen" : whyNotUndo is null ? $"Rückgängig: {undo}" : $"Rückgängig: {undo}\n{whyNotUndo}");
        ToolTip.SetTip(RedoButton, redo is null ? "Nichts zu wiederholen" : whyNotRedo is null ? $"Wiederholen: {redo}" : $"Wiederholen: {redo}\n{whyNotRedo}");
    }

    public void ShowProgress(string text, int? percent, bool cancellable)
    {
        ProgressText.Text = text;
        Progress.IsIndeterminate = percent is null;
        Progress.Value = percent ?? 0;
        CancelButton.IsVisible = cancellable;
        _progressLine.IsVisible = true;
    }

    public void HideProgress() => _progressLine.IsVisible = false;

    /// <summary>Disables what would clash with a running action (or enables it again).</summary>
    public void SetBusy(bool busy)
    {
        foreach (var button in new[] { PullButton, PullMenuButton, PushButton, BranchCreateButton, StashButton, PopButton, BranchButton })
        {
            button.IsEnabled = !busy && !(button == PopButton && !_canPop) && !(button == StashButton && !_canStash);
        }

        if (busy)
        {
            UndoButton.IsEnabled = RedoButton.IsEnabled = false;
        }
    }

    private bool _canPop;
    private bool _canStash;

    public void SetStashState(bool canStash, bool canPop, bool busy)
    {
        _canStash = canStash;
        _canPop = canPop;
        StashButton.IsEnabled = canStash && !busy;
        PopButton.IsEnabled = canPop && !busy;
    }

    private static Button PullMenu()
    {
        var button = new Button
        {
            Content = new MatIcon { Icon = "chevron-down", Size = 12 },
            Padding = new Thickness(3, 0),
            MinWidth = 0,
            Width = 20,
            Height = 50,
            VerticalAlignment = VerticalAlignment.Center,
        }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(button, "Weitere Pull-Arten");
        ToolTip.SetTip(button, "Abrufen, Fast-Forward, Merge oder Rebase");
        return button;
    }

    private static Border Gap() => new Border { Width = 1, Height = 28, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center }.Use(Border.BackgroundProperty, "Mat.Border");
}
