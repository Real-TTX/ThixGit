using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;
using ThixGit.Views;

namespace ThixGit.Dialogs;

/// <summary>Resolve the conflicts of one file (docs/UI.md, B3). True = resolved and staged.</summary>
public static class ConflictEditorDialog
{
    /// <summary>Shows the conflict editor for <paramref name="path"/> (repo-relative) and waits until it closes; true when the file was resolved.</summary>
    public static async Task<bool> ShowAsync(Window owner, string root, string path)
    {
        var window = Create(root, path);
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

        return window.Resolved;
    }

    /// <summary>The window itself, not loaded nor shown (snapshots, tests).</summary>
    internal static ConflictEditorWindow Create(string root, string path) => new(root, path);
}

/// <summary>
/// The conflict editor: every conflict region of the file as a card with Ours | Basis (diff3) | Theirs side by side and the choices Ours,
/// Theirs, Beide (Ours zuerst), Beide (Theirs zuerst), Basis; the result below in an editable monospace field that follows the choices;
/// "Nächster Konflikt", "Alle Ours", "Alle Theirs"; "Speichern &amp; als gelöst markieren" (ConflictService.SaveResolvedAsync) only when no
/// conflict markers remain – all regions chosen, or the result edited by hand. Binary files and delete/modify conflicts offer only Ours or
/// Theirs (GitService.ResolveWithAsync).
/// </summary>
internal sealed class ConflictEditorWindow : MatWindow
{
    private readonly string _root;
    private readonly string _path;
    private readonly GitErrorBar _message = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly StackPanel _regionsPanel = new() { Spacing = 14 };
    private readonly ScrollViewer _regionsScroll;
    private readonly TextBox _result = new()
    {
        AcceptsReturn = true,
        AcceptsTab = true,
        TextWrapping = TextWrapping.NoWrap,
        FontSize = 12.5,
        VerticalContentAlignment = VerticalAlignment.Top,
    };
    private readonly TextBlock _progress = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm };
    private readonly TextBlock _resultHint = new() { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _save = PageLayout.Primary("check", T("Speichern & als gelöst markieren", "Save & mark as resolved"));
    private readonly Button _cancel = PageLayout.Button("x", T("Abbrechen", "Cancel"));
    private readonly Button _next = PageLayout.Button("chevron-down", T("Nächster Konflikt", "Next conflict"));
    private readonly Button _allOurs = PageLayout.Button("check-square", T("Alle Ours", "All Ours"));
    private readonly Button _allTheirs = PageLayout.Button("check-square", T("Alle Theirs", "All Theirs"));
    private readonly List<RegionCard> _cards = [];
    private readonly Grid _layout;
    private ConflictFile? _file;
    private ConflictChoice[] _choices = [];
    private string _composed = "";
    private string _initial = "";
    private int _current = -1;
    private bool _discardConfirmed;
    private bool _asking;

    public ConflictEditorWindow(string root, string path)
    {
        _root = root;
        _path = path.Replace('\\', '/');
        ConfirmDiscard = () => ConfirmDialog.AskAsync(this, T("Änderungen verwerfen?", "Discard changes?"),
            F("Deine Auswahl und die Änderungen im Ergebnis für „{0}“ gehen verloren.", "Your choices and the changes in the result for “{0}” will be lost.", System.IO.Path.GetFileName(_path)), T("Verwerfen", "Discard"), isDestructive: true);
        Title = F("Konflikt lösen – {0}", "Resolve conflict – {0}", System.IO.Path.GetFileName(_path));
        Width = 1120;
        Height = 820;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Bg");

        _result.FontFamily = MatTheme.MonoFont();
        _result.TextChanged += (_, _) => OnResultChanged();
        AutomationProperties.SetName(_result, T("Ergebnis", "Result"));
        _progress.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _resultHint.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        _save.IsDefault = false;
        _save.IsEnabled = false;
        _save.Click += async (_, _) => await SaveAsync();
        _cancel.IsCancel = true;
        _cancel.Click += async (_, _) => await CancelAsync();
        _next.Click += (_, _) => NextConflict();
        _allOurs.Click += (_, _) => ChooseAll(ConflictChoice.Ours);
        _allTheirs.Click += (_, _) => ChooseAll(ConflictChoice.Theirs);

        var title = new TextBlock { Text = T("Konflikt lösen", "Resolve conflict"), FontSize = MatTokens.Type.FsXl, FontWeight = FontWeight.SemiBold };
        var pathText = new TextBlock { Text = _path, FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.LeadingCharacterEllipsis }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        var heading = new StackPanel { Spacing = 2, Children = { title, pathText } };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _progress, _next, _allOurs, _allTheirs } };
        _progress.Margin = new Thickness(0, 0, 8, 0);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(tools, Dock.Right);
        top.Children.Add(tools);
        top.Children.Add(heading);

        _regionsScroll = new ScrollViewer { Content = _regionsPanel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 4, 0) };

        var resultLabel = new TextBlock { Text = T("Ergebnis", "Result"), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        var resultHead = new DockPanel { Margin = new Thickness(0, 12, 0, 8) };
        DockPanel.SetDock(resultLabel, Dock.Left);
        resultHead.Children.Add(resultLabel);
        resultHead.Children.Add(_resultHint);

        var actions = new ActionBar { Children = { _save, _cancel }, Margin = new Thickness(0, 16, 0, 0) };

        _layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto,200,Auto"), Margin = new Thickness(28, 22, 28, 20) };
        _layout.Children.Add(top);
        Grid.SetRow(_message, 1);
        _layout.Children.Add(_message);
        Grid.SetRow(_regionsScroll, 2);
        _layout.Children.Add(_regionsScroll);
        var splitter = new GridSplitter { Height = 6, ResizeDirection = GridResizeDirection.Rows, Background = null, Margin = new Thickness(0, 4, 0, 0) };
        Grid.SetRow(splitter, 3);
        _layout.Children.Add(splitter);
        Grid.SetRow(resultHead, 4);
        _layout.Children.Add(resultHead);
        Grid.SetRow(_result, 5);
        _layout.Children.Add(_result);
        Grid.SetRow(actions, 6);
        _layout.Children.Add(actions);
        Content = _layout;
    }

    /// <summary>True once the file was saved and marked resolved (or resolved with one side).</summary>
    public bool Resolved { get; private set; }

    /// <summary>A binary file or a delete/modify conflict: only Ours or Theirs.</summary>
    public bool IsSideOnly { get; private set; }

    /// <summary>The conflict regions of the file.</summary>
    public IReadOnlyList<ConflictRegion> Regions => _file?.Regions ?? [];

    /// <summary>The choice per region.</summary>
    public IReadOnlyList<ConflictChoice> Choices => _choices;

    /// <summary>Whether the result was edited by hand since the last choice.</summary>
    public bool IsEditedByHand { get; private set; }

    /// <summary>The text in the result field.</summary>
    public string ResultText
    {
        get => _result.Text ?? "";
        set => _result.Text = value;
    }

    /// <summary>Whether "Speichern &amp; als gelöst markieren" can be clicked.</summary>
    public bool CanSave => _save.IsEnabled;

    /// <summary>The region "Nächster Konflikt" went to last (-1 none).</summary>
    public int CurrentRegion => _current;

    /// <summary>The message shown (tests).</summary>
    internal string? MessageText => _message.Text;

    /// <summary>A choice was made or the result was edited: closing without saving asks first.</summary>
    public bool HasUnsavedWork => !Resolved && _file is not null
        && (_choices.Any(choice => choice != ConflictChoice.Unresolved) || ResultText.Replace("\r\n", "\n", StringComparison.Ordinal) != _initial);

    /// <summary>Asks before the choices and edits are thrown away (tests answer instead of the dialog).</summary>
    internal Func<Task<bool>> ConfirmDiscard { get; set; }

    /// <summary>
    /// Abbrechen / Esc: closes – after asking when there is unsaved work (the window's X asks too). True when the window closes.
    /// </summary>
    public async Task<bool> CancelAsync()
    {
        if (HasUnsavedWork && !_discardConfirmed)
        {
            if (_asking)
            {
                return false;
            }

            _asking = true;
            try
            {
                if (!await ConfirmDiscard())
                {
                    return false;
                }
            }
            finally
            {
                _asking = false;
            }

            _discardConfirmed = true;
        }

        Close();
        return true;
    }

    /// <inheritdoc />
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // the person closes the window (X, Alt+F4) with unsaved work: ask first; a close of the app or the owner, or one in code, does not ask
        if (e.Cancel || e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing || _discardConfirmed || !HasUnsavedWork)
        {
            return;
        }

        e.Cancel = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = CancelAsync());
    }

    /// <summary>Reads the file and its conflict (errors show in the window).</summary>
    public async Task LoadAsync()
    {
        try
        {
            var status = await GitService.StatusAsync(_root);
            var change = status.Conflicted.FirstOrDefault(item => item.Path == _path);
            if (change is null)
            {
                ShowNotConflicted();
                return;
            }

            var bothSides = change.Conflict is ConflictKind.BothModified or ConflictKind.BothAdded;
            if (!bothSides)
            {
                ShowSideOnly(change.Conflict);
                return;
            }

            var file = await ConflictService.LoadAsync(_root, _path);
            if (file.Blocks.Any(block => Lines(block).Any(line => line.Contains('\0'))))
            {
                ShowSideOnly(ConflictKind.BothModified, binary: true);
                return;
            }

            _file = file;
            _choices = new ConflictChoice[file.Regions.Count];
            BuildCards();
            Compose();
            _initial = _composed;
            NextConflict();
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _message.Show(exception);
        }
    }

    /// <summary>Takes a choice for a region; the result follows (hand edits are replaced – the hint says so).</summary>
    public void Choose(int region, ConflictChoice choice)
    {
        if (region < 0 || region >= _choices.Length)
        {
            return;
        }

        _choices[region] = choice;
        Compose();
    }

    public void ChooseAll(ConflictChoice choice)
    {
        for (var region = 0; region < _choices.Length; region++)
        {
            _choices[region] = choice;
        }

        Compose();
    }

    /// <summary>Goes to the next region without a choice (after the current one, wrapping around); returns its index or -1.</summary>
    public int NextConflict()
    {
        if (_choices.Length == 0)
        {
            return -1;
        }

        for (var step = 1; step <= _choices.Length; step++)
        {
            var region = (_current + step + _choices.Length) % _choices.Length;
            if (_choices[region] == ConflictChoice.Unresolved)
            {
                SetCurrent(region);
                return region;
            }
        }

        return -1;
    }

    /// <summary>Writes the result and marks the file resolved; closes the window when it worked.</summary>
    public async Task SaveAsync()
    {
        if (_file is null || !CanSave)
        {
            return;
        }

        var text = ResultText.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (_file.LineEnding != "\n")
        {
            text = text.Replace("\n", _file.LineEnding, StringComparison.Ordinal);
        }

        _save.IsEnabled = false;
        try
        {
            await ConflictService.SaveResolvedAsync(_root, _path, text);
            Resolved = true;
            Close();
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _message.Show(exception);
            UpdateState();
        }
    }

    /// <summary>Keeps one side of a binary or delete/modify conflict; closes the window when it worked.</summary>
    public async Task ResolveWithAsync(ConflictSide side)
    {
        try
        {
            await GitService.ResolveWithAsync(_root, _path, side);
            Resolved = true;
            Close();
        }
        catch (Exception exception) when (exception is GitException or BusinessException or IOException)
        {
            _message.Show(exception);
        }
    }

    private void Compose()
    {
        if (_file is null)
        {
            return;
        }

        var wasEdited = IsEditedByHand;
        _composed = ConflictService.Compose(_file, _choices).Replace("\r\n", "\n", StringComparison.Ordinal);
        _result.Text = _composed;
        IsEditedByHand = false;
        if (wasEdited)
        {
            _message.Show(T("Deine Änderungen im Ergebnis wurden durch die Auswahl ersetzt.", "Your changes in the result were replaced by the choice."), InfoSeverity.Info);
        }

        UpdateState();
    }

    /// <summary>The text box tells changes late (also those of Compose): edited by hand is what differs from the composed text.</summary>
    private void OnResultChanged()
    {
        var edited = _file is not null && ResultText.Replace("\r\n", "\n", StringComparison.Ordinal) != _composed;
        if (edited == IsEditedByHand && !edited)
        {
            return;
        }

        IsEditedByHand = edited;
        UpdateState();
    }

    private void UpdateState()
    {
        var open = _choices.Count(choice => choice == ConflictChoice.Unresolved);
        var total = _choices.Length;
        _progress.Text = total == 0 ? "" : open == 0 ? (total == 1 ? T("Der Konflikt ist gelöst", "The conflict is resolved") : F("Alle {0} Konflikte gelöst", "All {0} conflicts resolved", total)) : F("{0} von {1} gelöst", "{0} of {1} resolved", total - open, total);
        var markers = ConflictService.HasConflictMarkers(ResultText);
        _save.IsEnabled = _file is not null && !markers;
        _next.IsEnabled = open > 0;
        _resultHint.Text = IsEditedByHand
            ? markers ? T("Von Hand bearbeitet – entferne noch die Konfliktmarker.", "Edited by hand – remove the conflict markers too.") : T("Von Hand bearbeitet – so wird gespeichert.", "Edited by hand – this is what will be saved.")
            : open > 0
                ? open == 1 ? T("Noch 1 Konflikt offen: wähle oben eine Seite oder bearbeite das Ergebnis.", "1 conflict left: choose a side above or edit the result.") : F("Noch {0} Konflikte offen: wähle oben je eine Seite oder bearbeite das Ergebnis.", "{0} conflicts left: choose a side for each above or edit the result.", open)
                : T("Alles gewählt – du kannst das Ergebnis noch bearbeiten.", "All chosen – you can still edit the result.");
        for (var index = 0; index < _cards.Count; index++)
        {
            _cards[index].Update(_choices[index], index == _current);
        }
    }

    private void SetCurrent(int region)
    {
        _current = region;
        UpdateState();
        if (region >= 0 && region < _cards.Count)
        {
            _cards[region].Card.BringIntoView();
        }
    }

    private void BuildCards()
    {
        _cards.Clear();
        _regionsPanel.Children.Clear();
        var line = 1;
        var number = 0;
        foreach (var block in _file!.Blocks)
        {
            if (block is CommonBlock common)
            {
                line += common.Lines.Count;
                continue;
            }

            var region = (ConflictRegion)block;
            var index = number++;
            var card = new RegionCard(index, region, line, choice => Choose(index, choice), () => SetCurrent(index));
            _cards.Add(card);
            _regionsPanel.Children.Add(card.Card);
            line += region.Ours.Count;
        }
    }

    private void ShowNotConflicted()
    {
        _message.Show(F("„{0}“ hat keinen Konflikt (mehr).", "“{0}” has no conflict (any more).", _path), InfoSeverity.Info);
        _regionsScroll.IsVisible = false;
        _result.IsVisible = false;
        _allOurs.IsVisible = _allTheirs.IsVisible = _next.IsVisible = false;
        _save.IsVisible = false;
    }

    private void ShowSideOnly(ConflictKind kind, bool binary = false)
    {
        IsSideOnly = true;
        var name = System.IO.Path.GetFileName(_path);
        var text = binary
            ? F("„{0}“ ist eine Binärdatei. Wähle, welche Fassung bleibt.", "“{0}” is a binary file. Choose which version stays.", name)
            : kind switch
            {
                ConflictKind.DeletedByThem => F("„{0}“ wurde auf deiner Seite (Ours) geändert und auf der anderen Seite (Theirs) gelöscht.", "“{0}” was changed on your side (Ours) and deleted on the other side (Theirs).", name),
                ConflictKind.DeletedByUs => F("„{0}“ wurde auf deiner Seite (Ours) gelöscht und auf der anderen Seite (Theirs) geändert.", "“{0}” was deleted on your side (Ours) and changed on the other side (Theirs).", name),
                ConflictKind.AddedByUs => F("„{0}“ gibt es nur auf deiner Seite (Ours).", "“{0}” exists only on your side (Ours).", name),
                ConflictKind.AddedByThem => F("„{0}“ gibt es nur auf der anderen Seite (Theirs).", "“{0}” exists only on the other side (Theirs).", name),
                ConflictKind.BothDeleted => F("„{0}“ wurde auf beiden Seiten gelöscht.", "“{0}” was deleted on both sides.", name),
                _ => F("„{0}“ lässt sich nicht zeilenweise zusammenführen. Wähle, welche Fassung bleibt.", "“{0}” cannot be merged line by line. Choose which version stays.", name),
            };
        var keepsOurs = kind is ConflictKind.DeletedByUs or ConflictKind.AddedByThem or ConflictKind.BothDeleted ? T("Löschen (Ours)", "Delete (Ours)") : T("Ours behalten", "Keep Ours");
        var keepsTheirs = kind is ConflictKind.DeletedByThem or ConflictKind.AddedByUs or ConflictKind.BothDeleted ? T("Löschen (Theirs)", "Delete (Theirs)") : T("Theirs behalten", "Keep Theirs");
        var ours = PageLayout.Primary("check", keepsOurs);
        var theirs = PageLayout.Button("check", keepsTheirs);
        ours.Click += async (_, _) => await ResolveWithAsync(ConflictSide.Ours);
        theirs.Click += async (_, _) => await ResolveWithAsync(ConflictSide.Theirs);

        var icon = new MatIcon { Icon = binary ? "file" : "alert", Size = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 14, 0) }.Use(MatIcon.ForegroundProperty, "Mat.WarningText");
        var body = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        body.Children.Add(icon);
        body.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = binary ? T("Binärdatei mit Konflikt", "Binary file with a conflict") : T("Geändert und gelöscht", "Changed and deleted"), FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsLg },
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted"),
            },
        });
        var card = new Border { Child = body, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left }.Themed("MatCard");
        _regionsPanel.Children.Clear();
        _regionsPanel.Children.Add(card);
        if (_cancel.Parent is Panel old)
        {
            old.Children.Remove(_cancel);
        }

        _regionsPanel.Children.Add(new ActionBar { Children = { ours, theirs, _cancel } });
        _result.IsVisible = false;
        _allOurs.IsVisible = _allTheirs.IsVisible = _next.IsVisible = false;
        _save.IsVisible = false;
        _progress.Text = "";
        foreach (var child in _layout.Children.OfType<DockPanel>().Where(panel => panel.Children.Contains(_resultHint)))
        {
            child.IsVisible = false;
        }

        Height = 420;
    }

    private static IEnumerable<string> Lines(ConflictBlock block) => block switch
    {
        CommonBlock common => common.Lines,
        ConflictRegion region => region.Ours.Concat(region.Theirs).Concat(region.Base ?? []),
        _ => [],
    };

    /// <summary>The card of one region: the sides with their labels, the choices, the state.</summary>
    private sealed class RegionCard
    {
        private readonly ConflictRegion _region;
        private readonly Dictionary<ConflictChoice, Button> _buttons = [];
        private readonly Border _state = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _stateText = new() { FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold };
        private readonly Border _oursBox;
        private readonly Border? _baseBox;
        private readonly Border _theirsBox;

        public RegionCard(int index, ConflictRegion region, int line, Action<ConflictChoice> choose, Action focus)
        {
            _region = region;
            var title = new TextBlock { Text = F("Konflikt {0}", "Conflict {0}", index + 1), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var where = new TextBlock { Text = F("ab Zeile {0}", "from line {0}", line), FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) }
                .Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
            _state.Child = _stateText;
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(_state, Dock.Right);
            head.Children.Add(_state);
            head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { title, where } });

            var sides = new Grid { ColumnDefinitions = new ColumnDefinitions(region.Base is null ? "*,12,*" : "*,12,*,12,*") };
            var indent = CommonIndent(region);
            _oursBox = Side(sides, 0, "Ours", region.OursLabel, region.Ours, indent);
            if (region.Base is { } baseLines)
            {
                _baseBox = Side(sides, 2, T("Basis", "Base"), region.BaseLabel, baseLines, indent);
                _theirsBox = Side(sides, 4, "Theirs", region.TheirsLabel, region.Theirs, indent);
            }
            else
            {
                _theirsBox = Side(sides, 2, "Theirs", region.TheirsLabel, region.Theirs, indent);
            }

            var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            var choices = new List<(ConflictChoice, string)>
            {
                (ConflictChoice.Ours, "Ours"), (ConflictChoice.Theirs, "Theirs"),
                (ConflictChoice.OursThenTheirs, T("Beide (Ours zuerst)", "Both (Ours first)")), (ConflictChoice.TheirsThenOurs, T("Beide (Theirs zuerst)", "Both (Theirs first)")),
            };
            if (region.Base is not null)
            {
                choices.Add((ConflictChoice.Base, T("Basis", "Base")));
            }

            foreach (var (choice, text) in choices)
            {
                var button = PageLayout.Named(new Button { Content = text, Margin = new Thickness(0, 0, 8, 6), MinHeight = 30, Padding = new Thickness(12, 4) }, F("{0} – Konflikt {1}", "{0} – conflict {1}", text, index + 1));
                button.Click += (_, _) =>
                {
                    focus();
                    choose(choice);
                };
                _buttons[choice] = button;
                buttons.Children.Add(button);
            }

            Card = new Border { Child = new StackPanel { Children = { head, sides, buttons } }, Padding = new Thickness(18, 16, 18, 12) }.Themed("MatCard");
            Card.PointerPressed += (_, _) => focus();
        }

        public Border Card { get; }

        public void Update(ConflictChoice choice, bool isCurrent)
        {
            foreach (var (option, button) in _buttons)
            {
                button.Theme = option == choice ? Ui.Theme("MatButton.Primary") : null;
            }

            var resolved = choice != ConflictChoice.Unresolved;
            _state.Use(Border.BackgroundProperty, resolved ? "Mat.SuccessBg" : "Mat.WarningBg");
            _stateText.Use(TextBlock.ForegroundProperty, resolved ? "Mat.SuccessText" : "Mat.WarningText");
            _stateText.Text = choice switch
            {
                ConflictChoice.Ours => T("Gelöst · Ours", "Resolved · Ours"),
                ConflictChoice.Theirs => T("Gelöst · Theirs", "Resolved · Theirs"),
                ConflictChoice.OursThenTheirs => T("Gelöst · Beide", "Resolved · Both"),
                ConflictChoice.TheirsThenOurs => T("Gelöst · Beide", "Resolved · Both"),
                ConflictChoice.Base => T("Gelöst · Basis", "Resolved · Base"),
                _ => T("Offen", "Open"),
            };
            Card.Use(Border.BorderBrushProperty, isCurrent ? "Mat.Accent" : "Mat.Border");
            Card.BorderThickness = new Thickness(isCurrent ? 1.5 : 1);
            Mark(_oursBox, choice is ConflictChoice.Ours or ConflictChoice.OursThenTheirs or ConflictChoice.TheirsThenOurs);
            Mark(_theirsBox, choice is ConflictChoice.Theirs or ConflictChoice.OursThenTheirs or ConflictChoice.TheirsThenOurs);
            if (_baseBox is not null)
            {
                Mark(_baseBox, choice == ConflictChoice.Base);
            }
        }

        private static void Mark(Border box, bool chosen)
        {
            box.Use(Border.BorderBrushProperty, chosen ? "Mat.Accent" : "Mat.Border");
            box.Use(Border.BackgroundProperty, chosen ? "Mat.AccentSoft" : "Mat.Surface2");
        }

        /// <summary>The indentation all lines of the region share (the cards show the lines without it: more of the code fits).</summary>
        public static int CommonIndent(ConflictRegion region)
        {
            var lines = region.Ours.Concat(region.Theirs).Concat(region.Base ?? []).Where(line => line.Trim().Length > 0).ToList();
            return lines.Count == 0 ? 0 : lines.Min(line => line.Length - line.TrimStart(' ', '\t').Length);
        }

        private static Border Side(Grid grid, int column, string name, string label, IReadOnlyList<string> lines, int indent)
        {
            lines = [.. lines.Select(line => line.Length >= indent ? line[indent..] : line.TrimStart())];
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(2, 0, 0, 6) };
            heading.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, FontSize = MatTokens.Type.FsSm });
            if (label.Length > 0)
            {
                heading.Children.Add(new TextBlock { Text = label, FontSize = MatTokens.Type.FsSm, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 }
                    .Use(TextBlock.ForegroundProperty, "Mat.TextMuted"));
            }

            var code = new SelectableTextBlock
            {
                Text = lines.Count == 0 ? T("(leer)", "(empty)") : string.Join("\n", lines),
                FontFamily = MatTheme.MonoFont(),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                FontStyle = lines.Count == 0 ? FontStyle.Italic : FontStyle.Normal,
            }.Use(SelectableTextBlock.ForegroundProperty, lines.Count == 0 ? "Mat.TextFaint" : "Mat.Text");
            var box = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8),
                Child = code,
            };
            Mark(box, chosen: false);
            var panel = new DockPanel();
            DockPanel.SetDock(heading, Dock.Top);
            panel.Children.Add(heading);
            panel.Children.Add(box);
            Grid.SetColumn(panel, column);
            grid.Children.Add(panel);
            return box;
        }
    }
}
