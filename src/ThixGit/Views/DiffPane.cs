using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;
using ThixGit.Core.Platform;
using ThixGit.Dialogs;

namespace ThixGit.Views;

/// <summary>What a <see cref="DiffPane"/> shows.</summary>
public enum DiffPaneMode
{
    Empty,
    Diff,
    Blame,
    History,
}

/// <summary>
/// The diff of one file of a repository with its header: the path (old → new for renames), the added and removed lines, the layout
/// (unified / side by side), "Leerzeichen ignorieren", the context lines, Dateiverlauf, Blame, Im Ordner zeigen, Mit Standardprogramm öffnen
/// and Schließen. <see cref="ShowAsync"/> loads the diff through <c>GitService.DiffAsync</c> and stages, unstages or discards hunks and
/// selected lines through GitService (discarding asks first), then loads again. <see cref="ShowBlameAsync"/> and <see cref="ShowHistoryAsync"/>
/// show the blame and the history of the file instead. Errors show in a bar above the diff – never a crash. Several panes per window work.
/// </summary>
public sealed class DiffPane : UserControl
{
    private static readonly int[] ContextSteps = [0, 1, 2, 3, 5, 10, 25, 100];

    private readonly DiffView _view = new();
    private readonly BlameView _blame = new();
    private readonly FileHistoryView _history;
    private readonly GitErrorBar _message = new() { Margin = new Thickness(16, 12, 16, 0) };
    private readonly ContentControl _body = new();
    private readonly TextBlock _folder = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.LeadingCharacterEllipsis };
    private readonly TextBlock _fileName = new() { FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsMd, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _subtitle = new() { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _additions = new() { FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _deletions = new() { FontSize = MatTokens.Type.FsSm, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _unified = LayoutToggle("list", T("Einheitlich", "Unified"));
    private readonly Button _sideBySide = LayoutToggle("columns", T("Nebeneinander", "Side by side"));
    private readonly CheckBox _ignoreWhitespace = new() { Content = T("Leerzeichen ignorieren", "Ignore whitespace"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _contextText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm, MinWidth = 104, TextAlignment = TextAlignment.Center };
    private readonly Button _lessContext = SmallIconButton("minus", T("Weniger Kontext", "Less context"));
    private readonly Button _moreContext = SmallIconButton("plus", T("Mehr Kontext", "More context"));
    private readonly Button _historyButton = ModeToggle("clock", T("Dateiverlauf", "File history"));
    private readonly Button _blameButton = ModeToggle("user", "Blame");
    private readonly Button _reveal = SmallIconButton("folder-open", T("Im Ordner zeigen", "Show in folder"));
    private readonly Button _open = SmallIconButton("external", T("Mit Standardprogramm öffnen", "Open with default app"));
    private readonly Button _close = SmallIconButton("x", T("Schließen", "Close"));
    private readonly Button _compactLayout = SmallIconButton("columns", T("Nebeneinander zeigen", "Show side by side"));
    private readonly Button _more = SmallIconButton("more-horizontal", T("Weitere: Leerzeichen, Kontext, Dateiverlauf, Blame, Ordner", "More: whitespace, context, file history, blame, folder"));
    private readonly StackPanel _compactTools;
    private readonly DockPanel _toolRow;
    private bool _isCompactHeader;
    private readonly StackPanel _diffTools;
    private readonly Border _header;
    private readonly Control _closeDivider = Divider();
    private readonly MatIcon _emptyIcon = new() { Icon = "file-text", Size = 30, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _emptyText = new() { Text = T("Wähle eine Datei, um ihre Änderungen zu sehen.", "Choose a file to see its changes."), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
    private readonly StackPanel _empty;
    private bool _canClose = true;
    private DiffRequest? _request;
    private DiffActions _actions;
    private int _contextLines = 3;
    private string? _path;
    private string? _blameSha;
    private CancellationTokenSource? _loading;
    private bool _busy;
    private bool _updating;
    private bool _layoutChosen;

    public DiffPane(string root)
    {
        Root = root;
        _history = new FileHistoryView(root);
        _view.Layout = DefaultLayout;
        _view.TabWidth = DefaultTabWidth;
        _blame.TabWidth = DefaultTabWidth;
        _view.StageRequested += (_, selection) => _ = ApplyAsync(DiffActions.Stage, selection);
        _view.UnstageRequested += (_, selection) => _ = ApplyAsync(DiffActions.Unstage, selection);
        _view.DiscardRequested += (_, selection) => _ = ApplyAsync(DiffActions.Discard, selection);
        _blame.CommitActivated += (_, sha) => CommitActivated?.Invoke(this, sha);
        _history.CommitActivated += (_, sha) => CommitActivated?.Invoke(this, sha);

        _unified.Click += (_, _) => ChooseLayout(DiffLayout.Unified);
        _sideBySide.Click += (_, _) => ChooseLayout(DiffLayout.SideBySide);
        _ignoreWhitespace.IsCheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _ = ReloadAsync();
            }
        };
        _lessContext.Click += (_, _) => StepContext(-1);
        _moreContext.Click += (_, _) => StepContext(+1);
        _historyButton.Click += (_, _) => _ = ToggleModeAsync(DiffPaneMode.History);
        _blameButton.Click += (_, _) => _ = ToggleModeAsync(DiffPaneMode.Blame);
        _reveal.Click += (_, _) => Reveal();
        _open.Click += (_, _) => OpenWithDefaultProgram();
        _close.Click += (_, _) => Closed?.Invoke(this, EventArgs.Empty);

        _folder.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _subtitle.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _additions.Use(TextBlock.ForegroundProperty, "Mat.SuccessText");
        _deletions.Use(TextBlock.ForegroundProperty, "Mat.DangerText");
        _contextText.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");

        var fileIcon = new MatIcon { Icon = "file-text", Size = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) }
            .Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        var path = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _folder, _fileName } };
        var counts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _additions, _deletions } };
        // the compact header (below the graph): the layout as one switch and "…" with everything else – one row instead of two
        _compactLayout.Click += (_, _) => ChooseLayout(_view.Layout == DiffLayout.Unified ? DiffLayout.SideBySide : DiffLayout.Unified);
        var more = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        more.Opening += (_, _) => FillMoreMenu(more);
        _more.Flyout = more;
        _compactTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, IsVisible = false, VerticalAlignment = VerticalAlignment.Center, Children = { _compactLayout, _more } };
        var fileActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _compactTools, _reveal, _open, _closeDivider, _close } };
        var titleRow = new DockPanel();
        DockPanel.SetDock(fileIcon, Dock.Left);
        DockPanel.SetDock(fileActions, Dock.Right);
        DockPanel.SetDock(counts, Dock.Right);
        titleRow.Children.Add(fileIcon);
        titleRow.Children.Add(fileActions);
        titleRow.Children.Add(counts);
        titleRow.Children.Add(new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { path, _subtitle } });

        var layoutGroup = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _unified, _sideBySide } } }
            .Use(Border.BackgroundProperty, "Mat.Surface2");
        var contextGroup = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _lessContext, _contextText, _moreContext } };
        _diffTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, VerticalAlignment = VerticalAlignment.Center, Children = { layoutGroup, _ignoreWhitespace, contextGroup } };
        var modeTools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _historyButton, _blameButton } };
        var toolRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(modeTools, Dock.Right);
        toolRow.Children.Add(modeTools);
        toolRow.Children.Add(_diffTools);
        _toolRow = toolRow;

        _header = new Border
        {
            Padding = new Thickness(18, 12, 12, 10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Children = { titleRow, toolRow } },
        }.Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.BackgroundProperty, "Mat.Surface");

        _emptyIcon.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        _emptyText.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _empty = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _emptyIcon, _emptyText },
        };

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        grid.Children.Add(_header);
        Grid.SetRow(_message, 1);
        grid.Children.Add(_message);
        Grid.SetRow(_body, 2);
        _body.Margin = new Thickness(0, 4, 0, 0);
        grid.Children.Add(_body);
        Content = grid;
        this.Use(BackgroundProperty, "Mat.Surface");
        // a narrow pane (beside a file list): the switches show their icons only (the words are their tooltips)
        SizeChanged += (_, e) => ApplyWidth(e.NewSize.Width);
        Show(DiffPaneMode.Empty);
    }

    /// <summary>The layout of new panes (the setting "Diff-Darstellung"; applies to panes made after it is set).</summary>
    public static DiffLayout DefaultLayout { get; set; } = DiffLayout.Unified;

    /// <summary>Spaces per tab in new panes (the setting "Tabulatorbreite").</summary>
    public static int DefaultTabWidth { get; set; } = 4;

    public string Root { get; }

    /// <summary>
    /// "Schließen" (×, Escape) – and a working-tree / index diff whose file has no such change any more (the place showing the pane clears it
    /// or closes its tab).
    /// </summary>
    public event EventHandler? Closed;

    /// <summary>Whether the header has "Schließen" and Escape closes (false: the pane is a fixed part of a view, e.g. beside a file list).</summary>
    public bool CanClose
    {
        get => _canClose;
        set
        {
            _canClose = value;
            _close.IsVisible = value;
            _closeDivider.IsVisible = value;
        }
    }

    /// <summary>
    /// One header row instead of two (the diff below the graph, where height is scarce): the file, its counts, a layout switch and "…" with
    /// Leerzeichen ignorieren, the context, Dateiverlauf, Blame, Im Ordner zeigen and Mit Standardprogramm öffnen.
    /// </summary>
    public bool IsCompactHeader
    {
        get => _isCompactHeader;
        set
        {
            _isCompactHeader = value;
            _toolRow.IsVisible = !value;
            _compactTools.IsVisible = value;
            _reveal.IsVisible = _open.IsVisible = !value;
            _header.Padding = value ? new Thickness(16, 8, 10, 8) : new Thickness(18, 12, 12, 10);
            UpdateLayoutToggles();
        }
    }

    /// <summary>The words of the empty pane (no file chosen).</summary>
    public string EmptyText
    {
        get => _emptyText.Text ?? "";
        set => _emptyText.Text = value;
    }

    /// <summary>Shows nothing (the empty pane with <see cref="EmptyText"/>); a load that still runs is dropped.</summary>
    public void Clear()
    {
        NewLoad();
        _request = null;
        _path = null;
        _view.Diff = null;
        _message.Hide();
        Show(DiffPaneMode.Empty);
    }

    /// <summary>A commit picked in history/blame → select it in the graph.</summary>
    public event EventHandler<string>? CommitActivated;

    /// <summary>What the pane shows now.</summary>
    public DiffPaneMode Mode { get; private set; }

    /// <summary>The diff view (several panes: each has its own).</summary>
    public DiffView DiffView => _view;

    public BlameView BlameView => _blame;

    public FileHistoryView HistoryView => _history;

    /// <summary>The request of the diff shown (with the pane's context lines and whitespace option), or null.</summary>
    public DiffRequest? Request => _request is null ? null : EffectiveRequest(_request);

    /// <summary>Unified or side by side.</summary>
    public DiffLayout Layout
    {
        get => _view.Layout;
        set => ChooseLayout(value);
    }

    /// <summary>The message above the diff (tests).</summary>
    internal string? MessageText => _message.Text;

    /// <summary>Tests answer the question before discarding instead of a dialog.</summary>
    internal Func<string, Task<bool>>? ConfirmDiscardForTests { get; set; }

    /// <summary>The queue of the repository view's writes: partial staging waits for the writes before it (null: runs at once).</summary>
    internal Func<Func<Task>, Task>? RunWrite { get; set; }

    /// <summary>
    /// Shows the diff of <paramref name="request"/> (its ContextLines and IgnoreWhitespace become the pane's) with the buttons of
    /// <paramref name="actions"/>: Stage/Discard for a working-tree diff, Unstage for an index diff, None for commits.
    /// </summary>
    public async Task ShowAsync(DiffRequest request, DiffActions actions)
    {
        ArgumentNullException.ThrowIfNull(request);
        ApplyDefaults();
        _request = request;
        _actions = actions;
        _path = request.Path;
        _contextLines = Math.Max(0, request.ContextLines);
        _updating = true;
        _ignoreWhitespace.IsChecked = request.IgnoreWhitespace;
        _updating = false;
        Show(DiffPaneMode.Diff);
        await ReloadAsync();
    }

    /// <summary>The blame of <paramref name="path"/> at <paramref name="sha"/> (null = the working tree).</summary>
    public async Task ShowBlameAsync(string path, string? sha)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _blameSha = sha;
        Show(DiffPaneMode.Blame);
        var token = NewLoad();
        try
        {
            var lines = await GitService.BlameAsync(Root, path, sha, token);
            if (!token.IsCancellationRequested)
            {
                _message.Hide();
                _blame.Lines = lines;
                _subtitle.Text = sha is null ? $"Blame · {Blocks(lines)}" : F("Blame bei {0} · {1}", "Blame at {0} · {1}", sha[..Math.Min(7, sha.Length)], Blocks(lines));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _blame.Lines = [];
            _message.Show(exception);
        }
    }

    /// <summary>The commits that changed <paramref name="path"/> and the diff of the selected one.</summary>
    public async Task ShowHistoryAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        Show(DiffPaneMode.History);
        var token = NewLoad();
        try
        {
            _history.DiffView.Layout = _view.Layout;
            // a newer load (another file, a diff, the blame) cancels this one: its late result never overwrites what is shown now
            if (!await _history.LoadAsync(path, token) || token.IsCancellationRequested)
            {
                return;
            }

            _message.Hide();
            var count = _history.Commits.Count;
            _subtitle.Text = count == 1 ? T("Dateiverlauf · 1 Commit", "File history · 1 commit") : F("Dateiverlauf · {0} Commits", "File history · {0} commits", count);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            if (!token.IsCancellationRequested)
            {
                _message.Show(exception);
            }
        }
    }

    /// <summary>
    /// The repository changed (the view read it again): a working-tree or index diff is read again – kept as it is (scroll position,
    /// selection) when nothing changed – and the pane closes when the file has no such change any more (all staged, discarded, committed).
    /// Commit diffs, blame and history do not change.
    /// </summary>
    internal async Task RefreshForRepositoryAsync(WorkingTreeStatus status)
    {
        if (Mode != DiffPaneMode.Diff || _busy || _request is not { Source: DiffSource.WorkingTree or DiffSource.Index } request)
        {
            return;
        }

        var listed = request.Source == DiffSource.Index
            ? status.Staged.Any(file => file.Path == request.Path)
            : status.Unstaged.Any(file => file.Path == request.Path) || status.Conflicted.Any(file => file.Path == request.Path);
        if (!listed)
        {
            NewLoad();
            Closed?.Invoke(this, EventArgs.Empty);
            return;
        }

        await ReloadAsync(keepWhenSame: true);
    }

    /// <summary>Loads the diff again (after staging, or when the repository changed).</summary>
    public Task ReloadAsync() => ReloadAsync(keepWhenSame: false);

    private async Task ReloadAsync(bool keepWhenSame)
    {
        if (_request is null)
        {
            return;
        }

        var request = EffectiveRequest(_request);
        var token = NewLoad();
        UpdateContextText();
        try
        {
            var diff = await GitService.DiffAsync(Root, request, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (keepWhenSame && _view.Diff is { } shown && SameDiff(shown, diff))
            {
                return; // nothing changed: the selection and the scroll position stay
            }

            // a diff without white space is not what is in the files: partial staging from it would not apply
            _view.Actions = request.IgnoreWhitespace ? DiffActions.None : _actions;
            _view.Diff = diff;
            UpdateHeader(diff);
            if (request.IgnoreWhitespace && _actions != DiffActions.None)
            {
                _message.Show(T("Ohne Leerzeichen lässt sich nicht teilweise stagen – schalte „Leerzeichen ignorieren“ dazu aus.", "You can’t stage parts while whitespace is ignored – turn off “Ignore whitespace” for that."), InfoSeverity.Info);
            }
            else if (_message.IsVisible && !_busy)
            {
                _message.Hide();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _view.Diff = null;
            _message.Show(exception);
        }
    }

    /// <summary>Stage, unstage or discard a selection through GitService (discard asks first), then reload.</summary>
    internal async Task ApplyAsync(DiffActions action, PatchSelection selection)
    {
        var diff = _view.Diff;
        if (diff is null || _busy)
        {
            return;
        }

        if (action == DiffActions.Discard && !await ConfirmDiscardAsync(diff, selection))
        {
            return;
        }

        _busy = true;
        try
        {
            async Task Write()
            {
                switch (action)
                {
                    case DiffActions.Stage:
                        await GitService.StagePatchAsync(Root, diff, selection);
                        break;
                    case DiffActions.Unstage:
                        await GitService.UnstagePatchAsync(Root, diff, selection);
                        break;
                    default:
                        await GitService.DiscardPatchAsync(Root, diff, selection);
                        break;
                }
            }

            await (RunWrite is { } queue ? queue(Write) : Write());

            _message.Hide();
            _busy = false;
            await ReloadAsync();
            if (_view.Diff is { Hunks.Count: 0, IsBinary: false, IsTooLarge: false })
            {
                _message.Show(action switch
                {
                    DiffActions.Stage => T("Alle Änderungen dieser Datei sind gestagt.", "All changes of this file are staged."),
                    DiffActions.Unstage => T("Von dieser Datei ist nichts mehr gestagt.", "Nothing of this file is staged anymore."),
                    _ => T("Die Datei hat keine Änderungen mehr.", "The file has no changes anymore."),
                }, InfoSeverity.Success);
            }
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _message.Show(exception);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task<bool> ConfirmDiscardAsync(FileDiff diff, PatchSelection selection)
    {
        var what = selection.Lines.Count > 0
            ? selection.Lines.Count == 1 ? T("Die gewählte Zeile", "The chosen line") : F("Die {0} gewählten Zeilen", "The {0} chosen lines", selection.Lines.Count)
            : selection.Hunks.Count == 1 ? T("Dieser Abschnitt", "This hunk") : T("Diese Abschnitte", "These hunks");
        var message = F("{0} in „{1}“ gehen verloren. Das lässt sich nicht rückgängig machen.", "{0} in “{1}” will be lost. This can’t be undone.", what, System.IO.Path.GetFileName(diff.Path));
        if (ConfirmDiscardForTests is { } confirm)
        {
            return await confirm(message);
        }

        return await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Änderungen verwerfen?", "Discard changes?"), message, T("Verwerfen", "Discard"), isDestructive: true);
    }

    /// <summary>The same diff text (paths, kind, modes, hunks and their lines) – a reload that changed nothing.</summary>
    internal static bool SameDiff(FileDiff left, FileDiff right) =>
        left.Path == right.Path && left.OldPath == right.OldPath && left.Kind == right.Kind && left.IsBinary == right.IsBinary
        && left.IsTooLarge == right.IsTooLarge && left.OldMode == right.OldMode && left.NewMode == right.NewMode
        && left.RawPatchHeader == right.RawPatchHeader && left.TextEncoding == right.TextEncoding && left.Hunks.Count == right.Hunks.Count
        && left.Hunks.Zip(right.Hunks).All(pair => pair.First.Header == pair.Second.Header && pair.First.OldStart == pair.Second.OldStart
            && pair.First.NewStart == pair.Second.NewStart && pair.First.Lines.SequenceEqual(pair.Second.Lines));

    private DiffRequest EffectiveRequest(DiffRequest request) =>
        request with { ContextLines = _contextLines, IgnoreWhitespace = _ignoreWhitespace.IsChecked == true };

    private CancellationToken NewLoad()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = new CancellationTokenSource();
        return _loading.Token;
    }

    private void Show(DiffPaneMode mode)
    {
        Mode = mode;
        _body.Content = mode switch
        {
            DiffPaneMode.Blame => _blame,
            DiffPaneMode.History => _history,
            DiffPaneMode.Diff => _view,
            _ => _empty,
        };
        _header.IsVisible = mode != DiffPaneMode.Empty;
        _diffTools.IsVisible = mode == DiffPaneMode.Diff;
        MarkMode(_historyButton, mode == DiffPaneMode.History);
        MarkMode(_blameButton, mode == DiffPaneMode.Blame);
        _historyButton.IsEnabled = _blameButton.IsEnabled = _path is not null;
        var exists = _path is not null && File.Exists(FullPath(_path));
        _reveal.IsEnabled = exists;
        _open.IsEnabled = exists;
        ShowPath(_path is null ? null : mode == DiffPaneMode.Diff ? _request?.OldPath : null, _path);
        if (mode != DiffPaneMode.Diff)
        {
            _additions.Text = "";
            _deletions.Text = "";
            _subtitle.Text = mode == DiffPaneMode.Blame ? "Blame" : mode == DiffPaneMode.History ? T("Dateiverlauf", "File history") : "";
        }

        _subtitle.IsVisible = mode != DiffPaneMode.Diff || _subtitle.Text is { Length: > 0 };
        UpdateContextText();
        UpdateLayoutToggles();
    }

    private async Task ToggleModeAsync(DiffPaneMode mode)
    {
        if (_path is null)
        {
            return;
        }

        if (Mode == mode)
        {
            if (_request is not null)
            {
                Show(DiffPaneMode.Diff);
                await ReloadAsync();
            }
            else
            {
                Show(mode);
            }

            return;
        }

        if (mode == DiffPaneMode.Blame)
        {
            // a commit's file: blame at that commit; the working tree or the index: blame of the working tree
            var sha = _request is { Source: DiffSource.Commit or DiffSource.Range, Sha: { } commit }
                ? _view.Diff?.Kind == FileChangeKind.Deleted ? commit + "^" : commit
                : _blameSha;
            await ShowBlameAsync(_path, sha);
        }
        else
        {
            await ShowHistoryAsync(_path);
        }
    }

    private void UpdateHeader(FileDiff diff)
    {
        ShowPath(diff.OldPath is { Length: > 0 } old && old != diff.Path ? old : null, diff.Path);
        int added = 0, removed = 0;
        foreach (var line in diff.Hunks.SelectMany(hunk => hunk.Lines))
        {
            if (line.Kind == DiffLineKind.Added)
            {
                added++;
            }
            else if (line.Kind == DiffLineKind.Removed)
            {
                removed++;
            }
        }

        var binary = diff.IsBinary || diff.IsTooLarge;
        // layout, white space and context mean nothing without a text diff
        _diffTools.IsVisible = Mode == DiffPaneMode.Diff && !binary;
        _additions.Text = binary ? "" : $"+{added}";
        _deletions.Text = binary ? "" : $"−{removed}";
        _subtitle.Text = SubtitleOf(diff);
        _subtitle.IsVisible = _subtitle.Text.Length > 0;
        var exists = File.Exists(FullPath(diff.Path));
        _reveal.IsEnabled = exists;
        _open.IsEnabled = exists;
    }

    private string SubtitleOf(FileDiff diff)
    {
        var source = _request?.Source switch
        {
            DiffSource.WorkingTree => T("Nicht gestagt", "Unstaged"),
            DiffSource.Index => T("Gestagt", "Staged"),
            DiffSource.Commit when _request.Sha is { } sha => $"Commit {sha[..Math.Min(7, sha.Length)]}",
            DiffSource.Range when _request.FromSha is { } from && _request.Sha is { } to => $"{from[..Math.Min(7, from.Length)]} … {to[..Math.Min(7, to.Length)]}",
            _ => "",
        };
        var kind = diff.Kind switch
        {
            FileChangeKind.Added or FileChangeKind.Untracked => T("neue Datei", "new file"),
            FileChangeKind.Deleted => T("gelöscht", "deleted"),
            FileChangeKind.Renamed => T("umbenannt", "renamed"),
            FileChangeKind.Copied => T("kopiert", "copied"),
            FileChangeKind.TypeChanged => T("Typ geändert", "type changed"),
            _ => "",
        };
        return string.Join(" · ", new[] { source, kind }.Where(part => part.Length > 0));
    }

    /// <summary>"src/app/" muted and "Program.cs" bold; a rename as "old/name.cs → new/name.cs".</summary>
    private void ShowPath(string? oldPath, string? path)
    {
        if (path is null)
        {
            _folder.Text = "";
            _fileName.Text = T("Keine Datei gewählt", "No file chosen");
            return;
        }

        var slash = path.LastIndexOf('/');
        var folder = slash >= 0 ? path[..(slash + 1)] : "";
        _folder.Text = oldPath is { Length: > 0 } && oldPath != path ? $"{oldPath}  →  {folder}" : folder;
        _fileName.Text = slash >= 0 ? path[(slash + 1)..] : path;
        AutomationProperties.SetName(_fileName, path);
    }

    private void SetLayout(DiffLayout layout)
    {
        _view.Layout = layout;
        _history.DiffView.Layout = layout;
        UpdateLayoutToggles();
    }

    /// <summary>Below 900 px the switches show only their icons, below 720 px the context tools go too.</summary>
    private void ApplyWidth(double width)
    {
        var compact = width < 900;
        foreach (var button in new[] { _unified, _sideBySide, _historyButton, _blameButton })
        {
            if (button.Content is IconLabel label)
            {
                label.IsTextVisible = !compact;
            }
        }

        _ignoreWhitespace.Content = compact ? T("Ohne Leerzeichen", "No whitespace") : T("Leerzeichen ignorieren", "Ignore whitespace");
        ToolTip.SetTip(_ignoreWhitespace, T("Leerzeichen ignorieren", "Ignore whitespace"));
        _contextText.MinWidth = compact ? 0 : 104;
        _contextText.Text = ContextWords(compact);
        _diffToolsCompact = compact;
    }

    private bool _diffToolsCompact;

    private string ContextWords(bool compact) =>
        compact ? F("Kontext {0}", "Context {0}", _contextLines) : _contextLines == 1 ? T("1 Zeile Kontext", "1 line of context") : F("{0} Zeilen Kontext", "{0} lines of context", _contextLines);

    /// <summary>The person chose a layout in this pane: it stays for the next files (the setting applies only until then).</summary>
    private void ChooseLayout(DiffLayout layout)
    {
        _layoutChosen = true;
        SetLayout(layout);
    }

    /// <summary>
    /// The settings' layout and tab width for the next diff (a pane stays open now – below the graph, in the tab Änderungen – so a changed
    /// setting reaches it); a layout chosen in the pane stays.
    /// </summary>
    private void ApplyDefaults()
    {
        if (!_layoutChosen && _view.Layout != DefaultLayout)
        {
            SetLayout(DefaultLayout);
        }

        _view.TabWidth = DefaultTabWidth;
        _blame.TabWidth = DefaultTabWidth;
    }

    private void UpdateLayoutToggles()
    {
        MarkSegment(_unified, _view.Layout == DiffLayout.Unified);
        MarkSegment(_sideBySide, _view.Layout == DiffLayout.SideBySide);
        var sideBySide = _view.Layout == DiffLayout.SideBySide;
        _compactLayout.Content = new MatIcon { Icon = sideBySide ? "list" : "columns", Size = 16 };
        var tip = sideBySide ? T("Einheitlich zeigen", "Show unified") : T("Nebeneinander zeigen", "Show side by side");
        ToolTip.SetTip(_compactLayout, tip);
        AutomationProperties.SetName(_compactLayout, tip);
        _compactLayout.IsVisible = Mode == DiffPaneMode.Diff || Mode == DiffPaneMode.History;
    }

    /// <summary>The items of "…" in the compact header, as things are now.</summary>
    private void FillMoreMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        var diff = Mode == DiffPaneMode.Diff && _diffTools.IsVisible;
        if (diff)
        {
            var whitespace = _ignoreWhitespace.IsChecked == true;
            menu.Items.Add(RepoUi.Item(T("Leerzeichen ignorieren", "Ignore whitespace"), whitespace ? "check" : null, () => _ignoreWhitespace.IsChecked = !whitespace));
            menu.Items.Add(RepoUi.Item(F("Mehr Kontext ({0})", "More context ({0})", ContextWords(compact: false)), "plus", () => StepContext(+1), _moreContext.IsEnabled));
            menu.Items.Add(RepoUi.Item(T("Weniger Kontext", "Less context"), "minus", () => StepContext(-1), _lessContext.IsEnabled));
            menu.Items.Add(RepoUi.Separator());
        }

        var hasPath = _path is not null;
        menu.Items.Add(RepoUi.Item(Mode == DiffPaneMode.History ? T("Zurück zum Diff", "Back to diff") : T("Dateiverlauf", "File history"), "clock", () => _ = ToggleModeAsync(DiffPaneMode.History), hasPath));
        menu.Items.Add(RepoUi.Item(Mode == DiffPaneMode.Blame ? T("Zurück zum Diff", "Back to diff") : "Blame", "user", () => _ = ToggleModeAsync(DiffPaneMode.Blame), hasPath));
        menu.Items.Add(RepoUi.Separator());
        var exists = _path is not null && File.Exists(FullPath(_path));
        menu.Items.Add(RepoUi.Item(T("Im Ordner zeigen", "Show in folder"), "folder-open", Reveal, exists));
        menu.Items.Add(RepoUi.Item(T("Mit Standardprogramm öffnen", "Open with default app"), "external", OpenWithDefaultProgram, exists));
    }

    private void StepContext(int direction)
    {
        var index = Array.FindIndex(ContextSteps, step => step >= _contextLines);
        index = index < 0 ? ContextSteps.Length - 1 : ContextSteps[index] == _contextLines ? index + direction : direction > 0 ? index : index - 1;
        _contextLines = ContextSteps[Math.Clamp(index, 0, ContextSteps.Length - 1)];
        _ = ReloadAsync();
    }

    private void UpdateContextText()
    {
        _contextText.Text = ContextWords(_diffToolsCompact);
        _lessContext.IsEnabled = _contextLines > ContextSteps[0];
        _moreContext.IsEnabled = _contextLines < ContextSteps[^1];
    }

    private string FullPath(string path) => System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, path));

    private void Reveal()
    {
        if (_path is not null && File.Exists(FullPath(_path)))
        {
            FileSystemActions.Reveal(FullPath(_path));
        }
    }

    private void OpenWithDefaultProgram()
    {
        if (_path is not null && File.Exists(FullPath(_path)))
        {
            Ui.OpenExternal(FullPath(_path));
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && _canClose && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string Blocks(IReadOnlyList<BlameLine> lines)
    {
        var commits = lines.Select(line => line.Sha).Distinct().Count();
        return commits == 1 ? T("1 Commit", "1 commit") : F("{0} Commits", "{0} commits", commits);
    }

    /// <summary>A segment of the layout switch: quiet until chosen, then the raised surface (like a segmented control of macOS).</summary>
    private static Button LayoutToggle(string icon, string text) => PageLayout.Named(new Button
    {
        Content = new IconLabel { Icon = icon, Text = text, IconSize = 15, Spacing = 6 },
        Padding = new Thickness(10, 3),
        MinHeight = 28,
        FontSize = MatTokens.Type.FsSm,
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(0),
    }.Themed("MatButton.Ghost"), text);

    private static Button ModeToggle(string icon, string text) => PageLayout.Named(new Button
    {
        Content = new IconLabel { Icon = icon, Text = text, IconSize = 15, Spacing = 6 },
        Padding = new Thickness(10, 4),
        MinHeight = 30,
        FontSize = MatTokens.Type.FsSm,
    }, text);

    /// <summary>Shows a segment of the layout switch as chosen or not.</summary>
    private static void MarkSegment(Button button, bool chosen)
    {
        if (chosen)
        {
            button.Use(BackgroundProperty, "Mat.Surface").Use(ForegroundProperty, "Mat.Text");
            button.BorderThickness = new Thickness(1);
            button.Use(BorderBrushProperty, "Mat.Border");
        }
        else
        {
            button.ClearValue(BackgroundProperty);
            button.ClearValue(ForegroundProperty);
            button.ClearValue(BorderBrushProperty);
            button.BorderThickness = new Thickness(0);
        }
    }

    /// <summary>Shows Dateiverlauf / Blame as the active view (the accent's tint) or not.</summary>
    private static void MarkMode(Button button, bool active)
    {
        if (active)
        {
            button.Use(BackgroundProperty, "Mat.AccentSoft").Use(ForegroundProperty, "Mat.AccentText").Use(BorderBrushProperty, "Mat.Accent");
        }
        else
        {
            button.ClearValue(BackgroundProperty);
            button.ClearValue(ForegroundProperty);
            button.ClearValue(BorderBrushProperty);
        }
    }

    private static Button SmallIconButton(string icon, string text)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 16 } }.Themed("MatButton.Icon");
        ToolTip.SetTip(button, text);
        AutomationProperties.SetName(button, text);
        return button;
    }

    private static Control Divider() =>
        new Border { Width = 1, Height = 18, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center }.Use(Border.BackgroundProperty, "Mat.Border");
}

