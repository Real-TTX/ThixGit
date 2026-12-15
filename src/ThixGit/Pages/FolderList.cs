using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;
using ThixGit.Dialogs;

namespace ThixGit.Pages;

/// <summary>
/// The tab "Projektordner" of the repositories page: folders in which ThixGit finds the repositories itself ("Mutter-Repos"). The toolbar above
/// (search; filter Alle / Auf diesem Computer / Nicht auf diesem Computer; sort Name / Zuletzt durchsucht / Anzahl), the table (name, the folder
/// on this computer, how many repositories, the last scan and what it found, whether new ones are taken in by themselves), the actions below
/// (Projektordner hinzufügen …, Jetzt durchsuchen, Bearbeiten … Entfernen – asking whether its repositories stay in the list). The page of one
/// is <see cref="FolderForm"/>; the page shows it (<see cref="NewRequested"/>, <see cref="EditRequested"/>).
/// </summary>
public sealed class FolderList
{
    private static readonly string[] Filters = ["Alle", "Auf diesem Computer", "Nicht auf diesem Computer"];
    private static readonly string[] Sorts = ["Nach Name", "Zuletzt durchsucht", "Nach Anzahl"];

    private readonly ListToolbar _toolbar = new("Projektordner suchen", Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly FolderScanLine _scanLine = new();
    private readonly Button _newButton = PageLayout.Primary("plus", "Projektordner hinzufügen …");
    private readonly Button _scanButton = PageLayout.Button("search", "Jetzt durchsuchen");
    private readonly Button _editButton = PageLayout.Button("edit", "Bearbeiten");
    private readonly Button _removeButton = PageLayout.Delete("Entfernen");
    private readonly Control _owner;
    private IReadOnlyList<RepositoryFolder> _folders = [];
    private Dictionary<Guid, IReadOnlyList<RepositoryRecord>> _members = [];
    private HashSet<Guid> _scanning = [];

    public FolderList(Control owner)
    {
        _owner = owner;
        _table = new DataTable(
        [
            new TableColumn("Projektordner", new GridLength(2.2, GridUnitType.Star), row => NameCell((RepositoryFolder)row)),
            new TableColumn("Ordner auf diesem Computer", new GridLength(2.6, GridUnitType.Star), row => FolderCell((RepositoryFolder)row)),
            new TableColumn("Repositories", new GridLength(1.1, GridUnitType.Star), row => CountCell((RepositoryFolder)row)),
            new TableColumn("Zuletzt durchsucht", new GridLength(2, GridUnitType.Star), row => ScanCell((RepositoryFolder)row)),
            new TableColumn("Neue aufnehmen", new GridLength(130), row => AutoAddCell((RepositoryFolder)row)),
        ], "Projektordner")
        {
            KeyOf = row => row is RepositoryFolder folder ? folder.Id : row,
            EmptyText = "Noch keine Projektordner. Wähle einen Ordner, in dem deine Repositories liegen – ThixGit findet sie dort selbst und nimmt neue auf.",
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) =>
        {
            if (row is RepositoryFolder folder)
            {
                EditRequested?.Invoke(this, folder);
            }
        };
        _toolbar.Changed += (_, _) => Show();
        _newButton.Click += (_, _) => NewRequested?.Invoke(this, EventArgs.Empty);
        _scanButton.Click += async (_, _) => await ScanAsync();
        _editButton.Click += (_, _) =>
        {
            if (Selected() is { } folder)
            {
                EditRequested?.Invoke(this, folder);
            }
        };
        _removeButton.Click += async (_, _) => await RemoveAsync();
        ToolTip.SetTip(_newButton, "Einen Ordner wählen, in dem Repositories liegen – ThixGit findet sie selbst");
        ToolTip.SetTip(_scanButton, "Die gewählten Projektordner (ohne Auswahl: alle) jetzt durchsuchen und neue Repositories aufnehmen");
        var table = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        table.Children.Add(_scanLine);
        Grid.SetRow(_table, 1);
        table.Children.Add(_table);
        Body = PageLayout.ListBody(_toolbar, _message, table,
            new ActionBar { Children = { _newButton, _scanButton, _editButton, _removeButton } }, _count);
        _scanLine.RunningChanged += (_, _) => UpdateActions();
        // a scan in the background (or of the folder's page) changes the column "Zuletzt durchsucht" – listened to only while the tab is shown
        // (the event is static: a list that is gone must not stay alive through it); shown again, the list reads what happened meanwhile
        Body.AttachedToVisualTree += (_, _) =>
        {
            if (!IsListening)
            {
                IsListening = true;
                RepositoryFolderService.Scanned += OnScanned;
            }

            Load();
        };
        Body.DetachedFromVisualTree += (_, _) =>
        {
            IsListening = false;
            RepositoryFolderService.Scanned -= OnScanned;
        };
    }

    private void OnScanned(object? sender, FolderScanResult result) => Ui.Post(() =>
    {
        if (!_scanLine.IsRunning && IsListening)
        {
            Load();
        }
    });

    /// <summary>Whether the list listens to the scans (only while it is shown).</summary>
    internal bool IsListening { get; private set; }

    /// <summary>"Projektordner hinzufügen …".</summary>
    public event EventHandler? NewRequested;

    /// <summary>"Bearbeiten" or a double click.</summary>
    public event EventHandler<RepositoryFolder>? EditRequested;

    /// <summary>The content of the tab.</summary>
    public Grid Body { get; }

    /// <summary>How a folder is shown (the snapshots show a typical one).</summary>
    public Func<string, string> PathDisplay { get; set; } = path => path;

    /// <summary>Asks before a folder goes: (confirmed, its repositories leave the list too). Tests answer themselves.</summary>
    public Func<RepositoryFolder, int, Task<(bool Confirmed, bool RemoveRepositories)>>? ConfirmRemove { get; set; }

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public ListToolbar Toolbar => _toolbar;

    public FolderScanLine ScanLine => _scanLine;

    public Button NewButton => _newButton;

    public Button ScanButton => _scanButton;

    public Button EditButton => _editButton;

    public Button RemoveButton => _removeButton;

    public string CountText => _count.Text ?? "";

    public void Load()
    {
        _folders = RepositoryFolderService.List();
        _members = RepositoryService.List().Where(record => record.FolderId is not null)
            .GroupBy(record => record.FolderId!.Value)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<RepositoryRecord>)group.ToList());
        Show();
    }

    /// <summary>Selects the folder (the page after a form closed).</summary>
    public void Select(Guid id)
    {
        if (_folders.FirstOrDefault(folder => folder.Id == id) is { } folder)
        {
            _table.SelectedItem = folder;
        }
    }

    /// <summary>"Jetzt durchsuchen": the selected folders (none selected: every folder set on this computer), with the line's progress.</summary>
    public async Task ScanAsync()
    {
        var chosen = _table.SelectedItems.OfType<RepositoryFolder>().ToList();
        var folders = (chosen.Count > 0 ? chosen : _folders.ToList()).Where(folder => RepositoryFolderService.LocalPath(folder) is not null).ToList();
        if (folders.Count == 0)
        {
            _message.Show(chosen.Count > 0
                ? "Dieser Projektordner ist auf diesem Computer nicht eingerichtet. Unter „Bearbeiten“ wählst du seinen Ordner hier."
                : "Kein Projektordner ist auf diesem Computer eingerichtet.", InfoSeverity.Warning);
            return;
        }

        _message.Hide();
        _scanning = folders.Select(folder => folder.Id).ToHashSet();
        Show();
        try
        {
            var what = folders.Count == 1 ? folders[0].Name : Texts.Count(folders.Count, "Projektordner", "Projektordner");
            var names = folders.ToDictionary(folder => folder.Id, folder => folder.Name);
            var results = await _scanLine.RunAsync(what, names, async (progress, token) =>
            {
                var all = new List<FolderScanResult>();
                foreach (var folder in folders)
                {
                    all.Add(await RepositoryFolderService.ScanAsync(folder.Id, progress, token));
                }

                return all;
            });
            if (results is null)
            {
                _message.Show("Das Durchsuchen ist abgebrochen.", InfoSeverity.Info);
                return;
            }

            var problems = results.Where(result => result.Problem is not null).ToList();
            var text = results.Count == 1
                ? $"{results[0].FolderName}: {Texts.FolderScanSummary(results[0])}"
                : string.Join(Environment.NewLine, results.Select(result => $"{result.FolderName}: {Texts.FolderScanSummary(result)}"));
            _message.Show(text, problems.Count > 0 || results.Any(result => result.Errors.Count > 0) ? InfoSeverity.Warning : InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _scanning = [];
            Load();
        }
    }

    private void Show()
    {
        IEnumerable<RepositoryFolder> shown = _folders.Where(folder =>
            _toolbar.Matches(folder.Name, folder.Description, folder.Group, RepositoryFolderService.LocalPath(folder)));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(folder => RepositoryFolderService.LocalPath(folder) is not null),
            2 => shown.Where(folder => RepositoryFolderService.LocalPath(folder) is null),
            _ => shown,
        };
        var byName = StringComparer.CurrentCultureIgnoreCase;
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderByDescending(folder => RepositoryFolderService.LastScan(folder.Id)?.ScannedAt ?? DateTimeOffset.MinValue).ThenBy(folder => folder.Name, byName),
            2 => shown.OrderByDescending(folder => MembersOf(folder).Count).ThenBy(folder => folder.Name, byName),
            _ => shown.OrderBy(folder => folder.Name, byName),
        };
        var rows = shown.Cast<object>().ToList();
        _table.Items = rows;
        _count.Text = rows.Count == _folders.Count ? Texts.Count(rows.Count, "Projektordner", "Projektordner") : $"{rows.Count} von {_folders.Count}";
        UpdateActions();
    }

    private IReadOnlyList<RepositoryRecord> MembersOf(RepositoryFolder folder) => _members.TryGetValue(folder.Id, out var members) ? members : [];

    private RepositoryFolder? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as RepositoryFolder : null;

    private void UpdateActions()
    {
        var locked = AccessPolicy.IsConfigurationLocked;
        var scanning = _scanLine.IsRunning;
        _newButton.IsEnabled = !locked;
        _scanButton.IsEnabled = !locked && !scanning && _folders.Any(folder => RepositoryFolderService.LocalPath(folder) is not null);
        _editButton.IsEnabled = Selected() is not null;
        _removeButton.IsEnabled = !locked && !scanning && Selected() is not null;
    }

    private async Task RemoveAsync()
    {
        if (Selected() is not { } folder)
        {
            return;
        }

        var members = MembersOf(folder).Count;
        var (confirmed, removeRepositories) = ConfirmRemove is { } confirm ? await confirm(folder, members) : await AskRemoveAsync(Ui.WindowOf(_owner), folder, members);
        if (!confirmed)
        {
            return;
        }

        try
        {
            RepositoryFolderService.Delete(folder.Id, removeRepositories && members > 0);
            _message.Show(RemovedText(folder, members, removeRepositories), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        Load();
    }

    /// <summary>The question before a project folder goes: its repositories stay in the list unless the switch says otherwise.</summary>
    internal static Task<(bool Confirmed, bool Option)> AskRemoveAsync(Window? owner, RepositoryFolder folder, int members) =>
        ConfirmDialog.AskWithOptionAsync(owner, "Projektordner entfernen?",
            members == 0
                ? $"„{folder.Name}“ verschwindet – auf allen deinen Computern. Ordner und Dateien bleiben unangetastet."
                : $"„{folder.Name}“ verschwindet – auf allen deinen Computern. Seine {Texts.Count(members, "Repository bleibt", "Repositories bleiben")} in der Liste, wenn du nichts anderes wählst. Ordner und Dateien bleiben unangetastet.",
            "Entfernen", members == 0 ? null : "Seine Repositories auch aus der Liste nehmen", isDestructive: true);

    /// <summary>What the list says after a project folder went.</summary>
    internal static string RemovedText(RepositoryFolder folder, int members, bool removeRepositories) =>
        members == 0 ? $"„{folder.Name}“ ist entfernt."
        : removeRepositories ? $"„{folder.Name}“ ist entfernt – mit {Texts.Count(members, "Repository", "Repositories")}. Die Ordner bleiben."
        : $"„{folder.Name}“ ist entfernt. Seine {Texts.Count(members, "Repository bleibt", "Repositories bleiben")} in der Liste.";

    // ---- cells ------------------------------------------------------------------------------------------------------

    private static Control NameCell(RepositoryFolder folder) => DataTable.TwoLines(folder.Name, folder.Description, "folder");

    private Control FolderCell(RepositoryFolder folder)
    {
        if (RepositoryFolderService.LocalPath(folder) is not { } path)
        {
            var away = new IconLabel { Icon = "cloud", Text = "Nicht auf diesem Computer", IconSize = 14, Spacing = 6 };
            away.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
            ToolTip.SetTip(away, "Auf einem anderen Computer eingerichtet – unter „Bearbeiten“ wählst du seinen Ordner hier.");
            return away;
        }

        if (!Directory.Exists(path))
        {
            var missing = new IconLabel { Icon = "alert", Text = "Ordner nicht gefunden", IconSize = 14, Spacing = 6 };
            missing.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
            ToolTip.SetTip(missing, PathDisplay(path));
            return missing;
        }

        return DataTable.Text(PathDisplay(path), muted: true);
    }

    private Control CountCell(RepositoryFolder folder)
    {
        var members = MembersOf(folder);
        var missing = members.Count(record => record.IsMissingHere);
        var count = DataTable.Text(Texts.Count(members.Count, "Repository", "Repositories"));
        if (missing == 0)
        {
            return count;
        }

        var note = new TextBlock { Text = missing == 1 ? "1 fehlt" : $"{missing} fehlen", FontSize = MatTokens.Type.FsXs }.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
        return new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { count, note } };
    }

    private Control ScanCell(RepositoryFolder folder)
    {
        if (_scanning.Contains(folder.Id))
        {
            return new IconLabel { Icon = "search", Text = "Wird durchsucht …", IconSize = 14, Spacing = 6 }.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        }

        if (RepositoryFolderService.LastScan(folder.Id) is not { } scan)
        {
            return DataTable.Text(RepositoryFolderService.LocalPath(folder) is null ? "–" : Texts.NotScannedYet, muted: true);
        }

        var summary = Texts.FolderScanSummary(scan);
        var line = new TextBlock { Text = summary, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis };
        line.Use(TextBlock.ForegroundProperty, scan.Problem is not null || scan.Errors.Count > 0 ? "Mat.WarningText"
            : scan.NotAdded.Count > 0 ? "Mat.AccentText" : "Mat.TextMuted");
        ToolTip.SetTip(line, summary.Length > 34 ? summary : null);
        return new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new TextBlock { Text = Texts.Ago(scan.ScannedAt), TextTrimming = TextTrimming.CharacterEllipsis }, line },
        };
    }

    private static Control AutoAddCell(RepositoryFolder folder)
    {
        // "Automatisch" in the soft accent, "Nachfragen" quiet and outlined – the two must be told apart at a glance
        var badge = folder.AutoAdd ? DataTable.Badge("Automatisch", soft: true) : DataTable.QuietBadge("Nachfragen");
        ToolTip.SetTip(badge, folder.AutoAdd
            ? "Neue Repositories in diesem Ordner kommen von selbst in die Liste."
            : "Neue Repositories meldet ThixGit nur – „Jetzt durchsuchen“ nimmt sie auf.");
        return badge;
    }
}
