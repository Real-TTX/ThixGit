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
/// "Repositories" with two tabs. Repositories: every repository of the list – on this computer and, with MatCloud, on the others (a record
/// without a folder here offers "Hier klonen"). The toolbar above (search; filter Alle / Favoriten / Auf diesem Computer / a Projektordner /
/// Ohne Projektordner / a group; sort Name / Zuletzt geöffnet / Gruppe / Projektordner), the table (the folder column names the Projektordner),
/// the actions below (Öffnen, Hinzufügen …, Klonen …, Neu …, Bearbeiten … Entfernen – a repository of a Projektordner is "Nicht mehr
/// aufnehmen") and the create/update page of one (<see cref="RepositoryForm"/>). Projektordner: the folders in which ThixGit finds the
/// repositories itself (<see cref="FolderList"/>, the page of one <see cref="FolderForm"/>). Tabs, not a menu entry of their own: a
/// Projektordner is a way of filling this list, and the menu stays at its three pages. Opening is the window's business
/// (<see cref="OpenRequested"/>).
/// </summary>
public sealed class RepositoriesPage : UserControl, IThixGitPage
{
    private static string[] FixedFilters => [T("Alle", "All"), T("Favoriten", "Favorites"), T("Auf diesem Computer", "On this computer")];
    private static string[] Sorts => [T("Nach Name", "By name"), T("Zuletzt geöffnet", "Recently opened"), T("Nach Gruppe", "By group"), T("Nach Projektordner", "By project folder")];

    /// <summary>The filter entry of the repositories without a Projektordner.</summary>
    public static string WithoutFolderFilter => T("Ohne Projektordner", "Without project folder");

    private static string RepositoriesIntro => T(
        "Deine Repositories – mit MatCloud auf jedem Computer dieselbe Liste, jeder mit seinem eigenen Ordner. Doppelklick öffnet eins – oben in der Titelleiste wechselst du zwischen ihnen.", "Your repositories – with MatCloud the same list on every computer, each with its own folder. Double-click to open one – switch between them in the title bar at the top.");

    private static string FoldersIntro => T(
        "Ordner, in denen deine Repositories liegen: ThixGit findet sie dort selbst, nimmt neue auf und merkt, wenn eins verschwindet. Jeder Computer hat seinen eigenen Ordner.", "Folders your repositories are in: ThixGit finds them there itself, adds new ones and notices when one goes away. Each computer has its own folder.");

    private readonly ListToolbar _toolbar = new(T("Repositories suchen", "Search repositories"), FixedFilters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _openButton = PageLayout.Primary("folder-open", T("Öffnen", "Open"));
    private readonly Button _addButton = PageLayout.Button("plus", T("Hinzufügen …", "Add …"));
    private readonly Button _cloneButton = PageLayout.Button("download", T("Klonen …", "Clone …"));
    private readonly Button _initButton = PageLayout.Button("file-new", T("Neu …", "New …"));
    private readonly Button _editButton = PageLayout.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _removeButton = PageLayout.Delete(T("Entfernen", "Remove"));
    private readonly Control _listView;
    private readonly TabControl _tabs = new();
    private readonly TabItem _repositoriesTab;
    private readonly TabItem _foldersTab;
    private readonly TextBlock _intro = new() { Text = RepositoriesIntro };
    private readonly RepositoryForm _form = new();
    private readonly FolderList _folders;
    private readonly FolderForm _folderForm = new();
    private Func<string, string> _pathDisplay = path => path;
    private IReadOnlyList<RepositoryRecord> _repositories = [];
    private Dictionary<Guid, RepositoryFolder> _folderById = [];
    private IReadOnlyList<(string Key, string Label, Func<RepositoryRecord, bool>? Match)> _filters = [];
    private int _refreshQueued;

    public RepositoriesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn("", new GridLength(26), row => FavoriteCell((RepositoryRecord)row), HorizontalAlignment.Center),
            new TableColumn("Repository", new GridLength(3, GridUnitType.Star), row => NameCell((RepositoryRecord)row)),
            new TableColumn("Branch", new GridLength(1.1, GridUnitType.Star), row => BranchCell((RepositoryRecord)row)),
            new TableColumn(T("Gruppe", "Group"), new GridLength(1.1, GridUnitType.Star), row => ((RepositoryRecord)row).Group is { Length: > 0 } group ? DataTable.Badge(group) : new Panel()),
            new TableColumn(T("Ordner", "Folder"), new GridLength(3, GridUnitType.Star), row => FolderCell((RepositoryRecord)row)),
            new TableColumn(T("Zuletzt geöffnet", "Last opened"), new GridLength(130), row => DataTable.Text(((RepositoryRecord)row).LastOpened is { } opened ? Ui.FormatTime(opened) : "–", muted: true)),
        ], "Repositories")
        {
            KeyOf = row => row is RepositoryRecord record ? record.Id : row,
            EmptyText = T("Noch keine Repositories. Füge einen Ordner hinzu, klone eins oder lege ein neues an.", "No repositories yet. Add a folder, clone one or create a new one."),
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
        _folders = new FolderList(this);
        _folders.NewRequested += (_, _) => ShowNewFolder();
        _folders.EditRequested += (_, folder) => ShowFolderEdit(folder);
        _folderForm.Closed += (_, result) =>
        {
            ShowFolders();
            if (result is not null)
            {
                _folders.Message.Show(result.Message, InfoSeverity.Success);
            }
            else
            {
                _folders.Message.Hide();
            }

            if (result?.Select is { } id)
            {
                _folders.Select(id);
            }
        };
        _toolbar.Changed += (_, _) => Show();
        _repositoriesTab = new TabItem { Header = "Repositories", Content = BuildList() };
        _foldersTab = new TabItem { Header = T("Projektordner", "Project folders"), Content = _folders.Body };
        _tabs.ItemsSource = new[] { _repositoriesTab, _foldersTab };
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == _tabs)
            {
                _intro.Text = _tabs.SelectedItem == _foldersTab ? FoldersIntro : RepositoriesIntro;
            }
        };
        _listView = PageLayout.Tabbed("Repositories", _intro, _tabs);
        Content = _listView;
        DataEvents.Changed += (_, _) =>
        {
            // one reload per burst: a scan adds its repositories one by one (each a DataEvent, from its thread)
            if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
            {
                Ui.Post(() =>
                {
                    Interlocked.Exchange(ref _refreshQueued, 0);
                    Refresh();
                });
            }
        };
        PickFolder = Pickers.For(this, T("Repository-Ordner wählen", "Choose repository folder"));
        Load();
    }

    /// <summary>A repository should open as a tab (the window shows it).</summary>
    public event EventHandler<RepositoryRecord>? OpenRequested;

    /// <summary>Picks a folder (tests give their own; null = cancelled).</summary>
    public Func<string, Task<string?>> PickFolder
    {
        get => _form.PickFolder;
        set
        {
            _form.PickFolder = value;
            _folderForm.PickFolder = value;
        }
    }

    /// <summary>How a folder is shown (the snapshots show a typical one instead of the temporary folder).</summary>
    public Func<string, string> PathDisplay
    {
        get => _pathDisplay;
        set
        {
            _pathDisplay = value;
            _folders.PathDisplay = value;
            _folderForm.PathDisplay = value;
        }
    }

    /// <summary>Asks before repositories leave the list (tests answer and read the question; null: the dialog).</summary>
    public Func<string, Task<bool>>? ConfirmRemove { get; set; }

    /// <summary>Makes the dialogs before they are shown (tests fill and drive them).</summary>
    public Action<ShellDialog>? DialogOpening { get; set; }

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public RepositoryForm Form => _form;

    /// <summary>The tabs Repositories | Projektordner.</summary>
    public TabControl Tabs => _tabs;

    public TabItem RepositoriesTab => _repositoriesTab;

    public TabItem FoldersTab => _foldersTab;

    /// <summary>The tab Projektordner (its table, toolbar and actions).</summary>
    public FolderList Folders => _folders;

    /// <summary>The page of one Projektordner.</summary>
    public FolderForm FolderForm => _folderForm;

    public bool IsFolderFormShown => Content == _folderForm;

    /// <summary>The words under the title (they follow the tab).</summary>
    public string IntroText => _intro.Text ?? "";

    /// <summary>The entries of the filter (tests).</summary>
    public IReadOnlyList<string> FilterLabels => _filters.Select(filter => filter.Label).ToList();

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

    /// <summary>The tab Projektordner.</summary>
    public void ShowFolders()
    {
        Content = _listView;
        _tabs.SelectedItem = _foldersTab;
        Load();
    }

    /// <summary>
    /// The tab Repositories (leaving a form or a folder's page): the picker's "Repository hinzufügen …", "Klonen …", "Neues Repository …" and
    /// "Repositories verwalten …" – their results show in this tab's message.
    /// </summary>
    public void ShowRepositoryList()
    {
        Content = _listView;
        _tabs.SelectedItem = _repositoriesTab;
        Load();
    }

    /// <summary>The tab Repositories filtered to one Projektordner (a notification "2 neue Repositories in Source" leads here).</summary>
    public void ShowFolderRepositories(Guid folderId)
    {
        Content = _listView;
        _tabs.SelectedItem = _repositoriesTab;
        Load();
        if (RepositoryFolderService.Get(folderId) is null)
        {
            return;
        }

        _toolbar.Search.Text = "";
        var index = _filters.ToList().FindIndex(filter => filter.Key == FolderFilterKey(folderId));
        if (index >= 0)
        {
            _toolbar.FilterIndex = index;
        }
    }

    /// <summary>"Projektordner hinzufügen …": the page of a new one.</summary>
    public void ShowNewFolder()
    {
        Content = _folderForm;
        _folderForm.Load(null, new RepositoryFolderInput());
    }

    /// <summary>The page of a Projektordner (<paramref name="showRepositories"/>: on its tab Repositories – what a scan found).</summary>
    public void ShowFolderEdit(RepositoryFolder folder, bool showRepositories = false)
    {
        Content = _folderForm;
        _folderForm.Load(folder, RepositoryFolderService.ToInput(folder));
        if (showRepositories)
        {
            _folderForm.ShowRepositoriesTab();
        }
    }

    /// <summary>The filter entry of a Projektordner ("Projektordner: Source").</summary>
    public static string FolderFilterLabel(RepositoryFolder folder) => F("Projektordner: {0}", "Project folder: {0}", folder.Name);

    /// <summary>The filter entry's key of a Projektordner: its id (two with one name – synced from two computers – stay apart).</summary>
    private static string FolderFilterKey(Guid folderId) => $"folder:{folderId:N}";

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
            _message.Show(known ? F("„{0}“ ist schon in der Liste.", "“{0}” is already in the list.", record.Name) : F("„{0}“ ist jetzt in der Liste.", "“{0}” is in the list now.", record.Name), InfoSeverity.Success);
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
        _message.Show(F("„{0}“ ist geklont.", "“{0}” was cloned.", cloned.Name), InfoSeverity.Success);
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
        _message.Show(F("„{0}“ ist angelegt.", "“{0}” was created.", created.Name), InfoSeverity.Success);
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
            _message.Show(F("„{0}“ liegt nicht auf diesem Computer und hat keine Remote-Adresse zum Klonen. Unter „Bearbeiten“ kannst du seinen Ordner hier angeben.", "“{0}” isn't on this computer and has no remote address to clone from. You can enter its folder here under “Edit”.", record.Name), InfoSeverity.Warning);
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
        ToolTip.SetTip(_addButton, T("Einen Ordner dieses Computers in die Liste aufnehmen", "Add a folder of this computer to the list"));
        ToolTip.SetTip(_initButton, T("Ein neues, leeres Repository anlegen", "Create a new, empty repository"));
        return PageLayout.ListBody(_toolbar, _message, _table,
            new ActionBar { Children = { _openButton, _addButton, _cloneButton, _initButton, _editButton, _removeButton } }, _count);
    }

    private void Load()
    {
        _repositories = RepositoryService.List();
        LoadFolders();
        _folders.Load();
        var filters = new List<(string Key, string Label, Func<RepositoryRecord, bool>? Match)>
        {
            (FixedFilters[0], FixedFilters[0], null),
            (FixedFilters[1], FixedFilters[1], record => record.IsFavorite),
            (FixedFilters[2], FixedFilters[2], RepositoryService.ExistsHere),
        };
        foreach (var folder in _folderById.Values.OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = folder.Id;
            filters.Add((FolderFilterKey(id), FolderFilterLabel(folder), record => record.FolderId == id));
        }

        if (_folderById.Count > 0)
        {
            filters.Add((WithoutFolderFilter, WithoutFolderFilter, record => FolderOf(record) is null));
        }

        foreach (var group in RepositoryService.Groups())
        {
            var label = F("Gruppe: {0}", "Group: {0}", group);
            filters.Add((label, label, record => string.Equals(record.Group.Trim(), group, StringComparison.CurrentCultureIgnoreCase)));
        }

        if (!filters.Select(entry => (entry.Key, entry.Label)).SequenceEqual(_filters.Select(entry => (entry.Key, entry.Label))) && _toolbar.Filter is { } filter)
        {
            // the entry chosen stays chosen by its key (a renamed Projektordner keeps its filter), else Alle
            var selectedKey = _toolbar.FilterIndex >= 0 && _toolbar.FilterIndex < _filters.Count ? _filters[_toolbar.FilterIndex].Key : null;
            _filters = filters;
            filter.ItemsSource = filters.Select(entry => entry.Label).ToList();
            filter.SelectedIndex = Math.Max(0, filters.FindIndex(entry => entry.Key == selectedKey));
        }
        else
        {
            _filters = filters;
        }

        Show();
    }

    private void LoadFolders() => _folderById = RepositoryFolderService.List().ToDictionary(folder => folder.Id);

    /// <summary>The Projektordner that brought the repository (null: added by hand, or its folder is gone).</summary>
    private RepositoryFolder? FolderOf(RepositoryRecord record) =>
        record.FolderId is { } id && _folderById.TryGetValue(id, out var folder) ? folder : null;

    private void Show()
    {
        IEnumerable<RepositoryRecord> shown = _repositories.Where(record =>
            _toolbar.Matches(record.Name, record.Description, record.Group, record.RemoteUrl, RepositoryService.LocalPath(record), FolderOf(record)?.Name));
        var filter = _toolbar.FilterIndex;
        if (filter < _filters.Count && _filters[filter].Match is { } match)
        {
            shown = shown.Where(match);
        }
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
                    rows.Add(new TableGroup(group.Key.Length == 0 ? "-" : group.Key, group.Key.Length == 0 ? T("Ohne Gruppe", "Without group") : group.Key,
                        Texts.Count(members.Count, T("Repository", "repository"), T("Repositories", "repositories")), "layers"));
                    rows.AddRange(members);
                }

                break;
            case 3:
                foreach (var group in shown.GroupBy(FolderOf).OrderBy(group => group.Key is null).ThenBy(group => group.Key?.Name, byName))
                {
                    var members = group.OrderByDescending(record => record.IsFavorite).ThenBy(record => record.Name, byName).ToList();
                    rows.Add(new TableGroup(group.Key?.Id.ToString() ?? "-", group.Key?.Name ?? WithoutFolderFilter,
                        Texts.Count(members.Count, T("Repository", "repository"), T("Repositories", "repositories")), group.Key is null ? "list" : "folder"));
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
        _count.Text = count == _repositories.Count ? Texts.Count(count, T("Repository", "repository"), T("Repositories", "repositories")) : F("{0} von {1}", "{0} of {1}", count, _repositories.Count);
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
            label.Text = selected is null || here ? T("Öffnen", "Open") : T("Hier klonen", "Clone here");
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

        var question = RepositoryRemoval.Question(records);
        if (!await (ConfirmRemove ?? (text => ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Aus der Liste entfernen?", "Remove from the list?"), text, T("Entfernen", "Remove"), isDestructive: true)))(question))
        {
            return;
        }

        try
        {
            var folders = records.Select(RepositoryFolderService.FolderContaining).ToList();
            foreach (var record in records)
            {
                RepositoryRemoval.Remove(record);
            }

            _message.Show(RepositoryRemoval.Done(records, folders), InfoSeverity.Success);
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
        ToolTip.SetTip(star, record.IsFavorite ? T("Favorit", "Favorite") : null);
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
            var open = DataTable.Badge(T("Geöffnet", "Open"), soft: false);
            open.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(open, T("Dieses Repository ist oben in der Titelleiste geöffnet", "This repository is open in the title bar at the top"));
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

    /// <summary>The folder on this computer – and, for a repository a Projektordner brought, that folder's name under it.</summary>
    private Control FolderCell(RepositoryRecord record)
    {
        Control where;
        if (RepositoryService.LocalPath(record) is not { } path)
        {
            where = new IconLabel { Icon = "cloud", Text = T("Nicht auf diesem Computer", "Not on this computer"), IconSize = 14, Spacing = 6 }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        }
        else if (!RepositoryService.ExistsHere(record))
        {
            where = new IconLabel { Icon = "alert", Text = record.IsMissingHere ? T("Fehlt im Projektordner", "Missing in the project folder") : T("Ordner nicht gefunden", "Folder not found"), IconSize = 14, Spacing = 6 }
                .Use(TextBlock.ForegroundProperty, "Mat.WarningText");
            ToolTip.SetTip(where, PathDisplay(path));
        }
        else
        {
            where = DataTable.Text(PathDisplay(path), muted: true);
        }

        if (FolderOf(record) is not { } folder)
        {
            return where;
        }

        var label = new IconLabel { Icon = "folder", Text = folder.Name, IconSize = 12, Spacing = 5 }
            .Use(TextBlock.ForegroundProperty, "Mat.TextFaint").Use(TextBlock.FontSizeProperty, "Mat.FontSizeXs");
        ToolTip.SetTip(label, F("Aus dem Projektordner „{0}“", "From the project folder “{0}”", folder.Name));
        return new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { where, label } };
    }
}
