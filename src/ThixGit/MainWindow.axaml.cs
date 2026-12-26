using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Core.Platform;
using ThixGit.Pages;
using ThixGit.Views;

namespace ThixGit;

/// <summary>
/// The main window (layout 2): the title bar with the open repository in its middle (state dot, name, branch – a click opens the picker,
/// MainWindow.Repositories.cs), the menu (<see cref="MainNav"/>: the open repository's part, then Repositories, Profile, Konten; Einstellungen
/// below a line; the state of the repository and the cloud and the version = About at its foot) and the page. Exactly one repository is open
/// at a time, like a library; the views of the last three stay alive (switching back does not reload). Without a usable git the page "Git
/// einrichten" stands instead of everything. Closing the window only hides it: ThixGit keeps running in the tray / menu bar (with "Anwendung ins
/// Tray minimieren" off it ends: CloseToTrayOrExit). Keys: Ctrl/Cmd+1 … 3 the sections, Ctrl/Cmd+O the picker, Ctrl+Tab the repository used
/// before, Ctrl/Cmd+W closes the repository's tab shown, Ctrl/Cmd+Shift+W the repository, Ctrl+PageUp/PageDown switch its tabs, Ctrl/Cmd+,
/// the settings, +B folds the menu,
/// F5 refresh, Ctrl/Cmd+F the search of a repository.
/// </summary>
public partial class MainWindow : MatWindow
{
    private readonly Lazy<RepositoriesPage> _repositories;
    private readonly Lazy<ProfilesPage> _profiles = new(() => new ProfilesPage());
    private readonly Lazy<AccountsPage> _accounts = new(() => new AccountsPage());
    private readonly Lazy<SettingsPage> _settings = new(() => new SettingsPage());
    private readonly Lazy<AboutPage> _about = new(() => new AboutPage());
    private readonly Lazy<GitSetupPage> _gitSetup;
    private readonly DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly MatNavItem _navRepositories;
    private readonly MatNavItem _navProfiles;
    private readonly MatNavItem _navAccounts;
    private readonly MatNavItem _navSettings;
    private int _recordsRefreshQueued;

    public MainWindow()
    {
        InitializeComponent();
        UseOwnTitleBar();
        var settings = SettingsService.Get();
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;
        ApplyViewSettings(settings);
        _repositories = new Lazy<RepositoriesPage>(() =>
        {
            var page = new RepositoriesPage();
            page.OpenRequested += (_, record) => OpenRepository(record);
            return page;
        });
        _gitSetup = new Lazy<GitSetupPage>(() =>
        {
            var page = new GitSetupPage();
            page.Found += (_, installation) => ApplyGitInstallation(installation);
            return page;
        });

        TitleBar.Logo = Ui.Logo;
        TitleBar.CloseRequested += (_, e) =>
        {
            e.Handled = true;
            CloseToTrayOrExit();
        };

        var command = Ui.CommandKey.Name;
        _navRepositories = new MatNavItem("list", "Repositories", $"{command}+1");
        _navProfiles = new MatNavItem("user-circle", T("Profile", "Profiles"), $"{command}+2");
        _navAccounts = new MatNavItem("key", T("Konten", "Accounts"), $"{command}+3");
        _navSettings = new MatNavItem("settings", T("Einstellungen", "Settings"), $"{command}+,");
        Sidebar.SetItems(_navRepositories, _navProfiles, _navAccounts);
        Sidebar.Settings = _navSettings;
        Sidebar.Version = AppInfo.Version;
        Sidebar.Channel = AppInfo.Channel;
        Sidebar.TitleBar = TitleBar;
        Sidebar.IsFolded = settings.IsSidebarCollapsed;
        Sidebar.FoldShortcut = $"{command}+B";
        Sidebar.ItemInvoked += (_, item) => OnNavInvoked(item);
        Sidebar.AboutRequested += (_, _) => ShowAbout();
        Sidebar.UpdateRequested += (_, _) => ShowAbout();
        Sidebar.FoldChanged += (_, folded) =>
        {
            SettingsService.Remember(current => current with { IsSidebarCollapsed = folded });
            ApplySidebar();
        };
        AddToMenuFoot();
        WirePicker();

        _sizeTimer.Tick += (_, _) =>
        {
            _sizeTimer.Stop();
            if (WindowState == WindowState.Normal)
            {
                SettingsService.Remember(current => current with { WindowWidth = Width, WindowHeight = Height });
            }
        };
        Resized += (_, _) =>
        {
            _sizeTimer.Stop();
            _sizeTimer.Start();
        };

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => LastActivity = DateTime.UtcNow, RoutingStrategies.Tunnel, handledEventsToo: true);
        ActualThemeVariantChanged += (_, _) => RefreshRepositoryHeader();
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        SyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        _graphSettings = GraphSettingsOf(SettingsService.Get());
        SettingsService.Changed += (_, changed) => Ui.Post(() =>
        {
            ApplyViewSettings(changed);
            // the chips of every open graph are built again only when a graph setting changed – not for a remembered width, a switch or
            // the cloud's revision
            var graph = GraphSettingsOf(changed);
            if (graph != _graphSettings)
            {
                _graphSettings = graph;
                foreach (var open in _recent)
                {
                    open.View.ApplyGraphSettings();
                }
            }

            RefreshCloudStatus();
        });
        DataEvents.Changed += (_, _) =>
        {
            // one refresh per burst (a Projektordner's scan adds its repositories one by one, from its thread)
            if (Interlocked.Exchange(ref _recordsRefreshQueued, 1) == 0)
            {
                Ui.Post(() =>
                {
                    Interlocked.Exchange(ref _recordsRefreshQueued, 0);
                    RefreshRecords();
                });
            }
        };
        ApplySidebar();
        ApplyGitInstallation(GitService.Installation);
    }

    private (bool RemoteBranches, bool Tags, bool Stashes, bool AbsoluteDates) _graphSettings;

    private static (bool RemoteBranches, bool Tags, bool Stashes, bool AbsoluteDates) GraphSettingsOf(AppSettings settings) =>
        (settings.GraphShowRemoteBranches, settings.GraphShowTags, settings.GraphShowStashes, settings.UseAbsoluteDates);

    /// <summary>The settings the views read as static hooks: dates of the graph, layout and tab width of the diffs.</summary>
    private static void ApplyViewSettings(AppSettings settings)
    {
        CommitGraphView.UseAbsoluteDates = settings.UseAbsoluteDates;
        DiffPane.DefaultLayout = settings.DiffSideBySide ? DiffLayout.SideBySide : DiffLayout.Unified;
        DiffPane.DefaultTabWidth = settings.DiffTabWidth;
    }

    /// <summary>Set by App when the application ends: then the window really closes.</summary>
    public bool IsExiting { get; set; }

    /// <summary>When the window was last typed or clicked in (a full auto update waits while it is in use).</summary>
    public DateTime LastActivity { get; private set; } = DateTime.MinValue;

    public bool IsSidebarCollapsed => Sidebar.IsFolded;

    public Button SidebarToggle => Sidebar.FoldButton;

    /// <summary>The version at the foot of the menu (<c>Version 1.0.0 · release</c>, SETUP-07): it opens About.</summary>
    public Button VersionButton => Sidebar.VersionButton;

    public TextBlock CloudText { get; private set; } = null!;

    /// <summary>The state of the open repository at the foot of the menu ("Sauber · main", "3 Änderungen", "Merge läuft").</summary>
    public TextBlock RepositoryStateText { get; private set; } = null!;

    public RepositoriesPage RepositoriesPage => _repositories.Value;

    public ProfilesPage ProfilesPage => _profiles.Value;

    public AccountsPage AccountsPage => _accounts.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public GitSetupPage GitSetupPage => _gitSetup.Value;

    /// <summary>No usable git: "Git einrichten" stands instead of the repositories, the other sections are off.</summary>
    public bool IsGitMissing { get; private set; }

    public object? CurrentPage => PageHost.Content;

    /// <summary>The page items of the menu below the repository's part (Repositories, Profile, Konten).</summary>
    public IReadOnlyList<MatNavItem> NavItems => Sidebar.Items;

    /// <summary>The menu (tests: its repository part, folding).</summary>
    public MainNav Nav => Sidebar;

    public MatNavItem RepositoriesNavItem => _navRepositories;

    public MatNavItem ProfilesNavItem => _navProfiles;

    public MatNavItem AccountsNavItem => _navAccounts;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

    private Button RepositoryState { get; set; } = null!;

    private Ellipse RepositoryStateDot { get; set; } = null!;

    public void ToggleSidebar() => Sidebar.IsFolded = !Sidebar.IsFolded;

    /// <summary>Tray, second start, Dock: show the window in front.</summary>
    public void ShowFromTray()
    {
        var wasHidden = !IsVisible;
        TrayBehavior.ApplyDock(windowShown: true);
        Show();
        if (wasHidden && PageHost.Content is IThixGitPage page)
        {
            page.Refresh();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        WindowActivation.BringToFront(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
    }

    public void ShowRepositories()
    {
        if (IsGitMissing)
        {
            Select(_navRepositories, _gitSetup.Value);
            return;
        }

        _repositories.Value.OpenRoot = CurrentRepository;
        Select(_navRepositories, _repositories.Value);
    }

    /// <summary>
    /// The page Repositories on its tab Repositories, a form or a Projektordner's page left (the picker's Hinzufügen / Klonen / Neu / Verwalten:
    /// their results show in that tab).
    /// </summary>
    public void ShowRepositoryList()
    {
        ShowRepositories();
        if (!IsGitMissing)
        {
            _repositories.Value.ShowRepositoryList();
        }
    }

    /// <summary>The repositories a Projektordner brought (the list filtered to it) – a notification "2 neue Repositories in Source".</summary>
    public void ShowFolderRepositories(Guid folderId)
    {
        ShowRepositories();
        if (!IsGitMissing)
        {
            _repositories.Value.ShowFolderRepositories(folderId);
        }
    }

    /// <summary>Whether the window shows the Projektordner (their tab, or this one's page) – then no notification about it is needed.</summary>
    public bool IsShowingFolder(Guid folderId) =>
        IsVisible && _repositories.IsValueCreated && CurrentPage == _repositories.Value && (_repositories.Value.IsFolderFormShown
            ? _repositories.Value.FolderForm.Folder?.Id == folderId
            : _repositories.Value.Tabs.SelectedItem == _repositories.Value.FoldersTab);

    /// <summary>The page of a Projektordner on its tab Repositories – a notification "… gefunden – hinzufügen?"; gone: the tab Projektordner.</summary>
    public void ShowFolder(Guid folderId)
    {
        ShowRepositories();
        if (IsGitMissing)
        {
            return;
        }

        var page = _repositories.Value;
        if (page.IsFolderFormShown && page.FolderForm.Folder?.Id == folderId)
        {
            // its page is shown already (the notice came while the window was in the background): no reload – what was typed stays
            page.FolderForm.ShowLatest();
            page.FolderForm.ShowRepositoriesTab();
        }
        else if (RepositoryFolderService.Get(folderId) is { } folder)
        {
            page.ShowFolderEdit(folder, showRepositories: true);
        }
        else
        {
            _repositories.Value.ShowFolders();
        }
    }

    public void ShowProfiles()
    {
        if (!IsGitMissing)
        {
            Select(_navProfiles, _profiles.Value);
        }
    }

    public void ShowAccounts()
    {
        if (!IsGitMissing)
        {
            Select(_navAccounts, _accounts.Value);
        }
    }

    public void ShowSettings(string? tab = null)
    {
        Select(_navSettings, _settings.Value);
        if (tab is not null)
        {
            _settings.Value.SelectTab(tab);
        }
    }

    public void ShowAbout()
    {
        Sidebar.Select(null);
        CurrentView?.Nav.ClearCurrent();
        PageHost.Content = _about.Value;
    }

    /// <summary>
    /// Whether git is usable (start-up, after "Git einrichten" found or installed it): without it the setup page stands instead of the
    /// repositories and the other sections are off; with it everything is on again and the repository of the last session comes back.
    /// </summary>
    public void ApplyGitInstallation(GitInstallation? installation)
    {
        var wasMissing = IsGitMissing;
        IsGitMissing = installation is null;
        foreach (var item in Sidebar.Items.Where(item => item != _navRepositories))
        {
            item.IsEnabled = !IsGitMissing;
            item.Opacity = IsGitMissing ? 0.4 : 1;
        }

        RepositoryButton.IsEnabled = !IsGitMissing;
        if (Sidebar.RepositoryContent is { } content)
        {
            content.IsEnabled = !IsGitMissing;
            content.Opacity = IsGitMissing ? 0.4 : 1;
        }

        if (IsGitMissing)
        {
            if (PageHost.Content is not (Pages.SettingsPage or Pages.AboutPage))
            {
                ShowRepositories();
            }

            _gitSetup.Value.Refresh();
            return;
        }

        if (!_restored)
        {
            RestoreRepository();
            return;
        }

        if (wasMissing || PageHost.Content is null)
        {
            if (CurrentView is { } view)
            {
                ShowRepositoryView(view);
            }
            else
            {
                ShowRepositories();
            }
        }
    }

    /// <summary>The person closes the window. Not so when ThixGit ends, and when the system logs off or restarts: a window that stays open would refuse that for the whole computer.</summary>
    internal static bool HidesInsteadOfClosing(WindowCloseReason reason, bool isExiting) =>
        !isExiting && reason is not (WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown);

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: ThixGit keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off:
        // then it ends.
        if (HidesInsteadOfClosing(e.CloseReason, IsExiting))
        {
            e.Cancel = true;
            CloseToTrayOrExit();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Raised when closing the window should end ThixGit ("Anwendung ins Tray minimieren" is off); App ends it. Tests listen here instead of
    /// ending the test host.
    /// </summary>
    public event EventHandler? ExitRequested;

    /// <summary>The X and Alt+F4: into the tray when "Anwendung ins Tray minimieren" is on (macOS: out of the Dock as well), else ThixGit ends.</summary>
    public void CloseToTrayOrExit()
    {
        if (!TrayBehavior.MinimizeToTray)
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        Hide();
        TrayBehavior.ApplyDock(windowShown: false);
    }

    private void Select(MatNavItem item, Control page)
    {
        Sidebar.Select(item);
        CurrentView?.Nav.ClearCurrent();
        PageHost.Content = page;
        if (page is IThixGitPage thixGitPage)
        {
            thixGitPage.Refresh();
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        LastActivity = DateTime.UtcNow;
        if (IsPickerOpen)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                ClosePicker();
            }

            return;
        }

        if (e.Key == Key.F5)
        {
            if (PageHost.Content is IThixGitPage page)
            {
                e.Handled = true;
                page.Refresh();
            }

            return;
        }

        // Ctrl+Tab: the repository used before (also on macOS, like a browser's tabs)
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            ShowPreviousRepository();
            return;
        }

        // Ctrl/Cmd+Shift+W: close the open repository
        if (e.Key == Key.W && e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier) && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !IsGitMissing)
        {
            e.Handled = true;
            CloseCurrentRepository();
            return;
        }

        // the tabs of the repository shown: Ctrl/Cmd+W closes one, Ctrl+PageUp / PageDown switch
        if (PageHost.Content is RepositoryView shown && shown.Tabs.HandleKey(e))
        {
            e.Handled = true;
            return;
        }

        if (!e.KeyModifiers.HasFlag(Ui.CommandKey.Modifier))
        {
            return;
        }

        Action? show = e.Key switch
        {
            Key.D1 => ShowRepositories,
            Key.D2 => ShowProfiles,
            Key.D3 => ShowAccounts,
            Key.O when !IsGitMissing => OpenPicker,
            Key.OemComma => () => ShowSettings(),
            Key.B when !e.KeyModifiers.HasFlag(KeyModifiers.Shift) => ToggleSidebar,
            Key.F when PageHost.Content is RepositoryView => () => ((RepositoryView)PageHost.Content!).FocusSearch(),
            _ => null,
        };
        if (show is not null)
        {
            e.Handled = true;
            show();
        }
    }

    private void OnNavInvoked(MatNavItem item)
    {
        if (item == _navSettings)
        {
            ShowSettings();
        }
        else if (item == _navProfiles)
        {
            ShowProfiles();
        }
        else if (item == _navAccounts)
        {
            ShowAccounts();
        }
        else
        {
            ShowRepositories();
        }
    }

    // ---- The foot of the menu ---------------------------------------------------------------------------------------------

    /// <summary>The state of the open repository and of the cloud at the foot of the menu (above the version); a waiting update is the menu's own link.</summary>
    private void AddToMenuFoot()
    {
        RepositoryStateDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        RepositoryStateText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        RepositoryState = FootButton("git", RepositoryStateDot, RepositoryStateText);
        RepositoryState.Click += (_, _) =>
        {
            if (CurrentView is { } view)
            {
                ShowRepositoryView(view);
                if (view.ChangedFileCount > 0)
                {
                    view.ShowChanges();
                }
                else
                {
                    view.ShowHistory();
                }

                view.SyncNav();
            }
            else
            {
                OpenPicker();
            }
        };
        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = FootButton("cloud", CloudDot, CloudText);
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 0, Margin = new Thickness(0, 6, 0, 4), Children = { RepositoryState, CloudStatus } };
    }

    private static Button FootButton(string icon, Ellipse dot, TextBlock text) => new Button
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Padding = new Thickness(8, 0),
        MinHeight = 32,
        Height = 32,
        Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            Children = { new Panel { Children = { new MatIcon { Icon = icon, Size = 18 }, dot } }, text },
        },
    }.Themed("MatButton.Ghost");

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = !folded;
        RepositoryStateText.IsVisible = !folded;
        CloudStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        RepositoryState.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        foreach (var open in _recent)
        {
            open.View.Nav.IsFolded = folded;
        }

        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
        RefreshRepositoryHeader();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => (F("Synchronisiert · {0}", "Synced · {0}", cloud.UserName), "Mat.Success"),
            CloudState.Syncing => (T("Synchronisiere …", "Syncing …"), "Mat.Accent"),
            CloudState.Connecting => (T("Verbinde …", "Connecting …"), "Mat.Accent"),
            CloudState.Offline => (T("Cloud nicht erreichbar", "Cloud not reachable"), "Mat.Warning"),
            CloudState.SignedOut => (T("Abgemeldet – neu anmelden", "Signed out – sign in again"), "Mat.Danger"),
            _ => cloud.IsConnected ? (T("Cloud verbunden", "Cloud connected"), "Mat.Success") : (T("Mit MatCloud verbinden", "Connect to MatCloud"), (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? F("{0} (zuletzt {1:T})", "{0} (last {1:T})", status.Message, last) : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}

/// <summary>A page of the window: shown again (switching to it, F5, back from the tray) it reads what it shows anew.</summary>
public interface IThixGitPage
{
    void Refresh();
}
