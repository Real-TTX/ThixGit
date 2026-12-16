using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MatDesktop;
using ThixGit.Core.Git;

namespace ThixGit.Views;

/// <summary>What a <see cref="ChangeList"/> lists – and so which buttons its rows offer.</summary>
public enum ChangeListKind
{
    /// <summary>The files of a commit (or a comparison): read only.</summary>
    Commit,

    /// <summary>Changes in the working tree: stage, discard.</summary>
    Unstaged,

    /// <summary>Changes in the index: unstage.</summary>
    Staged,

    /// <summary>Conflicted files: resolve in the editor, ours, theirs, mark as resolved.</summary>
    Conflicted,
}

/// <summary>
/// The files of a commit or of one area of the working tree: a badge of the kind (A/M/D/R), the name and its folder, +/− counts, and – on
/// hover – the buttons of the area (stage, unstage, discard; for a conflict: resolve, ours, theirs, resolved). Flat or as a tree (grouped by
/// folder). Virtualized (a ListBox), one instance per list; a click on a file raises <see cref="FileActivated"/> (the view shows its diff).
/// </summary>
public sealed class ChangeList : UserControl
{
    private const string HoverActions = "row-actions";
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single };
    private IReadOnlyList<FileChange> _files = [];
    private bool _isTree;

    public ChangeList(ChangeListKind kind)
    {
        Kind = kind;
        _list.Themed("MatList");
        _list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.PaddingProperty, new Thickness(0)),
                new Setter(ListBoxItem.MinHeightProperty, 0d),
                new Setter(ListBoxItem.CornerRadiusProperty, new CornerRadius(MatTokens.Size.RadiusSm)),
            },
        });
        // the buttons of a row show while the pointer is over it or it is selected (a calm list otherwise)
        _list.Styles.Add(new Style(selector => selector.OfType<StackPanel>().Class(HoverActions))
        {
            Setters = { new Setter(IsVisibleProperty, false) },
        });
        _list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>().Class(":pointerover").Descendant().OfType<StackPanel>().Class(HoverActions))
        {
            Setters = { new Setter(IsVisibleProperty, true) },
        });
        _list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>().Class(":selected").Descendant().OfType<StackPanel>().Class(HoverActions))
        {
            Setters = { new Setter(IsVisibleProperty, true) },
        });
        // the chosen row: a soft tint (like the graph's selection) instead of Fluent's saturated accent – the folder and the kind of a change
        // stay readable on it in light and dark
        foreach (var state in new[] { ":selected", ":selected:pointerover", ":selected:pressed", ":selected:focus" })
        {
            var classes = state.Split(':', StringSplitOptions.RemoveEmptyEntries);
            _list.Styles.Add(new Style(selector =>
            {
                var item = selector.OfType<ListBoxItem>();
                foreach (var pseudo in classes)
                {
                    item = item.Class(":" + pseudo);
                }

                return item.Template().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Name("PART_ContentPresenter");
            })
            {
                // conflicts sit in a red card: there the chosen one is the plain surface
                Setters = { new Setter(Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(kind == ChangeListKind.Conflicted ? "Mat.Surface" : "Mat.AccentSoft")) },
            });
        }
        _list.AddHandler(TappedEvent, OnTapped);
        _list.AddHandler(ContextRequestedEvent, OnContextRequested);
        _list.ItemTemplate = new FuncDataTemplate<object>((item, _) => item switch
        {
            FileRow file => BuildFile(file),
            FolderRow folder => BuildFolder(folder),
            _ => new TextBlock(),
        }, supportsRecycling: false);
        AutomationProperties.SetName(_list, kind switch
        {
            ChangeListKind.Unstaged => T("Nicht gestagte Dateien", "Unstaged files"),
            ChangeListKind.Staged => T("Gestagte Dateien", "Staged files"),
            ChangeListKind.Conflicted => T("Dateien mit Konflikten", "Files with conflicts"),
            _ => T("Geänderte Dateien", "Changed files"),
        });
        Content = _list;
    }

    public ChangeListKind Kind { get; }

    /// <summary>The files shown (in this order; the tree sorts by folder).</summary>
    public IReadOnlyList<FileChange> Files
    {
        get => _files;
        set
        {
            _files = value ?? [];
            Rebuild();
        }
    }

    /// <summary>Grouped by folder instead of one flat list.</summary>
    public bool IsTree
    {
        get => _isTree;
        set
        {
            if (_isTree != value)
            {
                _isTree = value;
                Rebuild();
            }
        }
    }

    /// <summary>The path of the selected file (kept across refreshes when the file is still there).</summary>
    public string? SelectedPath { get; private set; }

    /// <summary>The rows shown (files and, in the tree, folders) – tests.</summary>
    internal IReadOnlyList<object> Rows => _list.ItemsSource as IReadOnlyList<object> ?? [];

    public ListBox List => _list;

    /// <summary>A file was clicked: show its diff.</summary>
    public event EventHandler<FileChange>? FileActivated;

    /// <summary>The row's main button: stage (Unstaged), unstage (Staged), "Konflikt lösen …" (Conflicted).</summary>
    public event EventHandler<FileChange>? PrimaryRequested;

    /// <summary>"Änderungen verwerfen" (Unstaged).</summary>
    public event EventHandler<FileChange>? DiscardRequested;

    /// <summary>Ours / Theirs for a conflicted file.</summary>
    public event EventHandler<(FileChange File, ConflictSide Side)>? SideRequested;

    /// <summary>"Als gelöst markieren" for a conflicted file.</summary>
    public event EventHandler<FileChange>? ResolvedRequested;

    /// <summary>Right click on a file (the view shows its menu at the anchor).</summary>
    public event EventHandler<(FileChange File, Control Anchor)>? FileContextRequested;

    /// <summary>Selects a file without activating it (tests, keeping the selection).</summary>
    public void Select(string? path)
    {
        SelectedPath = path;
        _list.SelectedItem = path is null ? null : Rows.OfType<FileRow>().FirstOrDefault(row => row.File.Path == path);
    }

    /// <summary>Activates a file as a click does (tests).</summary>
    public void Activate(FileChange file)
    {
        Select(file.Path);
        FileActivated?.Invoke(this, file);
    }

    internal void RaisePrimary(FileChange file) => PrimaryRequested?.Invoke(this, file);

    internal void RaiseDiscard(FileChange file) => DiscardRequested?.Invoke(this, file);

    private void Rebuild()
    {
        var rows = new List<object>(_files.Count + 8);
        if (_isTree)
        {
            foreach (var group in _files.GroupBy(file => RepoUi.SplitPath(file.Path).Folder).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (group.Key.Length > 0)
                {
                    rows.Add(new FolderRow(group.Key, group.Count()));
                }

                rows.AddRange(group.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).Select(file => new FileRow(file, group.Key.Length > 0)));
            }
        }
        else
        {
            rows.AddRange(_files.Select(file => new FileRow(file, false)));
        }

        _list.ItemsSource = rows;
        if (SelectedPath is not null)
        {
            _list.SelectedItem = rows.OfType<FileRow>().FirstOrDefault(row => row.File.Path == SelectedPath);
        }
    }

    private Control BuildFolder(FolderRow folder)
    {
        var row = new DockPanel { Height = 26, Margin = new Thickness(8, 0, 8, 0), IsHitTestVisible = false };
        var icon = new MatIcon { Icon = "folder", Size = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var count = RepoUi.Faint(folder.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        DockPanel.SetDock(count, Dock.Right);
        row.Children.Add(count);
        row.Children.Add(RepoUi.Muted(folder.Folder));
        return row;
    }

    private Control BuildFile(FileRow fileRow)
    {
        var file = fileRow.File;
        var (name, folder) = RepoUi.SplitPath(file.Path);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            Height = 28,
            Margin = new Thickness(fileRow.IsIndented ? 28 : 8, 0, 6, 0),
        };
        var badge = RepoUi.KindBadge(file.Kind);
        badge.Margin = new Thickness(0, 0, 10, 0);
        grid.Children.Add(badge);

        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        text.Use(TextBlock.FontSizeProperty, "Mat.FontSizeSm").Use(TextBlock.ForegroundProperty, "Mat.Text");
        text.Inlines!.Add(new Run(name));
        var detail = Kind == ChangeListKind.Conflicted
            ? RepoUi.ConflictName(file.Conflict)
            : file.OldPath is { } old && old != file.Path ? $"← {old}" : fileRow.IsIndented ? "" : folder;
        if (detail.Length > 0)
        {
            var run = new Run("   " + detail);
            // muted, not faint: information (faint is for placeholders only) – readable on the selection too
            run[!TextElement.ForegroundProperty] = text.GetResourceObservable("Mat.TextMuted").ToBinding();
            text.Inlines.Add(run);
        }

        ToolTip.SetTip(text, file.OldPath is { } previous && previous != file.Path ? $"{previous} → {file.Path}" : file.Path);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        if (Kind != ChangeListKind.Conflicted && (file.Additions != 0 || file.Deletions != 0) && file.Kind != FileChangeKind.Untracked)
        {
            var counts = RepoUi.Counts(file.Additions, file.Deletions);
            counts.Margin = new Thickness(8, 0, 4, 0);
            Grid.SetColumn(counts, 2);
            grid.Children.Add(counts);
        }

        var actions = BuildActions(file);
        if (actions is not null)
        {
            Grid.SetColumn(actions, 3);
            grid.Children.Add(actions);
        }

        AutomationProperties.SetName(grid, file.Path);
        return grid;
    }

    /// <summary>The file of the row a pointer event came from (null: a folder row, a button, the empty area).</summary>
    private static FileChange? FileOf(object? source, bool skipButtons)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (skipButtons && visual is Button)
            {
                return null;
            }

            if (visual is ListBoxItem { DataContext: FileRow row })
            {
                return row.File;
            }
        }

        return null;
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (FileOf(e.Source, skipButtons: true) is { } file)
        {
            Activate(file);
        }
    }

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (FileOf(e.Source, skipButtons: false) is not { } file)
        {
            return;
        }

        e.Handled = true;
        Select(file.Path);
        var anchor = _list.ContainerFromItem(_list.SelectedItem!) ?? (Control)_list;
        FileContextRequested?.Invoke(this, (file, anchor));
    }

    private StackPanel? BuildActions(FileChange file)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        switch (Kind)
        {
            case ChangeListKind.Unstaged:
                panel.Classes.Add(HoverActions);
                panel.Children.Add(Action("undo", T("Änderungen verwerfen", "Discard changes"), () => DiscardRequested?.Invoke(this, file)));
                panel.Children.Add(Action("plus", T("Stagen", "Stage"), () => PrimaryRequested?.Invoke(this, file)));
                return panel;
            case ChangeListKind.Staged:
                panel.Classes.Add(HoverActions);
                panel.Children.Add(Action("minus", T("Zurücknehmen (unstage)", "Unstage"), () => PrimaryRequested?.Invoke(this, file)));
                return panel;
            case ChangeListKind.Conflicted:
                // the quick choices show on hover (with their tooltips); "Lösen …" always – the diff beside offers them with words too
                var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                quick.Classes.Add(HoverActions);
                quick.Children.Add(Action("chevron-left", T("Unsere Seite nehmen (ours)", "Take ours"), () => SideRequested?.Invoke(this, (file, ConflictSide.Ours))));
                quick.Children.Add(Action("chevron-right", T("Ihre Seite nehmen (theirs)", "Take theirs"), () => SideRequested?.Invoke(this, (file, ConflictSide.Theirs))));
                quick.Children.Add(Action("check", T("Als gelöst markieren", "Mark as resolved"), () => ResolvedRequested?.Invoke(this, file)));
                var resolve = new Button { Content = T("Lösen …", "Resolve…"), Padding = new Thickness(10, 0), Height = 26, MinHeight = 26, Margin = new Thickness(6, 0, 0, 0) }
                    .Themed("MatButton.Primary").Use(Button.FontSizeProperty, "Mat.FontSizeSm");
                AutomationProperties.SetName(resolve, T("Konflikt lösen …", "Resolve conflict…"));
                ToolTip.SetTip(resolve, T("Konflikt lösen … (im Konflikt-Editor)", "Resolve conflict… (in the conflict editor)"));
                resolve.Click += (_, e) =>
                {
                    e.Handled = true;
                    PrimaryRequested?.Invoke(this, file);
                };
                panel.Children.Add(quick);
                panel.Children.Add(resolve);
                return panel;
            default:
                return null;
        }
    }

    private static Button Action(string icon, string tip, Action click)
    {
        var button = RepoUi.IconButton(icon, tip, 24, 14);
        button.Click += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }

    /// <summary>A file row (indented below its folder in the tree).</summary>
    internal sealed record FileRow(FileChange File, bool IsIndented);

    /// <summary>A folder heading of the tree with the number of its files.</summary>
    internal sealed record FolderRow(string Folder, int Count);
}
