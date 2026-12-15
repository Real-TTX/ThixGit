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
using ThixGit.Core.Models;

namespace ThixGit.Views;

/// <summary>
/// The list the title bar's repository button opens (like the library chooser of ThixPaper): the repositories – favourites first, then the
/// ones opened last; a tick at the open one; one that is not on this computer dimmed with "Klonen …" – then "Repository hinzufügen …",
/// "Klonen …", "Neues Repository …" and "Repositories verwalten …". With more than <see cref="SearchThreshold"/> repositories a search box
/// stands on top (Enter opens the first match). A card the main window lays over its page (it shows in snapshots and works headless);
/// Escape or a click beside it closes it. Raises requests only – the window acts.
/// </summary>
public sealed class RepositoryPicker : UserControl
{
    /// <summary>From this many repositories on, the search box shows.</summary>
    public const int SearchThreshold = 8;

    private readonly StackPanel _rows = new() { Spacing = 1 };
    private readonly TextBlock _empty = RepoUi.Muted("Noch keine Repositories – füge eins hinzu oder klone eins.");
    private IReadOnlyList<RepositoryRecord> _all = [];
    private string? _currentRoot;
    private string? _currentBranch;

    public RepositoryPicker()
    {
        SearchBox.TextChanged += (_, _) => Rebuild();
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Shown.FirstOrDefault() is { } first)
            {
                e.Handled = true;
                Choose(first);
            }
            else if (e.Key == Key.Down && _rows.Children.OfType<Button>().FirstOrDefault() is { } button)
            {
                e.Handled = true;
                button.Focus();
            }
        };
        AutomationProperties.SetName(SearchBox, "Repositories suchen");
        SearchBox.Margin = new Thickness(10, 10, 10, 6);
        _empty.Margin = new Thickness(16, 12);
        _empty.TextWrapping = TextWrapping.Wrap;

        var actions = new StackPanel
        {
            Spacing = 1,
            Margin = new Thickness(6, 6, 6, 8),
            Children =
            {
                Action("plus", "Repository hinzufügen …", () => AddRequested?.Invoke(this, EventArgs.Empty)),
                Action("download", "Klonen …", () => CloneRequested?.Invoke(this, null)),
                Action("file-new", "Neues Repository …", () => InitRequested?.Invoke(this, EventArgs.Empty)),
                Action("list", "Repositories verwalten …", () => ManageRequested?.Invoke(this, EventArgs.Empty)),
            },
        };
        _rows.Margin = new Thickness(6, 6, 6, 6);
        var scroll = new ScrollViewer { Content = _rows, MaxHeight = 470, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var layout = new DockPanel();
        DockPanel.SetDock(SearchBox, Dock.Top);
        layout.Children.Add(SearchBox);
        var bottom = new StackPanel { Children = { RepoUi.Line(), actions } };
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(bottom);
        layout.Children.Add(new Panel { Children = { scroll, _empty } });

        Card = new Border
        {
            Width = 460,
            BorderThickness = new Thickness(1),
            Child = layout,
            ClipToBounds = true,
        }.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
        Content = Card;
        AutomationProperties.SetName(this, "Repository wählen");
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Dismissed?.Invoke(this, EventArgs.Empty);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    public Border Card { get; }

    public TextBox SearchBox { get; } = new TextBox { Watermark = "Repository suchen" }.Themed("MatSearchBox");

    /// <summary>The repositories listed now (after the search; tests).</summary>
    public IReadOnlyList<RepositoryRecord> Shown { get; private set; } = [];

    /// <summary>Folders as the list shows them (snapshots show a typical home folder).</summary>
    public Func<string, string> PathDisplay { get; set; } = path => path;

    /// <summary>A repository of this computer was chosen: open it.</summary>
    public event EventHandler<RepositoryRecord>? RepositoryChosen;

    /// <summary>"Klonen …" – of a repository that is not on this computer, or (null) a new one.</summary>
    public event EventHandler<RepositoryRecord?>? CloneRequested;

    public event EventHandler? AddRequested;

    public event EventHandler? InitRequested;

    public event EventHandler? ManageRequested;

    /// <summary>Escape (the window closes the card).</summary>
    public event EventHandler? Dismissed;

    /// <summary>Fills the list (the open repository ticked, with its branch).</summary>
    public void Load(string? currentRoot, string? currentBranch)
    {
        _currentRoot = currentRoot;
        _currentBranch = currentBranch;
        _all = RepositoryService.List()
            .OrderByDescending(record => record.IsFavorite)
            .ThenByDescending(record => record.IsFavorite ? DateTimeOffset.MinValue : record.LastOpened ?? DateTimeOffset.MinValue)
            .ThenBy(record => record.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        SearchBox.IsVisible = _all.Count > SearchThreshold;
        SearchBox.Text = "";
        Rebuild();
    }

    /// <summary>What a click on a repository does (tests): open it, or – not on this computer – clone it.</summary>
    public void Choose(RepositoryRecord record)
    {
        if (RepositoryService.ExistsHere(record))
        {
            RepositoryChosen?.Invoke(this, record);
            return;
        }

        CloneRequested?.Invoke(this, record);
    }

    /// <summary>Gives the keyboard to the search (or the first row).</summary>
    public void FocusFirst()
    {
        if (SearchBox.IsVisible)
        {
            SearchBox.Focus();
            return;
        }

        _rows.Children.OfType<Button>().FirstOrDefault()?.Focus();
    }

    private void Rebuild()
    {
        var search = (SearchBox.Text ?? "").Trim();
        Shown = search.Length == 0
            ? _all
            : _all.Where(record => record.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                   || record.Group.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                   || (RepositoryService.LocalPath(record) ?? "").Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        _rows.Children.Clear();
        var favorites = Shown.Where(record => record.IsFavorite).ToList();
        var others = Shown.Where(record => !record.IsFavorite).ToList();
        if (favorites.Count > 0 && others.Count > 0)
        {
            _rows.Children.Add(Caption("Favoriten"));
        }

        foreach (var record in favorites)
        {
            _rows.Children.Add(Row(record));
        }

        if (favorites.Count > 0 && others.Count > 0)
        {
            _rows.Children.Add(Caption("Zuletzt geöffnet"));
        }

        foreach (var record in others)
        {
            _rows.Children.Add(Row(record));
        }

        _empty.IsVisible = Shown.Count == 0;
        _empty.Text = _all.Count == 0 ? "Noch keine Repositories – füge eins hinzu oder klone eins." : $"Kein Repository passt zu „{search}“.";
    }

    private Button Row(RepositoryRecord record)
    {
        var path = RepositoryService.LocalPath(record);
        var here = RepositoryService.ExistsHere(record);
        var current = here && path is not null && _currentRoot is not null && Core.Infrastructure.GitParsers.SamePath(path, _currentRoot);
        var icon = new MatIcon { Icon = current ? "check" : "git", Size = 16, VerticalAlignment = VerticalAlignment.Center };
        if (current)
        {
            icon.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        }
        else if (int.TryParse(record.Color, out var color))
        {
            icon.Foreground = DataColors.Brush(color);
        }
        else
        {
            icon.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        }

        var name = new TextBlock { Text = record.Name, FontWeight = current ? FontWeight.SemiBold : FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis }
            .Use(TextBlock.ForegroundProperty, "Mat.Text");
        var detail = RepoUi.Faint(here && path is not null ? PathDisplay(path) : "Nicht auf diesem Computer");
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Control? right = !here
            ? RepoUi.Muted("Klonen …")
            : current && _currentBranch is { Length: > 0 } branch
                ? new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { new MatIcon { Icon = "git", Size = 13 }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"), RepoUi.Muted(branch) },
                }
                : record.IsFavorite ? new MatIcon { Icon = "star", Size = 14, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextFaint") : null;
        if (right is not null)
        {
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }

        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 6),
            MinHeight = 44,
            Opacity = here ? 1 : 0.6,
        }.Themed("MatButton.Ghost");
        if (current)
        {
            button.Use(BackgroundProperty, "Mat.AccentSoft");
        }

        AutomationProperties.SetName(button, here ? record.Name : $"{record.Name} – nicht auf diesem Computer, klonen");
        ToolTip.SetTip(button, here && path is not null ? PathDisplay(path) : $"{record.Name} liegt nicht auf diesem Computer – klonen");
        button.Click += (_, _) => Choose(record);
        return button;
    }

    private static TextBlock Caption(string text)
    {
        var caption = RepoUi.Caption(text);
        caption.Margin = new Thickness(10, 8, 10, 4);
        return caption;
    }

    private static Button Action(string icon, string text, Action click)
    {
        var button = new Button
        {
            Content = new IconLabel { Icon = icon, Text = text, IconSize = 16, Spacing = 12 },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 7),
        }.Themed("MatButton.Ghost");
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }
}
