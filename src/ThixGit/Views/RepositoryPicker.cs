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
/// The list the title bar's repository button opens (like the library chooser of ThixPaper): the repositories – favourites first, then one
/// section per Projektordner (its name as the header), then the ones without a Projektordner, each by the time it was opened last; a tick at
/// the open one; one that is not on this computer dimmed with "Klonen …" – then "Repository hinzufügen …", "Projektordner hinzufügen …",
/// "Klonen …", "Neues Repository …", "Repositories verwalten …" and – while one is open – "Repository schließen". With more than
/// <see cref="SearchThreshold"/> repositories a search box stands on top (Enter opens the first match). A card the main window lays over its
/// page right under the title bar's button, with a shadow like a menu (it shows in snapshots and works headless); Escape or a click beside it
/// closes it. Raises requests only – the window acts.
/// </summary>
public sealed class RepositoryPicker : UserControl
{
    /// <summary>From this many repositories on, the search box shows.</summary>
    public const int DefaultSearchThreshold = 8;

    /// <summary>With more repositories than this, the search box shows (snapshots show it with the sample's few).</summary>
    public int SearchThreshold { get; set; } = DefaultSearchThreshold;

    private readonly StackPanel _rows = new() { Spacing = 1 };
    private readonly TextBlock _empty = RepoUi.Muted(T("Noch keine Repositories – füge eins hinzu oder klone eins.", "No repositories yet – add one or clone one."));
    private IReadOnlyList<RepositoryRecord> _all = [];
    private Dictionary<Guid, bool> _here = [];
    private Dictionary<Guid, string> _folders = [];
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
        AutomationProperties.SetName(SearchBox, T("Repositories suchen", "Search repositories"));
        SearchBox.Margin = new Thickness(10, 10, 10, 6);
        _empty.Margin = new Thickness(16, 12);
        _empty.TextWrapping = TextWrapping.Wrap;

        CloseButton = Action("x", T("Repository schließen", "Close repository"), () => CloseRequested?.Invoke(this, EventArgs.Empty));
        ToolTip.SetTip(CloseButton, F("Das offene Repository schließen – nicht mehr beobachten, kein Abrufen im Hintergrund ({0}+Umschalt+W)", "Close the open repository – stop watching it, no fetch in the background ({0}+Shift+W)", Ui.CommandKey.Name));
        AddButton = Action("plus", T("Repository hinzufügen …", "Add repository…"), () => AddRequested?.Invoke(this, EventArgs.Empty));
        AddFolderButton = Action("folder", T("Projektordner hinzufügen …", "Add project folder…"), () => AddFolderRequested?.Invoke(this, EventArgs.Empty));
        CloneNewButton = Action("download", T("Klonen …", "Clone…"), () => CloneRequested?.Invoke(this, null));
        InitButton = Action("file-new", T("Neues Repository …", "New repository…"), () => InitRequested?.Invoke(this, EventArgs.Empty));
        var actions = new StackPanel
        {
            Spacing = 1,
            Margin = new Thickness(6, 6, 6, 8),
            Children =
            {
                AddButton,
                AddFolderButton,
                CloneNewButton,
                InitButton,
                Action("list", T("Repositories verwalten …", "Manage repositories…"), () => ManageRequested?.Invoke(this, EventArgs.Empty)),
                CloseButton,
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

        // the inner border clips the rows to the round corners; the card itself must not clip – its shadow lies outside it
        var clip = new Border { Child = layout, ClipToBounds = true }.Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
        Card = new Border
        {
            Width = CardWidth,
            BorderThickness = new Thickness(1),
            Child = clip,
        }.Use(Border.BackgroundProperty, "Mat.Surface").Use(Border.BorderBrushProperty, "Mat.BorderStrong").Use(Border.CornerRadiusProperty, "Mat.RadiusLg");
        // a menu floats: room around the card for its shadow (the colour is the theme's overlay, never one of ThixGit's own)
        Content = new Border { Child = Card, Padding = new Thickness(24, 4, 24, 32) };
        ActualThemeVariantChanged += (_, _) => ApplyShadow();
        AttachedToVisualTree += (_, _) => ApplyShadow();
        AutomationProperties.SetName(this, T("Repository wählen", "Choose repository"));
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Dismissed?.Invoke(this, EventArgs.Empty);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>The width of the card (the window places it under the title bar's button).</summary>
    public const double CardWidth = 460;

    /// <summary>The room around the card for its shadow (left / right).</summary>
    public const double ShadowRoom = 24;

    public Border Card { get; }

    /// <summary>"Repository schließen" (only while one is open).</summary>
    public Button CloseButton { get; }

    /// <summary>The actions that write the list (off under LockConfiguration – with its reason as tip; Klonen … also under DisableNetwork).</summary>
    public Button AddButton { get; }

    public Button AddFolderButton { get; }

    public Button CloneNewButton { get; }

    public Button InitButton { get; }

    /// <summary>"Repository schließen": the window lets go of the open repository.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The elevation of a menu: a soft shadow in the theme's overlay colour.</summary>
    private void ApplyShadow()
    {
        if (!this.TryFindResource("Mat.Overlay", ActualThemeVariant, out var resource) || resource is not ISolidColorBrush overlay)
        {
            return;
        }

        var color = overlay.Color;
        var shadow = new Color((byte)Math.Round(color.A * (ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? 0.9 : 0.45)), color.R, color.G, color.B);
        Card.BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 10, Blur = 30, Spread = -4, Color = shadow });
    }

    public TextBox SearchBox { get; } = new TextBox { Watermark = T("Repository suchen", "Search repository") }.Themed("MatSearchBox");

    /// <summary>The repositories listed now, in the order shown (after the search; tests).</summary>
    public IReadOnlyList<RepositoryRecord> Shown { get; private set; } = [];

    /// <summary>Folders as the list shows them (snapshots show a typical home folder).</summary>
    public Func<string, string> PathDisplay { get; set; } = path => path;

    /// <summary>A repository of this computer was chosen: open it.</summary>
    public event EventHandler<RepositoryRecord>? RepositoryChosen;

    /// <summary>"Klonen …" – of a repository that is not on this computer, or (null) a new one.</summary>
    public event EventHandler<RepositoryRecord?>? CloneRequested;

    public event EventHandler? AddRequested;

    /// <summary>"Projektordner hinzufügen …": a folder in which ThixGit finds the repositories itself.</summary>
    public event EventHandler? AddFolderRequested;

    /// <summary>The headers of the list as shown now (tests): "Favoriten", a Projektordner's name, "Ohne Projektordner" / "Zuletzt geöffnet".</summary>
    public IReadOnlyList<string> Sections { get; private set; } = [];

    public event EventHandler? InitRequested;

    public event EventHandler? ManageRequested;

    /// <summary>Escape (the window closes the card).</summary>
    public event EventHandler? Dismissed;

    /// <summary>Fills the list (the open repository ticked, with its branch).</summary>
    public void Load(string? currentRoot, string? currentBranch)
    {
        _currentRoot = currentRoot;
        _currentBranch = currentBranch;
        CloseButton.IsVisible = currentRoot is not null;
        var locked = AccessPolicy.IsConfigurationLocked;
        foreach (var button in new[] { AddButton, AddFolderButton, CloneNewButton, InitButton })
        {
            button.IsEnabled = !locked;
            ToolTip.SetTip(button, locked ? Texts.LockedNote : null);
            ToolTip.SetShowOnDisabled(button, true); // the reason shows on the button it turns off (the lock, DisableNetwork)
        }

        if (!locked && AccessPolicy.IsNetworkDisabled)
        {
            CloneNewButton.IsEnabled = false;
            ToolTip.SetTip(CloneNewButton, T("Von deiner Organisation ausgeschaltet (Richtlinie DisableNetwork).", "Turned off by your organization (policy DisableNetwork)."));
        }
        _all = RepositoryService.List()
            .OrderByDescending(record => record.IsFavorite)
            .ThenByDescending(record => record.IsFavorite ? DateTimeOffset.MinValue : record.LastOpened ?? DateTimeOffset.MinValue)
            .ThenBy(record => record.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        // whether a folder is here is asked once per opening (a folder on a NAS that is away may take its time) – never per key typed
        _here = _all.ToDictionary(record => record.Id, RepositoryService.ExistsHere);
        _folders = RepositoryFolderService.List().ToDictionary(folder => folder.Id, folder => folder.Name);
        SearchBox.IsVisible = _all.Count > SearchThreshold;
        SearchBox.Text = "";
        Rebuild();
    }

    /// <summary>What a click on a repository does (tests): open it, or – not on this computer – clone it.</summary>
    public void Choose(RepositoryRecord record)
    {
        if (IsHere(record))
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
                                   || (FolderName(record) ?? "").Contains(search, StringComparison.CurrentCultureIgnoreCase)
                                   || (RepositoryService.LocalPath(record) ?? "").Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        _rows.Children.Clear();
        var sections = new List<string>();
        var favorites = Shown.Where(record => record.IsFavorite).ToList();
        var others = Shown.Where(record => !record.IsFavorite).ToList();
        // one section per Projektordner (by name), the repositories without one last – favourites stay on top
        var byFolder = others.Where(record => FolderName(record) is not null)
            .GroupBy(record => record.FolderId!.Value)
            .OrderBy(group => _folders[group.Key], StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var loose = others.Where(record => FolderName(record) is null).ToList();
        void Add(string? caption, string? icon, IEnumerable<RepositoryRecord> records)
        {
            if (caption is not null)
            {
                sections.Add(caption);
                _rows.Children.Add(Caption(caption, icon));
            }

            foreach (var record in records)
            {
                _rows.Children.Add(Row(record));
            }
        }

        var titled = (favorites.Count > 0 ? 1 : 0) + byFolder.Count + (loose.Count > 0 ? 1 : 0) > 1 || byFolder.Count > 0;
        Add(titled && favorites.Count > 0 ? T("Favoriten", "Favorites") : null, null, favorites);
        foreach (var group in byFolder)
        {
            Add(_folders[group.Key], "folder", group);
        }

        Add(titled && loose.Count > 0 ? (byFolder.Count > 0 ? T("Ohne Projektordner", "Without project folder") : T("Zuletzt geöffnet", "Recently opened")) : null, null, loose);
        Sections = sections;
        Shown = [.. favorites, .. byFolder.SelectMany(group => group), .. loose]; // as listed: Enter opens the first row

        _empty.IsVisible = Shown.Count == 0;
        _empty.Text = _all.Count == 0 ? T("Noch keine Repositories – füge eins hinzu oder klone eins.", "No repositories yet – add one or clone one.") : F("Kein Repository passt zu „{0}“.", "No repository matches “{0}”.", search);
    }

    /// <summary>The name of the Projektordner that brought the repository (null: none, or it is gone).</summary>
    private string? FolderName(RepositoryRecord record) => record.FolderId is { } id && _folders.TryGetValue(id, out var name) ? name : null;

    private bool IsHere(RepositoryRecord record) => _here.TryGetValue(record.Id, out var here) ? here : RepositoryService.ExistsHere(record);

    private Button Row(RepositoryRecord record)
    {
        var path = RepositoryService.LocalPath(record);
        var here = IsHere(record);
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
        var detail = RepoUi.Faint(here && path is not null ? PathDisplay(path) : T("Nicht auf diesem Computer", "Not on this computer"));
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, detail } };
        // a repository that is not here: its name dimmed – "Klonen …" in the accent, it is what a click does
        text.Opacity = icon.Opacity = here ? 1 : 0.6;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Control? right = !here
            ? new Controls.IconLabel { Icon = "download", Text = T("Klonen …", "Clone…"), IconSize = 14, Spacing = 6, VerticalAlignment = VerticalAlignment.Center }
                .Use(TextBlock.ForegroundProperty, "Mat.AccentText")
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
        }.Themed("MatButton.Ghost");
        if (current)
        {
            button.Use(BackgroundProperty, "Mat.AccentSoft");
        }

        AutomationProperties.SetName(button, here ? record.Name : F("{0} – nicht auf diesem Computer, klonen", "{0} – not on this computer, clone", record.Name));
        ToolTip.SetTip(button, here && path is not null ? PathDisplay(path) : F("{0} liegt nicht auf diesem Computer – klonen", "{0} is not on this computer – clone", record.Name));
        button.Click += (_, _) => Choose(record);
        return button;
    }

    private static Control Caption(string text, string? icon = null)
    {
        var caption = RepoUi.Caption(text);
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        if (icon is null)
        {
            caption.Margin = new Thickness(10, 8, 10, 4);
            return caption;
        }

        // a Projektordner: its folder icon before the name, like the list's column
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(10, 8, 10, 4),
            Children = { new MatIcon { Icon = icon, Size = 13, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"), caption },
        };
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
