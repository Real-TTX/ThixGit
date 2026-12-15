using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;
using ThixGit.Dialogs;

namespace ThixGit.Pages;

/// <summary>
/// "Repositories": every repository of the list – on this computer and, with MatCloud, on the others (a record without a folder here offers
/// "Hier klonen"). The toolbar above (search; filter Alle / Favoriten / Auf diesem Computer / a group; sort Name / Zuletzt geöffnet / Gruppe),
/// the table, the actions below (Öffnen, Hinzufügen …, Klonen …, Neu …, Bearbeiten … Entfernen) and the create/update page of one
/// (<see cref="RepositoryForm"/>). Opening is the window's business (<see cref="OpenRequested"/>).
/// </summary>
public sealed class RepositoriesPage : UserControl, IThixGitPage
{
    private static readonly string[] FixedFilters = ["Alle", "Favoriten", "Auf diesem Computer"];
    private static readonly string[] Sorts = ["Nach Name", "Zuletzt geöffnet", "Nach Gruppe"];

    private readonly ListToolbar _toolbar = new("Repositories suchen", FixedFilters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _openButton = PageLayout.Primary("folder-open", "Öffnen");
    private readonly Button _addButton = PageLayout.Button("plus", "Hinzufügen …");
    private readonly Button _cloneButton = PageLayout.Button("download", "Klonen …");
    private readonly Button _initButton = PageLayout.Button("file-new", "Neu …");
    private readonly Button _editButton = PageLayout.Button("edit", "Bearbeiten");
    private readonly Button _removeButton = PageLayout.Delete("Entfernen");
    private readonly Control _listView;
    private readonly RepositoryForm _form = new();
    private IReadOnlyList<RepositoryRecord> _repositories = [];
    private IReadOnlyList<string> _groups = [];

    public RepositoriesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn("", new GridLength(26), row => FavoriteCell((RepositoryRecord)row), HorizontalAlignment.Center),
            new TableColumn("Repository", new GridLength(3, GridUnitType.Star), row => NameCell((RepositoryRecord)row)),
            new TableColumn("Branch", new GridLength(1.1, GridUnitType.Star), row => BranchCell((RepositoryRecord)row)),
            new TableColumn("Gruppe", new GridLength(1.1, GridUnitType.Star), row => ((RepositoryRecord)row).Group is { Length: > 0 } group ? DataTable.Badge(group) : new Panel()),
            new TableColumn("Ordner", new GridLength(3, GridUnitType.Star), row => FolderCell((RepositoryRecord)row)),
            new TableColumn("Zuletzt geöffnet", new GridLength(130), row => DataTable.Text(((RepositoryRecord)row).LastOpened is { } opened ? Ui.FormatTime(opened) : "–", muted: true)),
        ], "Repositories")
        {
            KeyOf = row => row is RepositoryRecord record ? record.Id : row,
            EmptyText = "Noch keine Repositories. Füge einen Ordner hinzu, klone eins oder lege ein neues an.",
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) =>
        {
            if (row is RepositoryRecord record)
            {
                _ = OpenOrCloneAsync(record);
            }
        };
        _form.Closed += (_, result) =>
        {
            if (result is not null)
            {
                _message.Show(result.Message, InfoSeverity.Success);
            }
            else
            {
                _message.Hide();
            }

            ShowList();
            if (result?.Select is { } id && _repositories.FirstOrDefault(record => record.Id == id) is { } saved)
            {
                _table.SelectedItem = saved;
            }
        };
        _form.OpenRequested += (_, record) => OpenRequested?.Invoke(this, record);
        _toolbar.Changed += (_, _) => Show();
        _listView = BuildList();
        Content = _listView;
        DataEvents.Changed += (_, _) => Ui.Post(Refresh);
        PickFolder = Pickers.For(this, "Repository-Ordner wählen");
        Load();
    }

    /// <summary>A repository should open as a tab (the window shows it).</summary>
    public event EventHandler<RepositoryRecord>? OpenRequested;

    /// <summary>Picks a folder (tests give their own; null = cancelled).</summary>
    public Func<string, Task<string?>> PickFolder
    {
        get => _form.PickFolder;
        set => _form.PickFolder = value;
    }

    /// <summary>How a folder is shown (the snapshots show a typical one instead of the temporary folder).</summary>
    public Func<string, string> PathDisplay { get; set; } = path => path;

    /// <summary>Makes the dialogs before they are shown (tests fill and drive them).</summary>
    public Action<ShellDialog>? DialogOpening { get; set; }

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public RepositoryForm Form => _form;

    public ListToolbar Toolbar => _toolbar;

    public Button OpenButton => _openButton;

    public Button AddButton => _addButton;

    public Button CloneButton => _cloneButton;

    public Button InitButton => _initButton;

    public Button EditButton => _editButton;

    public Button RemoveButton => _removeButton;

    public string CountText => _count.Text ?? "";

    /// <summary>The folder of the repository open in the title bar (the window sets it): marked "Geöffnet" and selected when the list shows.</summary>
    public string? OpenRoot { get; set; }

    private bool IsOpen(RepositoryRecord record) =>
        OpenRoot is { } root && RepositoryService.LocalPath(record) is { } path && Core.Infrastructure.GitParsers.SamePath(path, root);

    public bool IsFormShown => Content == _form;

    public void Refresh()
    {
        if (Content == _listView)
        {
            Load();
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    public void ShowNew(string folder = "")
    {
        Content = _form;
        _form.PathDisplay = PathDisplay;
        _form.Load(null, new RepositoryInput { LocalPath = folder });
    }

    public void ShowEdit(RepositoryRecord record)
    {
        Content = _form;
        _form.PathDisplay = PathDisplay;
        _form.Load(record, RepositoryService.ToInput(record));
    }

    /// <summary>"Hinzufügen …": a folder of this computer (a subfolder of a repository is enough) goes into the list and opens.</summary>
    public async Task AddFolderAsync(string? folder = null)
    {
        folder ??= await PickFolder(RepositoryService.CloneFolder());
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        try
        {
            var known = RepositoryService.FindByPath(folder) is not null;
            var record = await RepositoryService.AddExistingAsync(folder);
            Load();
            _table.SelectedItem = _repositories.FirstOrDefault(each => each.Id == record.Id);
            _message.Show(known ? $"„{record.Name}“ ist schon in der Liste." : $"„{record.Name}“ ist jetzt in der Liste.", InfoSeverity.Success);
            OpenRequested?.Invoke(this, record);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }

    /// <summary>"Klonen …" (or "Hier klonen" of a record that is not on this computer).</summary>
    public async Task CloneAsync(RepositoryRecord? record = null)
    {
        var dialog = new CloneDialog(record?.RemoteUrl);
        DialogOpening?.Invoke(dialog);
        await dialog.ShowOverAsync(Ui.WindowOf(this));
        if (dialog.Result is not { } cloned)
        {
            return;
        }

        Load();
        _message.Show($"„{cloned.Name}“ ist geklont.", InfoSeverity.Success);
        OpenRequested?.Invoke(this, cloned);
    }

    /// <summary>"Neu …": a new empty repository.</summary>
    public async Task InitAsync()
    {
        var dialog = new InitDialog();
        DialogOpening?.Invoke(dialog);
        await dialog.ShowOverAsync(Ui.WindowOf(this));
        if (dialog.Result is not { } created)
        {
            return;
        }

        Load();
        _message.Show($"„{created.Name}“ ist angelegt.", InfoSeverity.Success);
        OpenRequested?.Invoke(this, created);
    }

    /// <summary>Opens the repository – or, when it is not on this computer, offers to clone it here.</summary>
    public async Task OpenOrCloneAsync(RepositoryRecord record)
    {
        if (RepositoryService.ExistsHere(record))
        {
            OpenRequested?.Invoke(this, record);
            return;
        }

        if (record.RemoteUrl.Length == 0)
        {
            _message.Show($"„{record.Name}“ liegt nicht auf diesem Computer und hat keine Remote-Adresse zum Klonen. Unter „Bearbeiten“ kannst du seinen Ordner hier angeben.", InfoSeverity.Warning);
            return;
        }

        await CloneAsync(record);
    }

    private Control BuildList()
    {
        _openButton.Click += (_, _) =>
        {
            if (Selected() is { } record)
            {
                _ = OpenOrCloneAsync(record);
            }
        };
        _addButton.Click += async (_, _) => await AddFolderAsync();
        _cloneButton.Click += async (_, _) => await CloneAsync();
        _initButton.Click += async (_, _) => await InitAsync();
        _editButton.Click += (_, _) =>
        {
            if (Selected() is { } record)
            {
                ShowEdit(record);
            }
        };
        _removeButton.Click += async (_, _) => await RemoveAsync();
        ToolTip.SetTip(_addButton, "Einen Ordner dieses Computers in die Liste aufnehmen");
        ToolTip.SetTip(_initButton, "Ein neues, leeres Repository anlegen");
        return PageLayout.List("Repositories",
            "Deine Repositories – mit MatCloud auf jedem Computer dieselbe Liste, jeder mit seinem eigenen Ordner. Doppelklick öffnet eins – oben in der Titelleiste wechselst du zwischen ihnen.",
            _toolbar, _message, _table,
            new ActionBar { Children = { _openButton, _addButton, _cloneButton, _initButton, _editButton, _removeButton } }, _count);
    }

    private void Load()
    {
        _repositories = RepositoryService.List();
        var groups = RepositoryService.Groups();
        if (!groups.SequenceEqual(_groups) && _toolbar.Filter is { } filter)
        {
            var selected = filter.SelectedItem as string;
            _groups = groups;
            filter.ItemsSource = FixedFilters.Concat(groups.Select(group => $"Gruppe: {group}")).ToList();
            filter.SelectedItem = selected is not null && ((IEnumerable<string>)filter.ItemsSource).Contains(selected) ? selected : FixedFilters[0];
        }

        Show();
    }

    private void Show()
    {
        IEnumerable<RepositoryRecord> shown = _repositories.Where(record =>
            _toolbar.Matches(record.Name, record.Description, record.Group, record.RemoteUrl, RepositoryService.LocalPath(record)));
        var filter = _toolbar.FilterIndex;
        shown = filter switch
        {
            1 => shown.Where(record => record.IsFavorite),
            2 => shown.Where(RepositoryService.ExistsHere),
            >= 3 when filter - 3 < _groups.Count => shown.Where(record => string.Equals(record.Group.Trim(), _groups[filter - 3], StringComparison.CurrentCultureIgnoreCase)),
            _ => shown,
        };
        var byName = StringComparer.CurrentCultureIgnoreCase;
        var rows = new List<object>();
        switch (_toolbar.SortIndex)
        {
            case 1:
                rows.AddRange(shown.OrderByDescending(record => record.LastOpened ?? DateTimeOffset.MinValue).ThenBy(record => record.Name, byName));
                break;
            case 2:
                foreach (var group in shown.GroupBy(record => record.Group.Trim(), byName).OrderBy(group => group.Key.Length == 0).ThenBy(group => group.Key, byName))
                {
                    var members = group.OrderByDescending(record => record.IsFavorite).ThenBy(record => record.Name, byName).ToList();
                    rows.Add(new TableGroup(group.Key.Length == 0 ? "-" : group.Key, group.Key.Length == 0 ? "Ohne Gruppe" : group.Key,
                        Texts.Count(members.Count, "Repository", "Repositories"), "layers"));
                    rows.AddRange(members);
                }

                break;
            default:
                rows.AddRange(shown.OrderByDescending(record => record.IsFavorite).ThenBy(record => record.Name, byName));
                break;
        }

        _table.Items = rows;
        if (_table.SelectedItem is null && rows.OfType<RepositoryRecord>().FirstOrDefault(IsOpen) is { } open)
        {
            _table.SelectedItem = open;
        }

        var count = rows.Count(row => row is RepositoryRecord);
        _count.Text = count == _repositories.Count ? Texts.Count(count, "Repository", "Repositories") : $"{count} von {_repositories.Count}";
        UpdateActions();
    }

    private RepositoryRecord? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as RepositoryRecord : null;

    private void UpdateActions()
    {
        var selected = Selected();
        var locked = AccessPolicy.IsConfigurationLocked;
        var here = selected is not null && RepositoryService.ExistsHere(selected);
        _openButton.IsEnabled = selected is not null && (here || (selected.RemoteUrl.Length > 0 && !AccessPolicy.IsNetworkDisabled));
        if (_openButton.Content is IconLabel label)
        {
            label.Icon = selected is null || here ? "folder-open" : "download";
            label.Text = selected is null || here ? "Öffnen" : "Hier klonen";
        }

        _addButton.IsEnabled = _initButton.IsEnabled = !locked;
        _cloneButton.IsEnabled = !locked && !AccessPolicy.IsNetworkDisabled;
        _editButton.IsEnabled = selected is not null;
        _removeButton.IsEnabled = _table.SelectedItems.OfType<RepositoryRecord>().Any() && !locked;
    }

    private async Task RemoveAsync()
    {
        var records = _table.SelectedItems.OfType<RepositoryRecord>().ToList();
        if (records.Count == 0)
        {
            return;
        }

        var what = records.Count == 1 ? $"„{records[0].Name}“" : $"{records.Count} Repositories";
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Aus der Liste entfernen?",
                $"{what} verschwinden aus der Liste – auf allen deinen Computern. Die Ordner und ihre Dateien bleiben unangetastet.", "Entfernen", isDestructive: true))
        {
            return;
        }

        try
        {
            foreach (var record in records)
            {
                RepositoryService.Delete(record.Id);
            }

            _message.Show(records.Count == 1 ? $"„{records[0].Name}“ ist aus der Liste entfernt. Der Ordner bleibt." : $"{records.Count} Repositories sind aus der Liste entfernt. Die Ordner bleiben.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        Load();
    }

    // ---- cells ------------------------------------------------------------------------------------------------------

    private static Control FavoriteCell(RepositoryRecord record)
    {
        var star = new MatIcon { Icon = "star", Size = 15, IsFilled = record.IsFavorite, IsVisible = record.IsFavorite };
        star.Use(MatIcon.ForegroundProperty, "Mat.Warning");
        ToolTip.SetTip(star, record.IsFavorite ? "Favorit" : null);
        return star;
    }

    private Control NameCell(RepositoryRecord record)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        var dot = new Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
        if (int.TryParse(record.Color, out var color))
        {
            dot.Fill = DataColors.Brush(color);
        }
        else
        {
            dot.Use(Shape.FillProperty, "Mat.Border");
        }

        ToolTip.SetTip(dot, Texts.ColorName(record.Color));
        grid.Children.Add(dot);
        var name = new TextBlock { Text = record.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var second = record.Description.Length > 0 ? record.Description : record.RemoteUrl;
        Control title = name;
        if (IsOpen(record))
        {
            // the open repository (the title bar's) is marked here too
            var open = DataTable.Badge("Geöffnet", soft: false);
            open.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(open, "Dieses Repository ist oben in der Titelleiste geöffnet");
            title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { name, open } };
        }

        var lines = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title } };

        if (second.Length > 0)
        {
            var detail = new TextBlock { Text = second, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted");
            ToolTip.SetTip(detail, second.Length > 40 ? second : null);
            lines.Children.Add(detail);
        }

        Grid.SetColumn(lines, 1);
        grid.Children.Add(lines);
        return grid;
    }

    private static Control BranchCell(RepositoryRecord record)
    {
        if (record.DefaultBranch.Length == 0)
        {
            return DataTable.Text("–", muted: true);
        }

        return new IconLabel { Icon = "git", Text = record.DefaultBranch, IconSize = 14, Spacing = 6 };
    }

    private Control FolderCell(RepositoryRecord record)
    {
        if (RepositoryService.LocalPath(record) is not { } path)
        {
            var away = new IconLabel { Icon = "cloud", Text = "Nicht auf diesem Computer", IconSize = 14, Spacing = 6 };
            away.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
            return away;
        }

        if (!RepositoryService.ExistsHere(record))
        {
            var missing = new IconLabel { Icon = "alert", Text = "Ordner nicht gefunden", IconSize = 14, Spacing = 6 };
            missing.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
            ToolTip.SetTip(missing, PathDisplay(path));
            return missing;
        }

        return DataTable.Text(PathDisplay(path), muted: true);
    }
}
