using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Views;

namespace ThixGit;

/// <summary>
/// The open repository of the main window (layout 2): exactly one at a time, like a library in ThixPaper – the title bar's picker switches,
/// Ctrl+Tab goes back to the one used before. The views of the last <see cref="KeptAlive"/> repositories stay alive (switching back does not
/// reload them); an older one is let go of (<see cref="RepositoryView.Detach"/>: no watcher, no auto fetch). The open repository is remembered
/// (<c>AppSettings.CurrentRepository</c>) and comes back at the next start. Its part of the menu (<see cref="RepositoryView.Nav"/>) stands at
/// the top of the menu.
/// </summary>
public partial class MainWindow
{
    /// <summary>How many repository views stay alive (the open one and the ones used just before).</summary>
    public const int KeptAlive = 3;

    /// <summary>The views alive, the one used last first.</summary>
    private readonly List<OpenRepositoryEntry> _recent = [];
    private bool _restored;

    /// <summary>The first of the recent views is the open repository (false after it was closed: the others stay alive, none is open).</summary>
    private bool _hasCurrent;

    /// <summary>The repositories whose views are alive (the open one first, then the ones used before).</summary>
    public IReadOnlyList<string> OpenRepositories => _recent.Select(entry => entry.Root).ToList();

    /// <summary>The open repository's view (null: none open).</summary>
    public RepositoryView? CurrentView => _hasCurrent ? _recent.FirstOrDefault()?.View : null;

    /// <summary>The root of the open repository (null: none).</summary>
    public string? CurrentRepository => _hasCurrent ? _recent.FirstOrDefault()?.Root : null;

    /// <summary>The picker lies over the window.</summary>
    public bool IsPickerOpen => PickerLayer.IsVisible;

    /// <summary>The picker of the title bar (tests).</summary>
    public RepositoryPicker RepositoryPicker => Picker;

    /// <summary>The button of the title bar that opens the picker.</summary>
    public Button RepositoryPickerButton => RepositoryButton;

    /// <summary>The name and the branch the title bar shows ("Atlas Web", "main").</summary>
    public (string Name, string? Branch) RepositoryHeader => (RepositoryText.Text ?? "", RepositoryBranch.IsVisible ? RepositoryBranchText.Text : null);

    /// <summary>The theme key of the title bar's dot (Mat.Success clean, Mat.Accent changes, Mat.Warning an operation or a missing folder, Mat.TextFaint none).</summary>
    public string RepositoryDotState { get; private set; } = "Mat.TextFaint";

    /// <summary>The view of a repository that is alive (null: not).</summary>
    public RepositoryView? ViewOf(string root) => Find(root)?.View;

    /// <summary>Opens the repository of the list (it becomes the open one).</summary>
    public RepositoryView? OpenRepository(RepositoryRecord record)
    {
        if (RepositoryService.LocalPath(record) is not { } root)
        {
            return null;
        }

        return OpenRepository(root, record);
    }

    /// <summary>
    /// Opens the repository in <paramref name="root"/>: its view (alive, or a new one) becomes the open repository and – with
    /// <paramref name="select"/> – the page. Marks it opened; the oldest view beyond <see cref="KeptAlive"/> is let go of.
    /// </summary>
    public RepositoryView OpenRepository(string root, RepositoryRecord? record = null, bool select = true)
    {
        if (Find(root) is { } open)
        {
            MakeCurrent(open, select);
            return open.View;
        }

        record ??= RepositoryService.FindByPath(root);
        var view = new RepositoryView(root, record);
        var entry = new OpenRepositoryEntry(root, view, record?.Id);
        view.TitleChanged += (_, _) => Ui.Post(RefreshRepositoryHeader);
        view.StateChanged += (_, _) => Ui.Post(RefreshRepositoryHeader);
        // "Öffnen" on a worktree or submodule of the menu: it becomes the open repository
        view.OpenRepositoryRequested += (_, path) => Ui.Post(() => OpenRepository(path));
        // a click in the repository's part of the menu while another page shows: the repository comes back
        view.Nav.WorkspaceRequested += (_, _) => BringToFront(entry);
        view.Nav.ItemSelected += (_, _) => BringToFront(entry);
        view.Nav.IsFolded = IsSidebarCollapsed;
        if (record is not null)
        {
            try
            {
                RepositoryService.MarkOpened(record.Id);
            }
            catch (BusinessException exception)
            {
                Log.Warning($"Marking a repository opened failed: {exception.Message}");
            }
        }

        MakeCurrent(entry, select);
        return view;
    }

    /// <summary>Shows a repository whose view is alive (false: it is not).</summary>
    public bool ShowRepository(string root)
    {
        if (Find(root) is not { } entry)
        {
            return false;
        }

        MakeCurrent(entry, select: true);
        return true;
    }

    /// <summary>Ctrl+Tab: the repository used before the open one (its view is alive).</summary>
    public void ShowPreviousRepository()
    {
        if (IsGitMissing || _recent.Count == 0)
        {
            return;
        }

        // with none open (closed), the one used last comes back
        MakeCurrent(_hasCurrent ? _recent.ElementAtOrDefault(1) ?? _recent[0] : _recent[0], select: true);
    }

    /// <summary>Lets go of a repository's view (no watcher, no auto fetch); when it was the open one, none is open and the list shows.</summary>
    public void CloseRepository(string root)
    {
        if (Find(root) is not { } entry)
        {
            return;
        }

        var wasCurrent = _hasCurrent && _recent[0] == entry;
        var wasShown = PageHost.Content == entry.View;
        entry.View.Detach();
        _recent.Remove(entry);
        if (!wasCurrent)
        {
            return;
        }

        _hasCurrent = false;
        Sidebar.RepositoryContent = null;
        RepositoryService.RememberCurrentRepository(null);
        RefreshRepositoryHeader();
        if (wasShown)
        {
            ShowRepositories();
        }

        // the next one used before is still alive: it is not the open one until it is chosen again
        if (_recent.Count > 0)
        {
            _recent[0].View.Nav.ClearCurrent();
        }
    }

    /// <summary>
    /// "Repository schließen" (the picker, Ctrl/Cmd+Shift+W): the open repository is let go of – no watcher, no auto fetch, not back at the next
    /// start; the list shows.
    /// </summary>
    public void CloseCurrentRepository()
    {
        if (CurrentRepository is { } root)
        {
            CloseRepository(root);
        }
    }

    // ---- the picker -------------------------------------------------------------------------------------------------------

    /// <summary>Opens the picker under the title bar's button (Ctrl/Cmd+O).</summary>
    public void OpenPicker()
    {
        if (IsGitMissing)
        {
            return;
        }

        Picker.PathDisplay = RepositoriesPage.PathDisplay;
        Picker.Load(CurrentRepository, CurrentView?.CurrentBranch);
        PlacePicker();
        PickerLayer.IsVisible = true;
        Ui.Post(Picker.FocusFirst);
    }

    /// <summary>The card right under the title bar's button, centred on it (kept inside the window) – a menu, not a dialog.</summary>
    private void PlacePicker()
    {
        var top = Math.Max(40, TitleBar.Bounds.Height - 6);
        var width = RepositoryPicker.CardWidth + 2 * RepositoryPicker.ShadowRoom;
        var windowWidth = RootGrid.Bounds.Width > 0 ? RootGrid.Bounds.Width : Width;
        var left = (windowWidth - width) / 2;
        if (RepositoryButton.TranslatePoint(new Point(RepositoryButton.Bounds.Width / 2, RepositoryButton.Bounds.Height), RootGrid) is { } anchor)
        {
            left = anchor.X - width / 2;
            top = Math.Max(top, anchor.Y + 2);
        }

        left = Math.Clamp(left, 0, Math.Max(0, windowWidth - width));
        Picker.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        Picker.Margin = new Thickness(left, top, 0, 0);
    }

    public void ClosePicker()
    {
        PickerLayer.IsVisible = false;
        if (PageHost.Content is RepositoryView view)
        {
            view.Focus();
        }
    }

    private void WirePicker()
    {
        RepositoryButton.Click += (_, _) =>
        {
            if (IsPickerOpen)
            {
                ClosePicker();
            }
            else
            {
                OpenPicker();
            }
        };
        PickerLayer.PointerPressed += (_, e) =>
        {
            if (e.Source == PickerLayer)
            {
                e.Handled = true;
                ClosePicker();
            }
        };
        Picker.Dismissed += (_, _) => ClosePicker();
        Picker.RepositoryChosen += (_, record) =>
        {
            ClosePicker();
            OpenRepository(record);
        };
        Picker.CloneRequested += (_, record) =>
        {
            ClosePicker();
            ShowRepositoryList();
            _ = record is null ? RepositoriesPage.CloneAsync() : RepositoriesPage.OpenOrCloneAsync(record);
        };
        Picker.AddRequested += (_, _) =>
        {
            ClosePicker();
            ShowRepositoryList();
            _ = RepositoriesPage.AddFolderAsync();
        };
        Picker.AddFolderRequested += (_, _) =>
        {
            ClosePicker();
            ShowRepositories();
            RepositoriesPage.ShowNewFolder();
        };
        Picker.InitRequested += (_, _) =>
        {
            ClosePicker();
            ShowRepositoryList();
            _ = RepositoriesPage.InitAsync();
        };
        Picker.ManageRequested += (_, _) =>
        {
            ClosePicker();
            ShowRepositoryList();
        };
        Picker.CloseRequested += (_, _) =>
        {
            ClosePicker();
            CloseCurrentRepository();
        };
        RefreshRepositoryHeader();
    }

    // ---- the open repository ----------------------------------------------------------------------------------------------

    /// <summary>Makes a view the open repository: first of the recent ones, its part in the menu, remembered; the oldest beyond the limit goes.</summary>
    private void MakeCurrent(OpenRepositoryEntry entry, bool select)
    {
        var changed = !_hasCurrent || _recent.FirstOrDefault() != entry;
        _hasCurrent = true;
        _recent.Remove(entry);
        _recent.Insert(0, entry);
        while (_recent.Count > KeptAlive)
        {
            var oldest = _recent[^1];
            _recent.RemoveAt(_recent.Count - 1);
            oldest.View.Detach();
        }

        if (changed || Sidebar.RepositoryContent != entry.View.Nav)
        {
            Sidebar.RepositoryContent = entry.View.Nav;
            entry.View.Nav.IsEnabled = !IsGitMissing;
        }

        if (select)
        {
            ShowRepositoryView(entry.View);
        }
        else
        {
            entry.View.Nav.ClearCurrent();
        }

        if (!_restoring)
        {
            RepositoryService.RememberCurrentRepository(entry.Root);
        }

        RefreshRepositoryHeader();
    }

    private void BringToFront(OpenRepositoryEntry entry)
    {
        if (!_hasCurrent || _recent.FirstOrDefault() != entry)
        {
            MakeCurrent(entry, select: true);
            return;
        }

        if (PageHost.Content != entry.View)
        {
            ShowRepositoryView(entry.View);
        }
    }

    /// <summary>The view of the open repository as the page (the menu's page items are not current; its own part marks its tab).</summary>
    private void ShowRepositoryView(RepositoryView view)
    {
        if (IsGitMissing)
        {
            return;
        }

        Sidebar.Select(null);
        PageHost.Content = view;
        view.SyncNav();
        RefreshRepositoryHeader();
    }

    private bool _restoring;

    /// <summary>The repository of the last session (only a folder that is still a repository here), else the list.</summary>
    private void RestoreRepository()
    {
        _restored = true;
        var root = SettingsService.Get().CurrentRepository;
        if (root.Length > 0 && RepositoryService.FindByPath(root) is { } record && RepositoryService.ExistsHere(record))
        {
            _restoring = true;
            try
            {
                OpenRepository(root, record);
            }
            finally
            {
                _restoring = false;
            }

            return;
        }

        ShowRepositories();
    }

    /// <summary>A folder as the window compares it: full, without a trailing separator, symbolic links resolved on macOS (as git prints it).</summary>
    private static string NormalizeRoot(string root) => GitParsers.NormalizePath(root.Trim());

    private OpenRepositoryEntry? Find(string root)
    {
        var key = NormalizeRoot(root);
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return _recent.FirstOrDefault(entry => string.Equals(NormalizeRoot(entry.Root), key, comparison));
    }

    /// <summary>A record changed (renamed here or by the sync): the views follow, the title bar too.</summary>
    private void RefreshRecords()
    {
        foreach (var entry in _recent)
        {
            if (entry.RecordId is { } id && RepositoryService.Get(id) is { } record && !Equals(record, entry.View.Record))
            {
                entry.View.UpdateRecord(record);
            }
        }

        RefreshRepositoryHeader();
        if (IsPickerOpen)
        {
            Picker.Load(CurrentRepository, CurrentView?.CurrentBranch);
        }
    }

    /// <summary>
    /// The title bar's button (state dot, name, branch) and the state at the foot of the menu: green clean, the accent with changes, a warning
    /// while a merge / rebase runs or the folder is gone, faint without a repository.
    /// </summary>
    private void RefreshRepositoryHeader()
    {
        if (RepositoryText is null || RepositoryStateText is null)
        {
            return;
        }

        var view = CurrentView;
        string dot;
        string state;
        if (view is null)
        {
            RepositoryText.Text = T("Repository wählen", "Choose repository");
            RepositoryBranch.IsVisible = false;
            dot = "Mat.TextFaint";
            state = T("Kein Repository geöffnet", "No repository open");
        }
        else
        {
            RepositoryText.Text = view.Title;
            var branch = view.CurrentBranch ?? (view.Status?.HeadSha is { Length: >= 7 } sha ? $"({sha[..7]})" : null);
            RepositoryBranchText.Text = branch ?? "";
            RepositoryBranch.IsVisible = branch is not null;
            var status = view.Status;
            var files = view.ChangedFileCount;
            var operation = status is { Operation: not RepositoryOperation.None and not RepositoryOperation.Bisect };
            if (view.HasLoadError || !Directory.Exists(view.Root))
            {
                dot = "Mat.Warning";
                state = T("Ordner nicht lesbar", "Folder not readable");
            }
            else if (operation)
            {
                dot = "Mat.Warning";
                state = status!.Operation switch
                {
                    RepositoryOperation.Merge => T("Merge läuft", "Merge in progress"),
                    RepositoryOperation.Rebase or RepositoryOperation.RebaseInteractive => T("Rebase läuft", "Rebase in progress"),
                    RepositoryOperation.CherryPick => T("Cherry-Pick läuft", "Cherry-pick in progress"),
                    RepositoryOperation.Revert => T("Revert läuft", "Revert in progress"),
                    _ => T("Ein Vorgang läuft", "An operation is in progress"),
                };
            }
            else if (status is null)
            {
                dot = "Mat.TextFaint";
                state = T("Lädt …", "Loading …");
            }
            else
            {
                // the foot says what nothing else says: where the branch stands to its upstream (the number of changes is the menu's and the tab's)
                dot = files > 0 ? "Mat.Accent" : "Mat.Success";
                state = UpstreamText(status);
            }
        }

        RepositoryDotState = dot;
        RepositoryDot.Use(Shape.FillProperty, dot);
        RepositoryStateDot.Use(Shape.FillProperty, dot);
        RepositoryStateText.Text = state;
        var command = Ui.CommandKey.Name;
        ToolTip.SetTip(RepositoryButton, view is null
            ? F("Repository wählen ({0}+O)", "Choose repository ({0}+O)", command)
            : F("{0} · {1}\n{2}\nWechseln: {3}+O", "{0} · {1}\n{2}\nSwitch: {3}+O", view.Title, view.Root, state, command));
        AutomationProperties.SetName(RepositoryButton, view is null ? T("Repository wählen", "Choose repository") : F("Repository {0} – wechseln", "Repository {0} – switch", view.Title));
        ToolTip.SetTip(RepositoryState, IsSidebarCollapsed ? state : view is null ? T("Repository wählen", "Choose repository") : F("{0}\nZum Repository", "{0}\nGo to the repository", state));
        AutomationProperties.SetName(RepositoryState, state);
        if (_repositories.IsValueCreated)
        {
            _repositories.Value.OpenRoot = CurrentRepository;
        }
    }

    /// <summary>"↑1 ↓2 zu origin/main", "Aktuell mit origin/main", "Kein Upstream", "Losgelöster HEAD" – the branch against its upstream.</summary>
    internal static string UpstreamText(WorkingTreeStatus status)
    {
        if (status.Branch is null)
        {
            return T("Losgelöster HEAD", "Detached HEAD");
        }

        if (status.Upstream is not { } upstream)
        {
            return F("{0} · kein Upstream", "{0} · no upstream", status.Branch);
        }

        if (status.Ahead == 0 && status.Behind == 0)
        {
            return F("Aktuell mit {0}", "Up to date with {0}", upstream);
        }

        var parts = new List<string>();
        if (status.Ahead > 0)
        {
            parts.Add($"↑{status.Ahead}");
        }

        if (status.Behind > 0)
        {
            parts.Add($"↓{status.Behind}");
        }

        return F("{0} zu {1}", "{0} vs. {1}", string.Join(' ', parts), upstream);
    }

    /// <summary>A repository whose view is alive: its folder, its view, its record.</summary>
    private sealed record OpenRepositoryEntry(string Root, RepositoryView View, Guid? RecordId);
}
