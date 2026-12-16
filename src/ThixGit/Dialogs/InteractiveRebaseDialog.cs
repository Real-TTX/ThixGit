using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;
using ThixGit.Views;

namespace ThixGit.Dialogs;

/// <summary>Plan and start an interactive rebase onto baseSha (docs/UI.md, B3). True = started (also when it stopped at a conflict or an edit step).</summary>
public static class InteractiveRebaseDialog
{
    public static async Task<bool> ShowAsync(Window owner, string root, string baseSha)
    {
        var window = Create(root, baseSha);
        await window.LoadAsync();
        if (owner is { IsVisible: true })
        {
            await window.ShowDialog(owner);
        }
        else
        {
            var closed = new TaskCompletionSource();
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            await closed.Task;
        }

        return window.Started;
    }

    /// <summary>The window itself, not loaded nor shown (snapshots, tests).</summary>
    internal static InteractiveRebaseWindow Create(string root, string baseSha) => new(root, baseSha);
}

/// <summary>One commit of the plan as the dialog edits it.</summary>
internal sealed class RebaseRow(RebaseStep step)
{
    public string Sha { get; } = step.Sha;

    public string Subject { get; } = step.Subject;

    public RebaseAction Action { get; set; } = step.Action;

    /// <summary>The message of reword / squash (null until loaded).</summary>
    public string? Message { get; set; }

    /// <summary>Whether the person changed the message (a squash without its own message keeps git's combined one).</summary>
    public bool MessageEdited { get; set; }

    public string ShortSha => Sha.Length > 7 ? Sha[..7] : Sha;
}

/// <summary>
/// The interactive rebase: the commits from the base to HEAD as git's todo lists them – the oldest at the top (the hint says so) –, per row
/// an action (Übernehmen, Umformulieren, Anhalten, Zusammenfassen, Einschmelzen, Verwerfen) with its icon, ↑/↓ and dragging at the grip to
/// reorder, the message inline for reword and squash. "Starten" runs GitService.InteractiveRebaseAsync; errors show in the window, a
/// conflict closes it (the repository view's banner takes over).
/// </summary>
internal sealed class InteractiveRebaseWindow : MatWindow
{
    private static (RebaseAction Action, string Icon, string Text, string Git)[] ActionInfo =>
    [
        (RebaseAction.Pick, "check", T("Übernehmen", "Pick"), "pick"),
        (RebaseAction.Reword, "edit", T("Umformulieren", "Reword"), "reword"),
        (RebaseAction.Edit, "pause", T("Anhalten", "Edit"), "edit"),
        (RebaseAction.Squash, "merge-cells", T("Zusammenfassen", "Squash"), "squash"),
        (RebaseAction.Fixup, "layers", T("Einschmelzen", "Fixup"), "fixup"),
        (RebaseAction.Drop, "trash", T("Verwerfen", "Drop"), "drop"),
    ];

    private readonly string _root;
    private readonly string _baseSha;
    private readonly List<RebaseRow> _rows = [];
    private readonly StackPanel _rowsPanel = new() { Spacing = 8 };
    private readonly GitErrorBar _message = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly InfoBar _hint = new();
    private readonly TextBlock _subtitle = new() { FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _summary = new() { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _start = PageLayout.Primary("play", T("Starten", "Start"));
    private readonly Button _cancel = PageLayout.Button("x", T("Abbrechen", "Cancel"));
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Width = 120, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private int _dragIndex = -1;
    private bool _running;

    public InteractiveRebaseWindow(string root, string baseSha)
    {
        _root = root;
        _baseSha = baseSha;
        Title = T("Interaktives Rebase", "Interactive rebase");
        Width = 920;
        Height = 700;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Bg");

        _subtitle.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _summary.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _hint.Show(T("Wie in git: der älteste Commit steht oben, der neueste unten – git spielt die Liste von oben nach unten ab. Ziehe eine Zeile am Griff oder nimm ↑/↓, um die Reihenfolge zu ändern.", "As in git: the oldest commit is at the top, the newest at the bottom – git plays the list from top to bottom. Drag a row by its grip or use ↑/↓ to change the order."), InfoSeverity.Info);
        _start.Click += async (_, _) => await StartAsync();
        _cancel.IsCancel = true;
        _cancel.Click += (_, _) => Close();
        _rowsPanel.PointerMoved += (_, e) => DragTo(e.GetPosition(_rowsPanel).Y);
        _rowsPanel.PointerReleased += (_, e) =>
        {
            if (_dragIndex >= 0)
            {
                _dragIndex = -1;
                e.Pointer.Capture(null);
            }
        };
        _rowsPanel.PointerCaptureLost += (_, _) => _dragIndex = -1;

        var heading = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 0, 0, 16),
            Children = { new TextBlock { Text = T("Interaktives Rebase", "Interactive rebase"), FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold }, _subtitle },
        };
        var scroll = new ScrollViewer { Content = _rowsPanel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 4, 0) };
        _progress.Use(ProgressBar.ForegroundProperty, "Mat.Accent");
        var actions = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var bar = new ActionBar { Children = { _start, _cancel } };
        DockPanel.SetDock(bar, Dock.Left);
        actions.Children.Add(bar);
        actions.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _progress, _summary } });

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), Margin = new Thickness(28, 22, 28, 20) };
        grid.Children.Add(heading);
        Grid.SetRow(_hint, 1);
        grid.Children.Add(_hint);
        Grid.SetRow(_message, 2);
        grid.Children.Add(_message);
        Grid.SetRow(scroll, 3);
        grid.Children.Add(scroll);
        Grid.SetRow(actions, 4);
        grid.Children.Add(actions);
        Content = grid;
    }

    /// <summary>True once the rebase ran (finished, stopped at an edit step or at a conflict).</summary>
    public bool Started { get; private set; }

    /// <summary>The rows, oldest first.</summary>
    public IReadOnlyList<RebaseRow> Rows => _rows;

    /// <summary>The message shown (tests).</summary>
    internal string? MessageText => _message.Text;

    /// <summary>Reads the plan (GitService.RebasePlanAsync); errors show in the window.</summary>
    public async Task LoadAsync()
    {
        try
        {
            var plan = await GitService.RebasePlanAsync(_root, _baseSha);
            _rows.Clear();
            _rows.AddRange(plan.Select(step => new RebaseRow(step)));
            var status = await GitService.StatusAsync(_root);
            var baseCommit = await GitService.CommitDetailsAsync(_root, _baseSha);
            var count = _rows.Count == 1 ? T("1 Commit", "1 commit") : F("{0} Commits", "{0} commits", _rows.Count);
            var branch = status.Branch is { } name ? F(" von {0}", " of {0}", name) : "";
            _subtitle.Text = F("{0}{1} auf „{2}“ ({3})", "{0}{1} onto “{2}” ({3})", count, branch, baseCommit.Commit.Subject, baseCommit.Commit.ShortSha);
            Rebuild();
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _message.Show(exception);
            _start.IsEnabled = false;
        }
    }

    /// <summary>Sets the action of a row (a reword or squash loads the message to edit).</summary>
    public async Task SetActionAsync(int index, RebaseAction action)
    {
        if (index < 0 || index >= _rows.Count)
        {
            return;
        }

        var row = _rows[index];
        row.Action = action;
        if (action is RebaseAction.Reword or RebaseAction.Squash && !row.MessageEdited)
        {
            row.Message = await MessageForAsync(index);
        }

        Rebuild();
    }

    /// <summary>The message of a reword / squash row, as typed by the person.</summary>
    public void SetMessage(int index, string message)
    {
        if (index >= 0 && index < _rows.Count)
        {
            _rows[index].Message = message;
            _rows[index].MessageEdited = true;
            Rebuild();
        }
    }

    /// <summary>Moves a row (↑/↓, dragging).</summary>
    public void Move(int from, int to)
    {
        if (from < 0 || from >= _rows.Count || to < 0 || to >= _rows.Count || from == to)
        {
            return;
        }

        var row = _rows[from];
        _rows.RemoveAt(from);
        _rows.Insert(to, row);
        Rebuild();
    }

    /// <summary>The steps for GitService.InteractiveRebaseAsync: the order of the rows, their actions, the messages of reword (and of squash when edited).</summary>
    public IReadOnlyList<RebaseStep> BuildSteps() => _rows.Select(row => new RebaseStep(row.Action, row.Sha, row.Subject, row.Action switch
    {
        RebaseAction.Reword => string.IsNullOrWhiteSpace(row.Message) ? null : row.Message.Trim(),
        RebaseAction.Squash when row.MessageEdited && !string.IsNullOrWhiteSpace(row.Message) => row.Message.Trim(),
        _ => null,
    })).ToList();

    /// <summary>Runs the rebase; closes the window when it ran (also at a conflict), else shows why not.</summary>
    public async Task StartAsync()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        _start.IsEnabled = false;
        _progress.IsVisible = true;
        _summary.Text = T("Rebase läuft …", "Rebase in progress …");
        _message.Hide();
        try
        {
            var result = await GitService.InteractiveRebaseAsync(_root, _baseSha, BuildSteps());
            if (result.Success || result.HasConflicts)
            {
                Started = true;
                Close();
                return;
            }

            _message.Show(T("Das Rebase ist stehen geblieben. Die Ansicht des Repositorys zeigt, wie es weitergeht.", "The rebase has stopped. The repository view shows how to go on."), InfoSeverity.Warning, result.Output);
            Started = true;
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _message.Show(exception);
        }
        finally
        {
            _running = false;
            _start.IsEnabled = true;
            _progress.IsVisible = false;
            UpdateSummary();
        }
    }

    private async Task<string> MessageForAsync(int index)
    {
        try
        {
            var own = await FullMessageAsync(_rows[index].Sha);
            if (_rows[index].Action != RebaseAction.Squash)
            {
                return own;
            }

            // the combined message: the commit it joins (the nearest kept one above) and every squash in between
            var parts = new List<string>();
            var target = index - 1;
            while (target >= 0 && _rows[target].Action is RebaseAction.Squash or RebaseAction.Fixup or RebaseAction.Drop)
            {
                target--;
            }

            for (var row = Math.Max(0, target); row < index; row++)
            {
                if (_rows[row].Action is not (RebaseAction.Drop or RebaseAction.Fixup))
                {
                    parts.Add(_rows[row].Message is { Length: > 0 } message && row != target ? message : await FullMessageAsync(_rows[row].Sha));
                }
            }

            parts.Add(own);
            return string.Join("\n\n", parts);
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _message.Show(exception);
            return _rows[index].Subject;
        }
    }

    private async Task<string> FullMessageAsync(string sha)
    {
        var commit = (await GitService.CommitDetailsAsync(_root, sha)).Commit;
        return commit.Body.Trim().Length > 0 ? $"{commit.Subject}\n\n{commit.Body.Trim()}" : commit.Subject;
    }

    private void Rebuild()
    {
        _rowsPanel.Children.Clear();
        for (var index = 0; index < _rows.Count; index++)
        {
            _rowsPanel.Children.Add(BuildRow(index));
        }

        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_running)
        {
            return;
        }

        var kept = _rows.Count(row => row.Action is not (RebaseAction.Drop or RebaseAction.Squash or RebaseAction.Fixup));
        var dropped = _rows.Count(row => row.Action == RebaseAction.Drop);
        var joined = _rows.Count(row => row.Action is RebaseAction.Squash or RebaseAction.Fixup);
        var parts = new List<string> { kept == 1 ? T("1 Commit bleibt", "1 commit stays") : F("{0} Commits bleiben", "{0} commits stay", kept) };
        if (joined > 0)
        {
            parts.Add(F("{0} zusammengefasst", "{0} squashed", joined));
        }

        if (dropped > 0)
        {
            parts.Add(F("{0} verworfen", "{0} dropped", dropped));
        }

        _summary.Text = string.Join(" · ", parts);
        _start.IsEnabled = _rows.Count > 0;
    }

    private Border BuildRow(int index)
    {
        var row = _rows[index];
        var joins = row.Action is RebaseAction.Squash or RebaseAction.Fixup;
        var dropped = row.Action == RebaseAction.Drop;

        // the grip: the panel of the rows takes the pointer while dragging (the rows are made again on every move)
        var grip = new Border { Width = 28, Cursor = new Cursor(StandardCursorType.SizeNorthSouth), VerticalAlignment = VerticalAlignment.Stretch }.Use(Border.BackgroundProperty, "Mat.Surface");
        grip.Child = new MatIcon { Icon = "menu", Size = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint");
        ToolTip.SetTip(grip, T("Ziehen zum Umsortieren", "Drag to reorder"));
        grip.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
            {
                _dragIndex = _rows.IndexOf(row);
                e.Pointer.Capture(_rowsPanel);
                e.Handled = true;
            }
        };

        var combo = new ComboBox { Width = 236, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Left };
        foreach (var info in ActionInfo)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            label.Children.Add(new IconLabel { Icon = info.Icon, Text = info.Text, IconSize = 15 });
            label.Children.Add(new TextBlock { Text = info.Git, FontSize = MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.TextFaint"));
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = info.Action });
        }

        combo.SelectedIndex = Array.FindIndex(ActionInfo, info => info.Action == row.Action);
        AutomationProperties.SetName(combo, F("Aktion für {0}", "Action for {0}", row.ShortSha));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: RebaseAction action } && action != row.Action)
            {
                // after the drop-down closed: the rows are made again
                Ui.Post(() => _ = SetActionAsync(_rows.IndexOf(row), action));
            }
        };

        var sha = new TextBlock { Text = row.ShortSha, FontFamily = MatTheme.MonoFont(), FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 12, 0) }
            .Use(TextBlock.ForegroundProperty, dropped ? "Mat.TextFaint" : "Mat.AccentText");
        var subject = new TextBlock
        {
            Text = row.Subject,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextDecorations = dropped ? TextDecorations.Strikethrough : null,
        }.Use(TextBlock.ForegroundProperty, dropped ? "Mat.TextFaint" : "Mat.Text");
        var subjectPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { subject } };
        if (joins)
        {
            subjectPanel.Children.Add(new TextBlock { Text = row.Action == RebaseAction.Squash ? T("↳ mit dem Commit darüber zusammengefasst", "↳ squashed into the commit above") : T("↳ in den Commit darüber eingeschmolzen, seine Nachricht entfällt", "↳ folded into the commit above, its message is dropped"), FontSize = MatTokens.Type.FsXs }
                .Use(TextBlock.ForegroundProperty, "Mat.TextMuted"));
        }

        var up = MoveButton("arrow-up", T("Nach oben", "Move up"), index > 0, () => Move(_rows.IndexOf(row), _rows.IndexOf(row) - 1));
        var down = MoveButton("arrow-down", T("Nach unten", "Move down"), index < _rows.Count - 1, () => Move(_rows.IndexOf(row), _rows.IndexOf(row) + 1));

        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto") };
        line.Children.Add(grip);
        Grid.SetColumn(combo, 1);
        line.Children.Add(combo);
        Grid.SetColumn(sha, 2);
        line.Children.Add(sha);
        Grid.SetColumn(subjectPanel, 3);
        line.Children.Add(subjectPanel);
        Grid.SetColumn(up, 4);
        line.Children.Add(up);
        Grid.SetColumn(down, 5);
        line.Children.Add(down);

        var content = new StackPanel { Children = { line } };
        if (row.Action is RebaseAction.Reword or RebaseAction.Squash)
        {
            var box = new TextBox
            {
                Text = row.Message ?? row.Subject,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 64,
                MaxHeight = 160,
                Margin = new Thickness(28 + 236 + 14, 10, 8, 2),
                Watermark = T("Commit-Nachricht", "Commit message"),
            };
            AutomationProperties.SetName(box, F("Nachricht für {0}", "Message for {0}", row.ShortSha));
            box.TextChanged += (_, _) =>
            {
                if (box.Text != row.Message)
                {
                    row.Message = box.Text;
                    row.MessageEdited = true;
                }
            };
            content.Children.Add(box);
        }

        var card = new Border { Child = content, Padding = new Thickness(6, 8, 8, 8), Margin = new Thickness(joins ? 28 : 0, 0, 0, 0) }.Themed("MatCard");
        if (dropped)
        {
            card.Opacity = 0.75;
        }

        return card;
    }

    /// <summary>Dragging at a grip: the row follows the pointer into the place of the row under it.</summary>
    private void DragTo(double y)
    {
        if (_dragIndex < 0)
        {
            return;
        }

        for (var index = 0; index < _rowsPanel.Children.Count; index++)
        {
            var bounds = _rowsPanel.Children[index].Bounds;
            if (y >= bounds.Top && y < bounds.Bottom && index != _dragIndex)
            {
                var from = _dragIndex;
                _dragIndex = index;
                Move(from, index);
                return;
            }
        }
    }

    private static Button MoveButton(string icon, string text, bool enabled, Action move)
    {
        var button = new Button { Content = new MatIcon { Icon = icon, Size = 16 }, IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center }.Themed("MatButton.Icon");
        ToolTip.SetTip(button, text);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => move();
        return button;
    }
}
