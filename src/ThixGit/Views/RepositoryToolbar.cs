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
/// The toolbar of a repository view (layout 2 – the repository and its branch stand in the title bar): at the left Rückgängig / Wiederholen
/// (UndoService's description as tooltip, the reason when it is not possible), Abrufen, Pull (a split button: Abrufen, Fast-Forward, Merge,
/// Rebase), Push, Branch, Merge …, Stash, Pop, Tag …, Im Ordner zeigen and Terminal; at the right the search of the graph (only while the tab
/// Verlauf shows). Icons with a word below; a narrow window shows only the icons (the words are the tooltips). Below it a progress line while
/// a network action runs, with Abbrechen. Raises requests only – the view acts.
/// </summary>
public sealed class RepositoryToolbar : UserControl
{
    /// <summary>Below this width the buttons show only their icons.</summary>
    public const double CompactWidth = 1060;

    private readonly TextBlock _pullLabel;
    private readonly TextBlock _pushLabel;
    private readonly Border _progressLine;
    private readonly List<TextBlock> _labels = [];
    private bool _canPop;
    private bool _canStash;

    public RepositoryToolbar()
    {
        _pullLabel = Label(PullButton);
        _pushLabel = Label(PushButton);
        PullMenuButton.Flyout = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Items =
            {
                RepoUi.Item(T("Abrufen (alle Remotes)", "Fetch (all remotes)"), "refresh", () => FetchRequested?.Invoke(this, EventArgs.Empty)),
                RepoUi.Separator(),
                RepoUi.Item(T("Pull (nur Fast-Forward)", "Pull (fast-forward only)"), "download", () => PullRequested?.Invoke(this, PullMode.FastForwardOnly)),
                RepoUi.Item(T("Pull (Merge)", "Pull (merge)"), "download", () => PullRequested?.Invoke(this, PullMode.Merge)),
                RepoUi.Item(T("Pull (Rebase)", "Pull (rebase)"), "download", () => PullRequested?.Invoke(this, PullMode.Rebase)),
            },
        };
        // a split button: the chevron sits against Pull, one frame around both lights up together under the pointer
        PullButton.MinWidth = 0;
        PullButton.Padding = new Thickness(10, 5, 2, 5);
        var pull = new Border
        {
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, Children = { PullButton, PullMenuButton } },
        }.Use(Border.CornerRadiusProperty, "Mat.Radius");
        pull.PointerEntered += (_, _) => pull.Use(Border.BackgroundProperty, "Mat.Surface2");
        pull.PointerExited += (_, _) => pull.ClearValue(Border.BackgroundProperty);

        UndoButton.Click += (_, _) => UndoRequested?.Invoke(this, EventArgs.Empty);
        RedoButton.Click += (_, _) => RedoRequested?.Invoke(this, EventArgs.Empty);
        FetchButton.Click += (_, _) => FetchRequested?.Invoke(this, EventArgs.Empty);
        PullButton.Click += (_, _) => PullRequested?.Invoke(this, SettingsService.Get().PullMode); // Einstellungen › Git › Pull
        PushButton.Click += (_, _) => PushRequested?.Invoke(this, EventArgs.Empty);
        BranchCreateButton.Click += (_, _) => BranchRequested?.Invoke(this, EventArgs.Empty);
        MergeButton.Click += (_, _) => MergeRequested?.Invoke(this, EventArgs.Empty);
        StashButton.Click += (_, _) => StashRequested?.Invoke(this, EventArgs.Empty);
        PopButton.Click += (_, _) => PopRequested?.Invoke(this, EventArgs.Empty);
        TagButton.Click += (_, _) => TagRequested?.Invoke(this, EventArgs.Empty);
        RevealButton.Click += (_, _) => RevealRequested?.Invoke(this, EventArgs.Empty);
        TerminalButton.Click += (_, _) => TerminalRequested?.Invoke(this, EventArgs.Empty);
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
        AutomationProperties.SetName(SearchBox, T("Commits suchen", "Search commits"));
        ToolTip.SetTip(SearchBox, F("Nachricht, Autor oder SHA – Enter springt zum nächsten Treffer ({0}+F)", "Message, author or SHA – Enter jumps to the next match ({0}+F)", Ui.CommandKey.Name));

        foreach (var button in new[] { UndoButton, RedoButton, FetchButton, BranchCreateButton, MergeButton, StashButton, PopButton, TagButton, RevealButton, TerminalButton })
        {
            _labels.Add(Label(button));
        }

        _labels.Add(_pullLabel);
        _labels.Add(_pushLabel);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                UndoButton, RedoButton, Gap(),
                FetchButton, pull, PushButton, Gap(),
                BranchCreateButton, MergeButton, StashButton, PopButton, Gap(),
                TagButton, Gap(),
                RevealButton, TerminalButton,
            },
        };

        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(10, 6, 14, 6), MinHeight = 52 };
        bar.Children.Add(actions);
        SearchBox.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(SearchBox, 1);
        bar.Children.Add(SearchBox);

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

        Content = new StackPanel { Children = { bar, _progressLine, RepoUi.Line() } };
        this.Use(BackgroundProperty, "Mat.Surface");
        SizeChanged += (_, e) => IsCompact = e.NewSize.Width < CompactWidth;
    }

    public Button UndoButton { get; } = RepoUi.ToolButton("undo", T("Rückgängig", "Undo"));

    public Button RedoButton { get; } = RepoUi.ToolButton("redo", T("Wiederholen", "Redo"));

    public Button FetchButton { get; } = RepoUi.ToolButton("refresh", T("Abrufen", "Fetch"), T("Abrufen (alle Remotes, ohne die Arbeitskopie zu ändern)", "Fetch (all remotes, without changing the working tree)"));

    public Button PullButton { get; } = RepoUi.ToolButton("download", "Pull", T("Pull (Merge, Fast-Forward wenn möglich)", "Pull (merge, fast-forward when possible)"));

    public Button PullMenuButton { get; } = PullMenu();

    public Button PushButton { get; } = RepoUi.ToolButton("upload", "Push");

    public Button BranchCreateButton { get; } = RepoUi.ToolButton("git", "Branch", T("Neuen Branch erstellen", "Create new branch"));

    public Button MergeButton { get; } = RepoUi.ToolButton("merge-cells", "Merge", T("Einen Branch in den aktuellen mergen …", "Merge a branch into the current one…"));

    public Button StashButton { get; } = RepoUi.ToolButton("archive", "Stash", T("Änderungen stashen", "Stash changes"));

    public Button PopButton { get; } = RepoUi.ToolButton("folder-open", "Pop", T("Letzten Stash zurückholen (Pop)", "Bring back the last stash (pop)"));

    public Button TagButton { get; } = RepoUi.ToolButton("tag", "Tag", T("Tag am gewählten Commit erstellen …", "Create tag at the chosen commit…"));

    public Button RevealButton { get; } = RepoUi.ToolButton("folder", T("Im Ordner", "Show in folder"), T("Den Ordner des Repositorys zeigen", "Show the repository’s folder"));

    public Button TerminalButton { get; } = RepoUi.ToolButton("terminal", "Terminal", OperatingSystem.IsMacOS() ? T("Terminal im Repository öffnen", "Open Terminal in the repository") : T("Terminal (PowerShell) im Repository öffnen", "Open Terminal (PowerShell) in the repository"));

    public TextBox SearchBox { get; } = new TextBox { Width = 230, Watermark = T("Commits suchen", "Search commits") }.Themed("MatSearchBox");

    public ProgressBar Progress { get; } = new ProgressBar { Minimum = 0, Maximum = 100 }.Themed("MatProgress");

    public TextBlock ProgressText { get; } = RepoUi.Muted();

    public Button CancelButton { get; } = RepoUi.SmallButton("x", T("Abbrechen", "Cancel"));

    public bool IsProgressVisible => _progressLine.IsVisible;

    /// <summary>Only the icons (a narrow window): the words are the tooltips.</summary>
    public bool IsCompact
    {
        get => _labels.Count > 0 && !_labels[0].IsVisible;
        set
        {
            foreach (var label in _labels)
            {
                label.IsVisible = !value;
            }

            SearchBox.Width = value ? 180 : 230;
        }
    }

    public event EventHandler? UndoRequested;

    public event EventHandler? RedoRequested;

    public event EventHandler<PullMode>? PullRequested;

    public event EventHandler? FetchRequested;

    public event EventHandler? PushRequested;

    public event EventHandler? BranchRequested;

    public event EventHandler? MergeRequested;

    public event EventHandler? StashRequested;

    public event EventHandler? PopRequested;

    public event EventHandler? TagRequested;

    public event EventHandler? RevealRequested;

    public event EventHandler? TerminalRequested;

    public event EventHandler? CancelRequested;

    public event EventHandler<string>? SearchChanged;

    /// <summary>Enter in the search (true: Shift+Enter, backwards).</summary>
    public event EventHandler<bool>? SearchNext;

    /// <summary>The search works on the graph: it is off while another tab shows.</summary>
    public void SetSearchEnabled(bool enabled)
    {
        SearchBox.IsEnabled = enabled;
        SearchBox.IsVisible = enabled;
        ToolTip.SetTip(SearchBox, enabled
            ? F("Nachricht, Autor oder SHA – Enter springt zum nächsten Treffer ({0}+F)", "Message, author or SHA – Enter jumps to the next match ({0}+F)", Ui.CommandKey.Name)
            : T("Die Suche gilt dem Verlauf", "The search applies to the history"));
    }

    /// <summary>"Pull ↓2" and "Push ↑1" – what is waiting on either side.</summary>
    public void SetAheadBehind(int ahead, int behind, bool hasUpstream)
    {
        _pullLabel.Text = behind > 0 ? $"Pull ↓{behind}" : "Pull";
        _pushLabel.Text = ahead > 0 ? $"Push ↑{ahead}" : "Push";
        AutomationProperties.SetName(PullButton, _pullLabel.Text);
        AutomationProperties.SetName(PushButton, _pushLabel.Text);
        ToolTip.SetTip(PullButton, behind > 0 ? F("Pull: {0} holen", "Pull: get {0}", Texts.Count(behind, T("Commit", "commit"), T("Commits", "commits"))) : T("Pull (Merge, Fast-Forward wenn möglich)", "Pull (merge, fast-forward when possible)"));
        ToolTip.SetTip(PushButton, hasUpstream ? ahead > 0 ? F("{0} pushen", "Push {0}", Texts.Count(ahead, T("Commit", "commit"), T("Commits", "commits"))) : "Push" : T("Push … (noch kein Upstream)", "Push… (no upstream yet)"));
    }

    /// <summary>Rückgängig / Wiederholen: what they would do, or why they cannot.</summary>
    public void SetUndo(string? undo, string? whyNotUndo, string? redo, string? whyNotRedo)
    {
        UndoButton.IsEnabled = undo is not null && whyNotUndo is null;
        RedoButton.IsEnabled = redo is not null && whyNotRedo is null;
        ToolTip.SetTip(UndoButton, undo is null ? T("Nichts rückgängig zu machen", "Nothing to undo") : whyNotUndo is null ? F("Rückgängig: {0}", "Undo: {0}", undo) : F("Rückgängig: {0}\n{1}", "Undo: {0}\n{1}", undo, whyNotUndo));
        ToolTip.SetTip(RedoButton, redo is null ? T("Nichts zu wiederholen", "Nothing to redo") : whyNotRedo is null ? F("Wiederholen: {0}", "Redo: {0}", redo) : F("Wiederholen: {0}\n{1}", "Redo: {0}\n{1}", redo, whyNotRedo));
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
        foreach (var button in new[] { FetchButton, PullButton, PullMenuButton, PushButton, BranchCreateButton, MergeButton, StashButton, PopButton, TagButton })
        {
            button.IsEnabled = !busy && !(button == PopButton && !_canPop) && !(button == StashButton && !_canStash);
        }

        if (busy)
        {
            UndoButton.IsEnabled = RedoButton.IsEnabled = false;
        }
    }

    public void SetStashState(bool canStash, bool canPop, bool busy)
    {
        _canStash = canStash;
        _canPop = canPop;
        StashButton.IsEnabled = canStash && !busy;
        PopButton.IsEnabled = canPop && !busy;
    }

    private static TextBlock Label(Button button) => (TextBlock)((StackPanel)button.Content!).Children[1];

    private static Button PullMenu()
    {
        var button = new Button
        {
            Content = new MatIcon { Icon = "chevron-down", Size = 12 },
            Padding = new Thickness(1, 0, 3, 0),
            MinWidth = 0,
            Width = 18,
            Height = 50,
            VerticalAlignment = VerticalAlignment.Center,
        }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(button, T("Weitere Pull-Arten", "More kinds of pull"));
        ToolTip.SetTip(button, T("Abrufen, Fast-Forward, Merge oder Rebase", "Fetch, fast-forward, merge or rebase"));
        return button;
    }

    private static Border Gap() => new Border { Width = 1, Height = 28, Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center }.Use(Border.BackgroundProperty, "Mat.Border");
}
