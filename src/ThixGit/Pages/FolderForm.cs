using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;
using ThixGit.Dialogs;
using ThixGit.Views;

namespace ThixGit.Pages;

/// <summary>
/// The create/update page of a project folder ("Projektordner"): tabs Allgemein (name, the folder on this computer, description, the group and
/// profile new repositories get) | Durchsuchen (depth, the excluded folder names, "Neue Repositories automatisch aufnehmen", "Verschwundene
/// Repositories aus der Liste nehmen") | Repositories (the folder's repositories with their state, the ones found but not taken in, the ones
/// "Nicht mehr aufnehmen" with "Wieder aufnehmen", a scan with its progress and result – only once the folder is saved). Buttons Speichern,
/// Zurück … Entfernen. A new folder stays after Speichern and is scanned at once. A folder set up on another computer (synced, no folder here)
/// asks for this computer's folder.
/// </summary>
public sealed class FolderForm : UserControl
{
    /// <summary>The width of the columns of Allgemein, Durchsuchen and Repositories (the same in every tab).</summary>
    private const double FormWidth = 680;

    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TabControl _tabs = new();
    private readonly InfoBar _hereNote = new();
    private readonly TextBox _name = FormFields.TextBox(T("Wie der Ordner", "Same as the folder"));
    private readonly TextBox _folder = FormFields.TextBox(T("Ordner auf diesem Computer", "Folder on this computer"));
    private readonly Button _pickFolder = PageLayout.Button("folder-open", T("Auswählen …", "Choose …"));
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, Watermark = T("Was liegt in diesem Ordner? (optional)", "What is in this folder? (optional)") };
    private readonly ComboBox _group = new() { IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = T("Keine Gruppe", "No group") };
    private readonly ComboBox _profile = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _depth = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly WrapPanel _excludeChips = new() { Orientation = Orientation.Horizontal };
    private readonly TextBox _excludeBox = FormFields.TextBox(T("z. B. node_modules oder *.tmp", "e.g. node_modules or *.tmp"), mono: true);
    private readonly Button _addExclude = PageLayout.Button("plus", T("Hinzufügen", "Add"));
    private readonly Button _resetExcludes = PageLayout.Button("restore", T("Standard", "Default"));
    private readonly CheckBox _autoAdd = FormFields.Check(T("Neue Repositories automatisch aufnehmen", "Add new repositories automatically"));
    private readonly CheckBox _removeMissing = FormFields.Check(T("Verschwundene Repositories aus der Liste nehmen", "Take vanished repositories off the list"));
    private readonly Button _scanButton = PageLayout.Button("search", T("Jetzt durchsuchen", "Scan now"));
    private readonly TextBlock _lastScan = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly FolderScanLine _scanLine = new();
    private readonly Grid _tiles = new() { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 18), IsVisible = false };
    private readonly StackPanel _sections = new() { Spacing = 18 };
    private readonly Button _saveButton = PageLayout.Primary("save", T("Speichern", "Save"));
    private readonly Button _backButton = PageLayout.Back();
    private readonly Button _deleteButton = PageLayout.Delete(T("Entfernen", "Remove"));
    private readonly TabItem _repositoriesTab;
    private readonly List<string> _excludes = [];
    private RepositoryFolder? _record;

    /// <summary>What the fields showed when the folder was loaded or last saved: Speichern writes only what the person changed since.</summary>
    private RepositoryFolderInput? _loaded;
    private IReadOnlyList<GitProfile> _profiles = [];
    private bool _groupTouched;
    private bool _listening;
    private int _refreshQueued;

    public FolderForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _name.Named("Name");
        _folder.Named(T("Ordner auf diesem Computer", "Folder on this computer"));
        _description.Named(T("Beschreibung", "Description"));
        _group.Named(T("Gruppe", "Group"));
        _profile.Named(T("Profil", "Profile"));
        _depth.Named(T("Suchtiefe", "Scan depth"));
        _excludeBox.Named(T("Ausschluss", "Exclusion"));
        _lastScan.Themed("MatText.Muted");
        _depth.ItemsSource = Enumerable.Range(RepositoryFolder.MinScanDepth, RepositoryFolder.MaxScanDepth).Select(Texts.ScanDepthName).ToList();
        PickFolder = Pickers.For(this, T("Projektordner wählen", "Choose project folder"));

        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { _folder } };
        Grid.SetColumn(_pickFolder, 1);
        folderRow.Children.Add(_pickFolder);
        _pickFolder.Click += async (_, _) => await PickAsync();
        _group.KeyUp += (_, _) => _groupTouched = true;
        _group.SelectionChanged += (_, _) => _groupTouched |= _group.IsDropDownOpen;
        _hereNote.Margin = new Thickness(0, 0, 0, 12);

        var general = FormFields.Column(
            _hereNote,
            FormFields.Field(T("Name", "Name"), _name, nameof(RepositoryFolderInput.Name), T("Leer: der Name des Ordners.", "Empty: the folder's name.")),
            FormFields.Field(T("Ordner auf diesem Computer", "Folder on this computer"), folderRow, nameof(RepositoryFolderInput.LocalPath),
                T("Hier sucht ThixGit nach Repositories. Jeder Computer hat seinen eigenen Ordner – die anderen behalten ihren.", "This is where ThixGit looks for repositories. Each computer has its own folder – the others keep theirs.")),
            FormFields.Field(T("Beschreibung", "Description"), _description, nameof(RepositoryFolderInput.Description)),
            FormFields.Field(T("Gruppe", "Group"), _group, nameof(RepositoryFolderInput.Group), T("Die Gruppe, die neu gefundene Repositories bekommen. Leer: keine.", "The group newly found repositories get. Empty: none.")),
            FormFields.Field(T("Profil", "Profile"), _profile, nameof(RepositoryFolderInput.ProfileId), T("Name, E-Mail und Signatur der Commits in neu gefundenen Repositories.", "Name, email and signature of the commits in newly found repositories.")));

        _addExclude.Click += (_, _) => AddExclude();
        _excludeBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                AddExclude();
            }
        };
        _resetExcludes.Click += (_, _) =>
        {
            _excludes.Clear();
            _excludes.AddRange(RepositoryFolder.DefaultExcludes);
            BuildExcludes();
        };
        ToolTip.SetTip(_resetExcludes, T("Die Ausschlüsse von ThixGit wiederherstellen (node_modules, bin, obj …)", "Restore ThixGit's exclusions (node_modules, bin, obj …)"));
        var excludeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8, Children = { _excludeBox } };
        Grid.SetColumn(_addExclude, 1);
        excludeRow.Children.Add(_addExclude);
        Grid.SetColumn(_resetExcludes, 2);
        excludeRow.Children.Add(_resetExcludes);
        var excludes = new StackPanel { Spacing = 8, Children = { _excludeChips, excludeRow } };
        var scan = FormFields.Column(
            FormFields.Field(T("Suchtiefe", "Scan depth"), _depth, nameof(RepositoryFolderInput.ScanDepth),
                T("Wie viele Ordnerebenen unter dem Projektordner ThixGit nach Repositories sucht. In ein Repository geht es nie hinein.", "How many folder levels below the project folder ThixGit searches for repositories. It never goes into a repository.")),
            FormFields.Field(T("Nicht durchsuchen", "Don't scan"), excludes, nameof(RepositoryFolderInput.Excludes),
                T("Ordnernamen, in die ThixGit nicht hineinschaut – * und ? sind erlaubt. Versteckte Ordner (mit Punkt) bleiben immer außen vor.", "Folder names ThixGit doesn't look into – * and ? are allowed. Hidden folders (with a dot) are always left out.")),
            FormFields.Field("", _autoAdd, nameof(RepositoryFolderInput.AutoAdd),
                T("Aus: ThixGit meldet neue Repositories nur – „Jetzt durchsuchen“ nimmt sie auf.", "Off: ThixGit only reports new repositories – “Scan now” adds them.")),
            FormFields.Field("", _removeMissing, nameof(RepositoryFolderInput.RemoveMissing),
                T("Aus: sie bleiben in der Liste und sind als „fehlt“ markiert. An: dieser Computer vergisst ihren Ordner, die anderen behalten ihren.", "Off: they stay in the list, marked “missing”. On: this computer forgets their folder, the others keep theirs.")));
        general.Width = scan.Width = FormWidth;
        _autoAdd.Margin = _removeMissing.Margin = new Thickness(0);

        _scanButton.Click += async (_, _) => await ScanAsync();
        var scanBar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14, Margin = new Thickness(0, 0, 0, 14) };
        scanBar.Children.Add(_scanButton);
        Grid.SetColumn(_lastScan, 1);
        scanBar.Children.Add(_lastScan);
        var repositories = new StackPanel
        {
            Width = FormWidth, // the same column as Allgemein and Durchsuchen
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { scanBar, _scanLine, _tiles, _sections },
        };
        _repositoriesTab = PageLayout.Tab(T("Repositories", "Repositories"), repositories);
        _tabs.ItemsSource = new[] { PageLayout.Tab(T("Allgemein", "General"), general), PageLayout.Tab(T("Durchsuchen", "Scan"), scan), _repositoriesTab };

        _saveButton.IsDefault = true;
        _saveButton.Click += async (_, _) => await SaveAndCloseAsync();
        _backButton.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _scanLine.RunningChanged += (_, _) => UpdateActions();
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, _tabs, new ActionBar { Children = { _saveButton, _backButton, _deleteButton } });

        // what a scan in the background found or added, and changes by the sync, show on the page while it is shown (no notification is
        // made for the folder the page shows); static events – listened to only while attached, so a page that is gone is not kept alive
        AttachedToVisualTree += (_, _) =>
        {
            if (_listening)
            {
                return;
            }

            _listening = true;
            RepositoryFolderService.Scanned += OnScanned;
            DataEvents.Changed += OnDataChanged;
            QueueRefresh();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _listening = false;
            RepositoryFolderService.Scanned -= OnScanned;
            DataEvents.Changed -= OnDataChanged;
        };
    }

    /// <summary>Whether the page listens to the scans and the data (only while it is shown).</summary>
    internal bool IsListening => _listening;

    private void OnScanned(object? sender, FolderScanResult result) => Ui.Post(() =>
    {
        if (_listening && _record?.Id == result.FolderId && RepositoryFolderService.Get(result.FolderId) is not null)
        {
            Result = result;
            Refresh();
        }
    });

    private void OnDataChanged(object? sender, DataChange change)
    {
        if (change.Kind is Core.Infrastructure.EntityKind.Repository or Core.Infrastructure.EntityKind.Folder)
        {
            QueueRefresh();
        }
    }

    /// <summary>One refresh per burst: a scan adds its repositories one by one (each a DataEvent), the page reads once.</summary>
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (_listening && _record is not null)
            {
                Refresh();
            }
        });
    }

    /// <summary>The saved folder read again and the state shown – never the fields the person may be editing.</summary>
    private void Refresh()
    {
        if (_record is { } folder && RepositoryFolderService.Get(folder.Id) is { } current)
        {
            _record = current;

            // a scan that ended while the page was not shown (it listens only while attached) – never over the page's own running scan
            if (!_scanLine.IsRunning && RepositoryFolderService.LastScan(current.Id) is { } last && (Result is null || last.ScannedAt > Result.ScannedAt))
            {
                Result = last;
            }
        }

        ShowState();
    }

    /// <summary>
    /// The folder shown is asked for again (a notification about it): the latest scan and the stored state – the fields keep what the person
    /// typed and the tab stays (<see cref="ShowRepositoriesTab"/> moves it).
    /// </summary>
    public void ShowLatest() => Refresh();

    /// <summary>The form closed: a message for the list and the folder to select (null: "Zurück").</summary>
    public event EventHandler<FormResult?>? Closed;

    /// <summary>Picks a folder (tests give their own; null = cancelled).</summary>
    public Func<string, Task<string?>> PickFolder { get; set; }

    /// <summary>How a folder is shown (the snapshots show a typical one).</summary>
    public Func<string, string> PathDisplay { get; set; } = path => path;

    /// <summary>Asks before the folder goes (tests answer themselves; null: the dialog).</summary>
    public Func<RepositoryFolder, int, Task<(bool Confirmed, bool RemoveRepositories)>>? ConfirmRemove { get; set; }

    /// <summary>The folder shown (null: a new one not saved yet).</summary>
    public RepositoryFolder? Folder => _record;

    /// <summary>The result of the last scan shown on the tab Repositories.</summary>
    public FolderScanResult? Result { get; private set; }

    public TabControl Tabs => _tabs;

    public TabItem RepositoriesTab => _repositoriesTab;

    public InfoBar Message => _message;

    /// <summary>"Dieser Projektordner ist auf einem anderen Computer eingerichtet …" (no folder here).</summary>
    public InfoBar HereNote => _hereNote;

    public TextBox NameBox => _name;

    public TextBox FolderBox => _folder;

    public Button PickFolderButton => _pickFolder;

    public TextBox DescriptionBox => _description;

    public ComboBox GroupBox => _group;

    public ComboBox ProfileChoice => _profile;

    public ComboBox DepthChoice => _depth;

    public TextBox ExcludeBox => _excludeBox;

    public Button AddExcludeButton => _addExclude;

    public Button ResetExcludesButton => _resetExcludes;

    /// <summary>The excluded names as the form holds them.</summary>
    public IReadOnlyList<string> Excludes => _excludes;

    /// <summary>The paths "Nicht mehr aufnehmen" of the saved folder (the form never writes them back: "Wieder aufnehmen" has its own call).</summary>
    public IReadOnlyList<string> Ignored => _record?.Ignored ?? [];

    public Button BackButton => _backButton;

    public CheckBox AutoAddBox => _autoAdd;

    public CheckBox RemoveMissingBox => _removeMissing;

    public Button ScanButton => _scanButton;

    public FolderScanLine ScanLine => _scanLine;

    /// <summary>The line beside "Jetzt durchsuchen" ("Zuletzt durchsucht …").</summary>
    public string LastScanText => _lastScan.Text ?? "";

    /// <summary>The rows of the tab Repositories: (section, name or path, state) – tests.</summary>
    public IReadOnlyList<(string Section, string Name, string State)> Rows { get; private set; } = [];

    public Button SaveButton => _saveButton;

    public Button DeleteButton => _deleteButton;

    public void Load(RepositoryFolder? folder, RepositoryFolderInput input)
    {
        if (_scanLine.IsRunning && _record?.Id != folder?.Id)
        {
            // the page moves to another folder (a notification, the picker): the scan of the one before stops – its result would land here
            _scanLine.Cancel();
        }

        _record = folder;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        _name.Text = input.Name;
        _folder.Text = input.LocalPath.Length > 0 ? PathDisplay(input.LocalPath) : "";
        _description.Text = input.Description;
        var groups = RepositoryService.Groups();
        _group.ItemsSource = groups;
        _group.Text = input.Group ?? "";
        _group.SelectedItem = groups.FirstOrDefault(group => string.Equals(group, input.Group, StringComparison.CurrentCultureIgnoreCase));
        _groupTouched = folder is not null;
        _profiles = ProfileService.List();
        var defaultProfile = ProfileService.Default();
        var choices = new List<string> { defaultProfile is null ? T("Standardprofil (noch keins angelegt)", "Default profile (none yet)") : F("Standardprofil ({0})", "Default profile ({0})", defaultProfile.DisplayName) };
        choices.AddRange(_profiles.Select(each => $"{each.DisplayName} · {each.Email}"));
        _profile.ItemsSource = choices;
        var index = input.ProfileId is { } id ? _profiles.ToList().FindIndex(each => each.Id == id) : -1;
        _profile.SelectedIndex = index + 1;
        _depth.SelectedIndex = Math.Clamp(input.ScanDepth, RepositoryFolder.MinScanDepth, RepositoryFolder.MaxScanDepth) - 1;
        _excludes.Clear();
        _excludes.AddRange(input.Excludes);
        _excludeBox.Text = "";
        BuildExcludes();
        _autoAdd.IsChecked = input.AutoAdd;
        _removeMissing.IsChecked = input.RemoveMissing;
        Result = folder is null ? null : RepositoryFolderService.LastScan(folder.Id);
        _loaded = Read();
        _tabs.SelectedIndex = 0;
        ShowState();
        if (folder is not null && input.LocalPath.Length == 0)
        {
            Dispatcher.UIThread.Post(() => _folder.Focus(), DispatcherPriority.Loaded);
        }
        else
        {
            Dispatcher.UIThread.Post(() => _name.Focus(), DispatcherPriority.Loaded);
        }
    }

    /// <summary>Shows the tab Repositories (a notification "… gefunden – hinzufügen?" leads here).</summary>
    public void ShowRepositoriesTab()
    {
        if (_repositoriesTab.IsVisible)
        {
            _tabs.SelectedItem = _repositoriesTab;
        }
    }

    public RepositoryFolderInput Read() => new()
    {
        Name = (_name.Text ?? "").Trim(),
        Description = _description.Text ?? "",
        LocalPath = ActualPath((_folder.Text ?? "").Trim()),
        ScanDepth = _depth.SelectedIndex + RepositoryFolder.MinScanDepth,
        Excludes = _excludes.ToList(),
        AutoAdd = _autoAdd.IsChecked == true,
        Group = (_group.Text ?? _group.SelectedItem as string ?? "").Trim(),
        ProfileId = _profile.SelectedIndex > 0 && _profile.SelectedIndex - 1 < _profiles.Count ? _profiles[_profile.SelectedIndex - 1].Id : null,
        RemoveMissing = _removeMissing.IsChecked == true,
        Ignored = null, // the stored list stays: another computer may have added to it while this page was open
    };

    /// <summary>
    /// "Speichern": a new folder is created and scanned at once (the page stays on its tab Repositories); a changed one goes back to the list.
    /// </summary>
    public async Task SaveAndCloseAsync()
    {
        if (_scanLine.IsRunning)
        {
            return; // the page's scan ends here first (Speichern is off meanwhile – this also holds Enter and code)
        }

        var isNew = _record is null;
        if (Save(scanFollows: isNew) is not { } saved)
        {
            return;
        }

        if (!isNew)
        {
            Closed?.Invoke(this, new FormResult(F("„{0}“ ist gespeichert.", "“{0}” was saved.", saved.Name), saved.Id));
            return;
        }

        _message.Show(F("„{0}“ ist angelegt. ThixGit durchsucht den Ordner jetzt.", "“{0}” was created. ThixGit is scanning the folder now.", saved.Name), InfoSeverity.Success);
        _tabs.SelectedItem = _repositoriesTab;
        await ScanCoreAsync();
    }

    /// <summary>
    /// Saves the form (staying on the page); errors at their fields. Null: not saved. <paramref name="scanFollows"/>: the page scans right after
    /// (no scan in the background for this change – the two would race).
    /// </summary>
    public RepositoryFolder? Save(bool scanFollows = false)
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        try
        {
            // a saved folder: only the fields the person changed – the others may be older than the stored folder (the sync, another page)
            var input = Read();
            _record = _record is null
                ? RepositoryFolderService.Create(input, scanFollows)
                : RepositoryFolderService.UpdateChanges(_record.Id, _loaded ?? input, input, scanFollows);
            _loaded = Read();
            ShowState();
            return _record;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
            return null;
        }
    }

    /// <summary>"Jetzt durchsuchen": saves first (the depth and excludes as shown count), then scans with progress and shows the result.</summary>
    public async Task ScanAsync()
    {
        if (Save(scanFollows: true) is null)
        {
            return;
        }

        await ScanCoreAsync();
    }

    /// <summary>
    /// "Wieder aufnehmen": saves what the page shows, takes the path off the list "Nicht mehr aufnehmen" (only this entry – the rest of the list
    /// stays as stored) and scans – the repository comes back.
    /// </summary>
    public async Task TakeBackAsync(string relative)
    {
        if (Save(scanFollows: true) is not { } saved)
        {
            return;
        }

        try
        {
            _record = RepositoryFolderService.UnignoreRepository(saved.Id, relative);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
            return;
        }

        ShowState();
        await ScanCoreAsync();
        if (_record?.Id == saved.Id && Result?.Added.Concat(Result.Adopted).Any() == true)
        {
            _message.Show(F("„{0}“ ist wieder in der Liste.", "“{0}” is back in the list.", relative), InfoSeverity.Success);
        }
    }

    private async Task ScanCoreAsync()
    {
        if (_record is not { } folder)
        {
            return;
        }

        if (RepositoryFolderService.LocalPath(folder) is null)
        {
            _message.Show(T("Wähle unter „Allgemein“ zuerst den Ordner auf diesem Computer.", "First choose the folder on this computer under “General”."), InfoSeverity.Warning);
            return;
        }

        // a scan of the folder this page showed before may still be ending (Load cancelled it)
        await _scanLine.WhenIdleAsync();
        if (_record?.Id != folder.Id)
        {
            return;
        }

        FolderScanResult? result = null;
        string? error = null;
        try
        {
            result = await _scanLine.RunAsync(folder.Name, new Dictionary<Guid, string> { [folder.Id] = folder.Name },
                (progress, token) => RepositoryFolderService.ScanAsync(folder.Id, progress, token));
        }
        catch (BusinessException exception)
        {
            error = exception.Message;
        }

        if (_record?.Id != folder.Id)
        {
            return; // the page shows another folder now: nothing of this scan belongs to it
        }

        _record = RepositoryFolderService.Get(folder.Id) ?? _record;
        if (result is not null)
        {
            Result = result;
        }

        ShowState();
        if (error is not null)
        {
            _message.Show(error, InfoSeverity.Error);
        }
        else if (result is null)
        {
            _message.Show(T("Das Durchsuchen ist abgebrochen.", "The scan was canceled."), InfoSeverity.Info);
        }
        else if (result.Problem is { } problem)
        {
            _message.Show(problem, InfoSeverity.Warning);
        }
    }


    private async Task PickAsync()
    {
        var start = ActualPath((_folder.Text ?? "").Trim());
        if (await PickFolder(start.Length > 0 ? start : Path.GetDirectoryName(RepositoryService.CloneFolder()) ?? RepositoryService.CloneFolder()) is not { } picked)
        {
            return;
        }

        _folder.Text = PathDisplay(picked);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(picked));
        if (_record is null && string.IsNullOrWhiteSpace(_name.Text) && name.Length > 0)
        {
            _name.Text = name;
        }

        if (_record is null && !_groupTouched && string.IsNullOrWhiteSpace(_group.Text) && name.Length > 0)
        {
            _group.Text = name;
        }
    }

    /// <summary>The folder the box shows in the form's own words (the snapshots show C:\Users\Anna\…, the record keeps the real one).</summary>
    private string ActualPath(string shown)
    {
        if (_record is not null && RepositoryFolderService.LocalPath(_record) is { } real && string.Equals(PathDisplay(real), shown, StringComparison.OrdinalIgnoreCase))
        {
            return real;
        }

        return shown;
    }

    private void AddExclude()
    {
        var pattern = (_excludeBox.Text ?? "").Trim();
        if (pattern.Length == 0)
        {
            return;
        }

        if (!_excludes.Contains(pattern, StringComparer.OrdinalIgnoreCase))
        {
            _excludes.Add(pattern);
        }

        _excludeBox.Text = "";
        BuildExcludes();
    }

    private void BuildExcludes()
    {
        _excludeChips.Children.Clear();
        foreach (var pattern in _excludes)
        {
            _excludeChips.Children.Add(Chip(pattern));
        }

        if (_excludes.Count == 0)
        {
            _excludeChips.Children.Add(RepoUi.Muted(T("Keine – ThixGit schaut in jeden Ordner (außer versteckten).", "None – ThixGit looks into every folder (except hidden ones).")));
        }
    }

    private Control Chip(string pattern)
    {
        var remove = new Button
        {
            Content = new MatIcon { Icon = "x", Size = 12 },
            Padding = new Thickness(3),
            Width = 20,
            Height = 20,
            VerticalAlignment = VerticalAlignment.Center,
        }.Themed("MatButton.Icon");
        AutomationProperties.SetName(remove, F("{0} entfernen", "Remove {0}", pattern));
        ToolTip.SetTip(remove, F("„{0}“ wieder durchsuchen", "Scan “{0}” again", pattern));
        remove.Click += (_, _) =>
        {
            _excludes.Remove(pattern);
            BuildExcludes();
        };
        var text = new TextBlock { Text = pattern, VerticalAlignment = VerticalAlignment.Center, FontSize = MatTokens.Type.FsSm }
            .Use(TextBlock.FontFamilyProperty, "Mat.Mono").Use(TextBlock.ForegroundProperty, "Mat.Text");
        return new Border
        {
            Padding = new Thickness(10, 2, 3, 2),
            Margin = new Thickness(0, 0, 6, 6),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { text, remove } },
        }.Use(Border.CornerRadiusProperty, "Mat.RadiusPill").Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.BackgroundProperty, "Mat.Bg");
    }

    // ---- the state: header, the note, the tab Repositories ------------------------------------------------------------

    private void ShowState()
    {
        var folder = _record;
        var path = folder is null ? null : RepositoryFolderService.LocalPath(folder);
        var members = folder is null ? [] : RepositoryFolderService.Repositories(folder.Id);
        _title.Text = folder is null ? T("Projektordner hinzufügen", "Add project folder") : folder.Name;
        _subtitle.Text = folder is null
            ? T("Ein Ordner, in dem deine Repositories liegen – ThixGit findet sie dort selbst, auch neue, und nimmt sie in die Liste.", "A folder your repositories are in – ThixGit finds them there itself, new ones too, and adds them to the list.")
            : $"{(path is null ? T("Auf diesem Computer nicht eingerichtet", "Not set up on this computer") : PathDisplay(path))} · {Texts.Count(members.Count, T("Repository", "repository"), T("Repositories", "repositories"))} · {Texts.CloudState(folder.SyncState)}";
        if (folder is not null && path is null)
        {
            _hereNote.Show(F("„{0}“ ist auf einem anderen Computer eingerichtet. Wähle, wo der Ordner auf diesem Computer liegt – dann findet ThixGit seine Repositories auch hier.", "“{0}” is set up on another computer. Choose where the folder is on this computer – then ThixGit finds its repositories here too.", folder.Name), InfoSeverity.Warning);
        }
        else
        {
            _hereNote.Hide();
        }

        _repositoriesTab.IsVisible = folder is not null;
        ToolTip.SetTip(_scanButton, path is null ? T("Erst den Ordner auf diesem Computer wählen (Allgemein)", "Choose the folder on this computer first (General)") : T("Speichern und den Ordner jetzt durchsuchen – neue Repositories kommen in die Liste", "Save and scan the folder now – new repositories go into the list"));
        _lastScan.Text = Result is { } result
            ? F("Zuletzt durchsucht {0} · {1}", "Last scanned {0} · {1}", Texts.Ago(result.ScannedAt), Texts.FolderScanSummary(result))
            : path is null ? T("Auf diesem Computer noch nicht eingerichtet.", "Not set up on this computer yet.") : $"{Texts.NotScannedYet}.";
        ShowRepositories(folder, path, members);
        UpdateActions();
    }

    /// <summary>
    /// Speichern / Entfernen under the lock, and while a scan of this page runs: no scan button, no Speichern and no Zurück (the scan would end
    /// on a page that shows something else) and no Entfernen (the folder would go while its scan adds repositories to it).
    /// </summary>
    private void UpdateActions()
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        var scanning = _scanLine.IsRunning;
        var path = _record is null ? null : RepositoryFolderService.LocalPath(_record);
        _deleteButton.IsVisible = _record is not null;
        _saveButton.IsEnabled = !locked && !scanning;
        _deleteButton.IsEnabled = !locked && !scanning;
        _backButton.IsEnabled = !scanning;
        _scanButton.IsEnabled = !locked && path is not null && !scanning;
        UpdateSectionButtons();
    }

    private void ShowRepositories(RepositoryFolder? folder, string? root, IReadOnlyList<RepositoryRecord> members)
    {
        var rows = new List<(string, string, string)>();
        var locked = AccessPolicy.IsConfigurationLocked;
        _sections.Children.Clear();
        _tiles.Children.Clear();
        _tiles.ColumnDefinitions.Clear();
        _tiles.IsVisible = Result is { Problem: null };
        if (Result is { Problem: null } result)
        {
            // Aufgenommen and Bekannt always, the others only when they have something – a row of zeros says nothing
            var tiles = new[]
                {
                    ("plus", T("Aufgenommen", "Added"), result.Added.Count, true), ("download", T("Übernommen", "Adopted"), result.Adopted.Count, false),
                    ("check", T("Bekannt", "Known"), result.Known.Count, true), ("alert", T("Fehlen", "Missing"), result.Missing.Count + result.Removed.Count, false),
                    ("eye-off", T("Ausgelassen", "Skipped"), result.Ignored.Count, false), ("x-circle", T("Fehler", "Errors"), result.Errors.Count, false),
                }
                .Where(tile => tile.Item4 || tile.Item3 > 0)
                .ToList();
            // at least four columns: two tiles do not stretch over the whole width
            for (var column = 0; column < Math.Max(tiles.Count, 4); column++)
            {
                _tiles.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            }

            for (var index = 0; index < tiles.Count; index++)
            {
                var (icon, label, value, _) = tiles[index];
                var tile = new StatTile(icon, label, compact: true) { Value = Ui.FormatCount(value) };
                Grid.SetColumn(tile, index);
                _tiles.Children.Add(tile);
            }
        }

        if (folder is null)
        {
            Rows = rows;
            return;
        }

        // the folder's repositories with their state
        var memberRows = members.OrderBy(record => record.Name, StringComparer.CurrentCultureIgnoreCase).Select(record =>
        {
            var (state, look) = record.IsMissingHere ? (T("fehlt", "missing"), "Warning")
                : RepositoryService.LocalPath(record) is null ? (T("nicht auf diesem Computer", "not on this computer"), "")
                : RepositoryService.ExistsHere(record) ? (T("vorhanden", "present"), "Success") : (T("fehlt", "missing"), "Warning");
            rows.Add(("Repositories", record.Name, state));
            var detail = RepositoryFolderService.RelativePath(folder, record) ?? (RepositoryService.LocalPath(record) is { } path ? PathDisplay(path) : record.RemoteUrl);
            return Row("git", record.Name, detail, StateBadge(state, look));
        }).ToList();
        _sections.Children.Add(Section(T("Im Projektordner", "In the project folder"),
            memberRows.Count == 0 ? null : memberRows,
            root is null ? T("Noch keine – auf diesem Computer ist der Ordner nicht eingerichtet.", "None yet – the folder isn't set up on this computer.") : T("Noch keine. „Jetzt durchsuchen“ findet die Repositories im Ordner.", "None yet. “Scan now” finds the repositories in the folder.")));

        // found but not taken in (a scan in the background with "automatisch aufnehmen" off, or under the lock)
        if (Result is { NotAdded.Count: > 0 } found && root is not null)
        {
            var known = members.Select(record => RepositoryService.LocalPath(record)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var waiting = found.NotAdded.Where(path => !known.Contains(path) && RepositoryService.FindByPath(path) is null).ToList();
            if (waiting.Count > 0)
            {
                var takeIn = PageLayout.Button("plus", waiting.Count == 1 ? T("Aufnehmen", "Add") : T("Alle aufnehmen", "Add all"));
                ToolTip.SetTip(takeIn, locked ? Texts.LockedNote : T("Den Ordner jetzt durchsuchen – was er findet, kommt in die Liste", "Scan the folder now – what it finds goes into the list"));
                ToolTip.SetShowOnDisabled(takeIn, true); // the lock's reason shows on the button it turns off
                takeIn.Click += async (_, _) => await ScanAsync();
                var foundRows = waiting.Select(path =>
                {
                    var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                    rows.Add(("Gefunden", relative, "nicht aufgenommen"));
                    return Row("folder", Path.GetFileName(path), relative, null);
                }).ToList<Control>();
                _sections.Children.Add(Section(T("Gefunden, noch nicht aufgenommen", "Found, not added yet"), foundRows, "", takeIn,
                    locked ? F("{0} ThixGit nimmt neue Repositories deshalb nicht auf.", "{0} So ThixGit doesn't add new repositories.", Texts.LockedNote)
                    : folder.AutoAdd ? T("ThixGit hat sie gefunden, aber noch nicht aufgenommen.", "ThixGit found them but hasn't added them yet.")
                    : T("„Neue Repositories automatisch aufnehmen“ ist aus – ThixGit nimmt sie erst auf, wenn du es sagst.", "“Add new repositories automatically” is off – ThixGit adds them only when you say so.")));
            }
        }

        // "Nicht mehr aufnehmen"
        var ignoredRows = folder.Ignored.Select(relative =>
        {
            rows.Add(("Nicht mehr aufnehmen", relative, "ausgelassen"));
            var back = PageLayout.Button("restore", T("Wieder aufnehmen", "Add again"));
            ToolTip.SetTip(back, locked ? Texts.LockedNote : null);
            ToolTip.SetShowOnDisabled(back, true);
            back.Click += async (_, _) => await TakeBackAsync(relative);
            return Row("eye-off", relative.Split('/').Last(), relative, back);
        }).ToList<Control>();
        if (ignoredRows.Count > 0)
        {
            _sections.Children.Add(Section(T("Nicht mehr aufnehmen", "Don't add again"), ignoredRows, "", null,
                T("Aus der Liste entfernt – ThixGit nimmt sie nicht wieder auf, auf keinem deiner Computer.", "Removed from the list – ThixGit won't add them again, on any of your computers.")));
        }

        if (Result is { Errors.Count: > 0 } failed)
        {
            var errorRows = failed.Errors.Select(error =>
            {
                rows.Add(("Fehler", error.Path, error.Message));
                return Row("alert", root is not null && error.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    ? Path.GetRelativePath(root, error.Path).Replace('\\', '/') : PathDisplay(error.Path), error.Message, null);
            }).ToList<Control>();
            _sections.Children.Add(Section(T("Nicht durchsucht oder nicht aufgenommen", "Not scanned or not added"), errorRows, ""));
        }

        Rows = rows;
        UpdateSectionButtons();
    }

    /// <summary>The buttons in the sections (Aufnehmen, Wieder aufnehmen): off under the lock and while a scan runs.</summary>
    private void UpdateSectionButtons()
    {
        var enabled = !AccessPolicy.IsConfigurationLocked && !_scanLine.IsRunning;
        foreach (var button in SectionButtons())
        {
            button.IsEnabled = enabled;
        }
    }

    /// <summary>The buttons of the tab Repositories' sections (Aufnehmen, Wieder aufnehmen) – also before they are laid out.</summary>
    private IEnumerable<Button> SectionButtons() => _sections.Children.OfType<StackPanel>()
        .SelectMany(section => section.Children)
        .SelectMany(child => child switch
        {
            Grid head => head.Children.OfType<Button>(),
            Border { Child: StackPanel list } => list.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Button>()),
            _ => [],
        });

    /// <summary>The section buttons as they are now (tests: enabled or not).</summary>
    internal IReadOnlyList<Button> ActionButtonsOfSections => SectionButtons().ToList();

    private static Control Section(string caption, IReadOnlyList<Control>? rows, string empty, Control? action = null, string? note = null)
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 0, 0, 8) };
        head.Children.Add(RepoUi.Caption(caption));
        if (action is not null)
        {
            Grid.SetColumn(action, 1);
            head.Children.Add(action);
        }

        var panel = new StackPanel { Children = { head } };
        if (note is not null)
        {
            var text = RepoUi.Muted(note);
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new Thickness(2, -4, 0, 8);
            panel.Children.Add(text);
        }

        if (rows is null || rows.Count == 0)
        {
            var nothing = RepoUi.Muted(empty);
            nothing.TextWrapping = TextWrapping.Wrap;
            nothing.Margin = new Thickness(2, 0, 0, 0);
            panel.Children.Add(nothing);
            return panel;
        }

        var list = new StackPanel();
        for (var index = 0; index < rows.Count; index++)
        {
            if (index > 0)
            {
                list.Children.Add(RepoUi.Line());
            }

            list.Children.Add(rows[index]);
        }

        panel.Children.Add(new Border { BorderThickness = new Thickness(1), Child = list, ClipToBounds = true }
            .Use(Border.BorderBrushProperty, "Mat.Border").Use(Border.CornerRadiusProperty, "Mat.Radius").Use(Border.BackgroundProperty, "Mat.Surface"));
        return panel;
    }

    private static Control Row(string icon, string name, string detail, Control? right)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Margin = new Thickness(14, 8), MinHeight = 34 };
        grid.Children.Add(new MatIcon { Icon = icon, Size = 16, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"));
        var text = new StackPanel
        {
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = name, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis }.Use(TextBlock.ForegroundProperty, "Mat.Text") },
        };
        if (detail.Length > 0 && detail != name)
        {
            var line = RepoUi.Muted(detail);
            ToolTip.SetTip(line, detail.Length > 60 ? detail : null);
            text.Children.Add(line);
        }

        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (right is not null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }

        return grid;
    }

    /// <summary>"vorhanden" / "fehlt" / "nicht auf diesem Computer" in the state's colours of the theme.</summary>
    private static Control StateBadge(string text, string state)
    {
        var label = new TextBlock { Text = text, FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.Medium };
        var badge = new Border { Padding = new Thickness(9, 2), Child = label }.Use(Border.CornerRadiusProperty, "Mat.RadiusPill");
        if (state.Length == 0)
        {
            label.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
            badge.BorderThickness = new Thickness(1);
            badge.Use(Border.BorderBrushProperty, "Mat.Border");
        }
        else
        {
            label.Use(TextBlock.ForegroundProperty, $"Mat.{state}Text");
            badge.Use(Border.BackgroundProperty, $"Mat.{state}Bg");
        }

        return badge;
    }

    private async Task DeleteAsync()
    {
        if (_record is not { } folder)
        {
            return;
        }

        var members = RepositoryFolderService.Repositories(folder.Id).Count;
        var (confirmed, removeRepositories) = ConfirmRemove is { } confirm ? await confirm(folder, members) : await FolderList.AskRemoveAsync(Ui.WindowOf(this), folder, members);
        if (!confirmed)
        {
            return;
        }

        try
        {
            RepositoryFolderService.Delete(folder.Id, removeRepositories && members > 0);
            Closed?.Invoke(this, new FormResult(FolderList.RemovedText(folder, members, removeRepositories), null));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
