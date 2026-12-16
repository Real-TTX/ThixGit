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
/// The working tree like SourceTree's "File Status" (tab Änderungen): conflicts on top (resolve in the editor, ours, theirs, resolved), the
/// staged files ("Alle zurücknehmen") and below them the unstaged ones ("Alle stagen"; stage, unstage, discard per file) – that is the
/// panel itself; and the commit area (<see cref="CommitArea"/>, placed across the bottom of the tab by <see cref="ChangesView"/>): a summary
/// with a 72-character counter, a description, "Amend" (loads the last message), "Sofort pushen" and the commit button with the number of
/// files; Ctrl/Cmd+Enter commits. The panel only raises requests; the view runs them (errors, refresh).
/// </summary>
public sealed class StagingPanel : UserControl
{
    /// <summary>The length of a summary line git tools show in full.</summary>
    public const int SummaryLimit = 72;

    private readonly string _root;
    private readonly TextBlock _conflictsHead = RepoUi.Caption(T("Konflikte", "Conflicts"));
    private readonly TextBlock _unstagedHead = RepoUi.Caption(T("Nicht gestaged", "Unstaged"));
    private readonly TextBlock _stagedHead = RepoUi.Caption(T("Gestaged", "Staged"));
    private readonly Border _conflictsArea;
    private readonly TextBlock _emptyUnstaged = RepoUi.Faint(T("Keine weiteren Änderungen", "No other changes"));
    private readonly TextBlock _emptyStaged = RepoUi.Faint(T("Noch nichts gestaged – stage Dateien mit +", "Nothing staged yet – stage files with +"));
    private string _savedSummary = "";
    private string _savedDescription = "";
    private int _amendVersion;
    private bool _busy;
    private bool _syncingPush;

    public StagingPanel(string root)
    {
        _root = root;
        AutomationProperties.SetName(SummaryBox, T("Zusammenfassung", "Summary"));
        AutomationProperties.SetName(DescriptionBox, T("Beschreibung", "Description"));
        DescriptionBox.AcceptsReturn = true;
        DescriptionBox.TextWrapping = TextWrapping.Wrap;
        DescriptionBox.MinHeight = 64;
        DescriptionBox.MaxHeight = 140;
        SummaryBox.TextChanged += (_, _) => UpdateCommitState();
        AmendBox.IsCheckedChanged += async (_, _) => await AmendChangedAsync();
        PushAfterCommitBox.IsChecked = SettingsService.Get().PushAfterCommit;
        PushAfterCommitBox.IsCheckedChanged += (_, _) =>
        {
            if (!_syncingPush)
            {
                SettingsService.Remember(settings => settings with { PushAfterCommit = PushAfterCommitBox.IsChecked == true });
            }
        };
        // several repositories stay open: while shown, the box follows the setting (a box of another one may change it); shown again, it
        // reads it anew – and the commit reads the setting itself, never this box
        AttachedToVisualTree += (_, _) =>
        {
            SettingsService.Changed -= OnSettingsChanged;
            SettingsService.Changed += OnSettingsChanged;
            SyncPushAfterCommit();
        };
        DetachedFromVisualTree += (_, _) => SettingsService.Changed -= OnSettingsChanged;
        ToolTip.SetTip(PushAfterCommitBox, T("Nach dem Commit gleich pushen (zum Upstream des Branches)", "Push right after the commit (to the branch’s upstream)"));
        CommitButton.Click += (_, _) => RequestCommit();
        StageAllButton.Click += (_, _) => StageAllRequested?.Invoke(this, EventArgs.Empty);
        UnstageAllButton.Click += (_, _) => UnstageAllRequested?.Invoke(this, EventArgs.Empty);
        foreach (var box in new[] { SummaryBox, DescriptionBox })
        {
            box.AddHandler(KeyDownEvent, OnMessageKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }

        Conflicts.PrimaryRequested += (_, file) => ResolveRequested?.Invoke(this, file);
        Conflicts.SideRequested += (_, request) => SideRequested?.Invoke(this, request);
        Conflicts.ResolvedRequested += (_, file) => MarkResolvedRequested?.Invoke(this, file);
        Conflicts.FileActivated += (_, file) => Activated(file, ChangeListKind.Conflicted);
        Unstaged.PrimaryRequested += (_, file) => StageRequested?.Invoke(this, [file.Path]);
        Unstaged.DiscardRequested += (_, file) => DiscardRequested?.Invoke(this, [file]);
        Unstaged.FileActivated += (_, file) => Activated(file, ChangeListKind.Unstaged);
        Staged.PrimaryRequested += (_, file) => UnstageRequested?.Invoke(this, [file.Path]);
        Staged.FileActivated += (_, file) => Activated(file, ChangeListKind.Staged);
        Unstaged.FileContextRequested += (_, item) => FileContextRequested?.Invoke(this, (item.File, ChangeListKind.Unstaged, item.Anchor));
        Staged.FileContextRequested += (_, item) => FileContextRequested?.Invoke(this, (item.File, ChangeListKind.Staged, item.Anchor));
        Conflicts.FileContextRequested += (_, item) => FileContextRequested?.Invoke(this, (item.File, ChangeListKind.Conflicted, item.Anchor));

        var conflictsHead = Head(_conflictsHead, null);
        conflictsHead.Margin = new Thickness(6, 0, 4, 4);
        _conflictsArea = new Border
        {
            Margin = new Thickness(10, 10, 10, 4),
            Padding = new Thickness(8, 8, 8, 10),
            BorderThickness = new Thickness(1),
            Child = new DockPanel { Children = { conflictsHead, Conflicts } },
        }.Use(Border.BackgroundProperty, "Mat.DangerBg").Use(Border.CornerRadiusProperty, "Mat.RadiusLg").Use(Border.BorderBrushProperty, "Mat.DangerLine");
        Conflicts.MaxHeight = 200;
        Conflicts.Margin = new Thickness(0);

        var staged = Area(_stagedHead, UnstageAllButton, Staged, _emptyStaged);
        var unstaged = Area(_unstagedHead, StageAllButton, Unstaged, _emptyUnstaged);

        // like SourceTree: the staged files take the room they need (at most half), the unstaged ones the rest
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        layout.Children.Add(_conflictsArea);
        Grid.SetRow(staged, 1);
        layout.Children.Add(staged);
        SizeChanged += (_, e) => staged.MaxHeight = Math.Max(staged.MinHeight, e.NewSize.Height * 0.5);
        var middle = RepoUi.Line();
        middle.Margin = new Thickness(14, 2, 14, 2);
        Grid.SetRow(middle, 2);
        layout.Children.Add(middle);
        Grid.SetRow(unstaged, 3);
        layout.Children.Add(unstaged);
        Content = layout;
        AutomationProperties.SetName(this, "Staging");
        CommitArea = BuildCommitArea();
        UpdateCommitState();
    }

    /// <summary>
    /// The commit message and its buttons – a part of its own that the tab Änderungen lays across its bottom (SourceTree): summary with counter,
    /// description, Amend, Sofort pushen, the shortcut, Commit.
    /// </summary>
    public Control CommitArea { get; }

    /// <summary>"Sofort pushen": the view pushes the branch after the commit (remembered in the settings).</summary>
    public CheckBox PushAfterCommitBox { get; } = new() { Content = T("Sofort pushen", "Push right away") };

    /// <summary>Shows the setting "Sofort pushen" in the box (another repository's box may have changed it).</summary>
    public void SyncPushAfterCommit()
    {
        var wanted = SettingsService.Get().PushAfterCommit;
        if (PushAfterCommitBox.IsChecked == wanted)
        {
            return;
        }

        _syncingPush = true;
        try
        {
            PushAfterCommitBox.IsChecked = wanted;
        }
        finally
        {
            _syncingPush = false;
        }
    }

    private void OnSettingsChanged(object? sender, Core.Models.AppSettings settings) => Ui.Post(SyncPushAfterCommit);

    /// <summary>The list and the file the person chose last (the tab shows its diff).</summary>
    public (FileChange File, ChangeListKind Kind)? ActiveFile { get; private set; }

    private void Activated(FileChange file, ChangeListKind kind)
    {
        ActiveFile = (file, kind);
        foreach (var list in new[] { Conflicts, Staged, Unstaged }.Where(list => list.Kind != kind))
        {
            list.Select(null);
        }

        FileActivated?.Invoke(this, (file, kind));
    }

    /// <summary>Marks a file as the chosen one in its list (no event): the diff beside shows it.</summary>
    public void MarkActive(FileChange file, ChangeListKind kind)
    {
        ActiveFile = (file, kind);
        foreach (var list in new[] { Conflicts, Staged, Unstaged })
        {
            list.Select(list.Kind == kind ? file.Path : null);
        }
    }

    /// <summary>No file is chosen (the diff beside is empty).</summary>
    public void ClearActive()
    {
        ActiveFile = null;
        foreach (var list in new[] { Conflicts, Staged, Unstaged })
        {
            list.Select(null);
        }
    }

    private Control BuildCommitArea()
    {
        var summaryRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        summaryRow.Children.Add(SummaryBox);
        Counter.MinWidth = 52;
        Counter.TextAlignment = TextAlignment.Right;
        Grid.SetColumn(Counter, 1);
        summaryRow.Children.Add(Counter);

        // the owner's rule (CONCEPT §6): the actions below the form, left-aligned, the positive one first – Commit, then its options and the key
        AmendBox.VerticalAlignment = VerticalAlignment.Center;
        PushAfterCommitBox.VerticalAlignment = VerticalAlignment.Center;
        var hint = RepoUi.Muted(F("{0}+Enter committet", "{0}+Enter commits", Ui.CommandKey.Name));
        hint.VerticalAlignment = VerticalAlignment.Center;
        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 22,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { CommitButton, AmendBox, PushAfterCommitBox, hint },
        };

        var area = new Border
        {
            Padding = new Thickness(18, 12, 18, 14),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new StackPanel { Spacing = 8, Children = { summaryRow, DescriptionBox, actionRow } },
        }.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.Border");
        AutomationProperties.SetName(area, T("Commit-Nachricht", "Commit message"));
        return area;
    }

    public ChangeList Conflicts { get; } = new(ChangeListKind.Conflicted);

    public ChangeList Unstaged { get; } = new(ChangeListKind.Unstaged);

    public ChangeList Staged { get; } = new(ChangeListKind.Staged);

    public TextBox SummaryBox { get; } = new() { Watermark = T("Zusammenfassung (Pflicht)", "Summary (required)") };

    public TextBox DescriptionBox { get; } = new() { Watermark = T("Beschreibung (optional)", "Description (optional)") };

    public CheckBox AmendBox { get; } = new() { Content = "Amend" };

    public Button CommitButton { get; } = new Button { Content = new Controls.IconLabel { Icon = "check", Text = "Commit" } }.Themed("MatButton.Primary");

    public Button StageAllButton { get; } = RepoUi.SmallButton("plus", T("Alle stagen", "Stage all"));

    public Button UnstageAllButton { get; } = RepoUi.SmallButton("minus", T("Alle zurücknehmen", "Unstage all"));

    /// <summary>"23 / 72" – amber beyond the limit.</summary>
    public TextBlock Counter { get; } = new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs");

    public WorkingTreeStatus? Status { get; private set; }

    /// <summary>The full message: summary, an empty line, the description.</summary>
    public string Message
    {
        get
        {
            var summary = (SummaryBox.Text ?? "").Trim();
            var description = (DescriptionBox.Text ?? "").Trim();
            return description.Length == 0 ? summary : $"{summary}\n\n{description}";
        }
    }

    public event EventHandler<IReadOnlyList<string>>? StageRequested;

    public event EventHandler<IReadOnlyList<string>>? UnstageRequested;

    public event EventHandler<IReadOnlyList<FileChange>>? DiscardRequested;

    public event EventHandler? StageAllRequested;

    public event EventHandler? UnstageAllRequested;

    public event EventHandler<FileChange>? ResolveRequested;

    public event EventHandler<(FileChange File, ConflictSide Side)>? SideRequested;

    public event EventHandler<FileChange>? MarkResolvedRequested;

    public event EventHandler<(FileChange File, ChangeListKind Kind)>? FileActivated;

    public event EventHandler<(FileChange File, ChangeListKind Kind, Control Anchor)>? FileContextRequested;

    public event EventHandler<CommitRequest>? CommitRequested;

    /// <summary>Reading the last message for Amend failed.</summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>Shows the state of the working tree (the message the person typed stays).</summary>
    public void Update(WorkingTreeStatus status)
    {
        Status = status;
        Conflicts.Files = status.Conflicted;
        Unstaged.Files = status.Unstaged;
        Staged.Files = status.Staged;
        _conflictsArea.IsVisible = status.Conflicted.Count > 0;
        _conflictsHead.Text = F("KONFLIKTE · {0}", "CONFLICTS · {0}", status.Conflicted.Count);
        _unstagedHead.Text = F("NICHT GESTAGED · {0}", "UNSTAGED · {0}", status.Unstaged.Count);
        _stagedHead.Text = F("GESTAGED · {0}", "STAGED · {0}", status.Staged.Count);
        _emptyUnstaged.IsVisible = status.Unstaged.Count == 0;
        _emptyStaged.IsVisible = status.Staged.Count == 0;
        StageAllButton.IsEnabled = status.Unstaged.Count > 0;
        UnstageAllButton.IsEnabled = status.Staged.Count > 0;
        if (status.Operation == RepositoryOperation.Merge && SummaryBox.Text is null or "" && status.OperationDetail is { Length: > 0 } merged)
        {
            SummaryBox.Text = $"Merge {merged}";
        }

        UpdateCommitState();
    }

    /// <summary>After a commit: empty boxes, Amend off.</summary>
    public void ClearMessage()
    {
        _amendVersion++;
        _savedSummary = _savedDescription = "";
        AmendBox.IsChecked = false;
        SummaryBox.Text = "";
        DescriptionBox.Text = "";
        UpdateCommitState();
    }

    /// <summary>A write of the view runs: the commit button waits for it (a second Ctrl/Cmd+Enter must not start a second commit).</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateCommitState();
    }

    /// <summary>Commits as the button does (when it is enabled).</summary>
    public void RequestCommit()
    {
        UpdateCommitState();
        if (!CommitButton.IsEnabled)
        {
            return;
        }

        CommitRequested?.Invoke(this, new CommitRequest(Message, Amend: AmendBox.IsChecked == true, AllowEmpty: Status?.Operation == RepositoryOperation.Merge));
    }

    private void OnMessageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier))
        {
            e.Handled = true;
            RequestCommit();
        }
    }

    private void UpdateCommitState()
    {
        var length = (SummaryBox.Text ?? "").Trim().Length;
        Counter.Text = $"{length} / {SummaryLimit}";
        Counter.Use(TextBlock.ForegroundProperty, length > SummaryLimit ? "Mat.WarningText" : "Mat.TextFaint");
        ToolTip.SetTip(Counter, length > SummaryLimit ? T("Die Zusammenfassung ist länger als 72 Zeichen – viele Werkzeuge kürzen sie.", "The summary is longer than 72 characters – many tools cut it short.") : T("Zeichen der Zusammenfassung", "Characters of the summary"));
        var staged = Status?.Staged.Count ?? 0;
        var amend = AmendBox.IsChecked == true;
        var conflicts = Status?.Conflicted.Count ?? 0;
        var merging = Status?.Operation == RepositoryOperation.Merge;
        CommitButton.IsEnabled = !_busy && length > 0 && conflicts == 0 && (staged > 0 || amend || merging);
        var text = amend
            ? staged > 0 ? F("Amend mit {0}", "Amend with {0}", Texts.Count(staged, T("Datei", "file"), T("Dateien", "files"))) : T("Commit ändern", "Amend commit")
            : staged > 0 ? F("{0} committen", "Commit {0}", Texts.Count(staged, T("Datei", "file"), T("Dateien", "files"))) : merging ? T("Merge committen", "Commit merge") : "Commit";
        CommitButton.Content = new Controls.IconLabel { Icon = "check", Text = text };
        AutomationProperties.SetName(CommitButton, text);
        ToolTip.SetTip(CommitButton, conflicts > 0 ? T("Erst die Konflikte lösen", "Resolve the conflicts first") : staged == 0 && !amend && !merging ? T("Stage zuerst Dateien", "Stage files first") : $"{text} ({Ui.CommandKey.Name}+Enter)");
    }

    private async Task AmendChangedAsync()
    {
        var version = ++_amendVersion;
        if (AmendBox.IsChecked != true)
        {
            SummaryBox.Text = _savedSummary;
            DescriptionBox.Text = _savedDescription;
            UpdateCommitState();
            return;
        }

        _savedSummary = SummaryBox.Text ?? "";
        _savedDescription = DescriptionBox.Text ?? "";
        try
        {
            var message = await GitService.LastCommitMessageAsync(_root);
            if (version != _amendVersion)
            {
                return;
            }

            var lines = message.Replace("\r", "", StringComparison.Ordinal).Split('\n');
            SummaryBox.Text = lines[0];
            DescriptionBox.Text = string.Join('\n', lines.Skip(1)).Trim();
        }
        catch (Exception exception) when (exception is GitException or Core.Models.BusinessException)
        {
            AmendBox.IsChecked = false;
            Failed?.Invoke(this, exception);
        }

        UpdateCommitState();
    }

    private static DockPanel Head(TextBlock caption, Button? button)
    {
        var head = new DockPanel { Margin = new Thickness(18, 8, 12, 2), Height = 30 };
        if (button is not null)
        {
            DockPanel.SetDock(button, Dock.Right);
            head.Children.Add(button);
        }

        head.Children.Add(caption);
        DockPanel.SetDock(head, Dock.Top);
        return head;
    }

    private static Grid Area(TextBlock caption, Button button, ChangeList list, TextBlock empty)
    {
        var area = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), MinHeight = 90 };
        area.Children.Add(Head(caption, button));
        list.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetRow(list, 1);
        area.Children.Add(list);
        empty.Margin = new Thickness(18, 4, 18, 0);
        empty.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(empty, 1);
        area.Children.Add(empty);
        return area;
    }
}
