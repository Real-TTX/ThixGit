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
/// The main window: the menu (Repositories, one entry per open repository, Profile, Konten; Einstellungen below a line; the cloud state and the
/// version = About at its foot) and the page. An open repository is a <see cref="RepositoryView"/> kept alive while its tab is open (switching
/// does not reload it; MainWindow.Repositories.cs). Without a usable git the page "Git einrichten" stands instead of everything. Closing the
/// window only hides it: ThixGit keeps running in the tray / menu bar (with "Anwendung ins Tray minimieren" off it ends: CloseToTrayOrExit).
/// Keys: Ctrl/Cmd+1 … 3 the sections, Ctrl/Cmd+W closes the repository tab, Ctrl+Tab the next tab, Ctrl/Cmd+, the settings, +B folds the menu,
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
        _navRepositories = new MatNavItem("git", "Repositories", $"{command}+1");
        _navProfiles = new MatNavItem("user-circle", "Profile", $"{command}+2");
        _navAccounts = new MatNavItem("key", "Konten", $"{command}+3");
        _navSettings = new MatNavItem("settings", "Einstellungen", $"{command}+,");
        RebuildNav();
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
        ActualThemeVariantChanged += (_, _) => RefreshTabs();
        UpdateCoordinator.Checked += (_, _) => Ui.Post(ApplySidebar);
        SyncService.StatusChanged += (_, _) => Ui.Post(RefreshCloudStatus);
        _graphSettings = GraphSettingsOf(SettingsService.Get());
        SettingsService.Changed += (_, changed) => Ui.Post(() =>
        {
            ApplyViewSettings(changed);
            // the chips of every open graph are built again only when a graph setting changed – not for a remembered column width, a tab
            // switch or the cloud's revision
            var graph = GraphSettingsOf(changed);
            if (graph != _graphSettings)
            {
                _graphSettings = graph;
                foreach (var tab in _tabs)
                {
                    tab.View.ApplyGraphSettings();
                }
            }

            RefreshCloudStatus();
        });
        DataEvents.Changed += (_, _) => Ui.Post(RefreshTabs);
        ApplySidebar();
        ApplyGitInstallation(GitService.Installation);
    }

    private (bool RemoteBranches, bool Tags, bool Stashes, bool AbsoluteDates) _graphSettings;

    private static (bool RemoteBranches, bool Tags, bool Stashes, bool AbsoluteDates) GraphSettingsOf(AppSettings settings) =>
        (settings.GraphShowRemoteBranches, settings.GraphShowTags, settings.GraphShowStashes, settings.UseAbsoluteDates);

    /// <summary>The settings the views read as static hooks: dates of the graph, layout and tab width of new diff panes.</summary>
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

    public RepositoriesPage RepositoriesPage => _repositories.Value;

    public ProfilesPage ProfilesPage => _profiles.Value;

    public AccountsPage AccountsPage => _accounts.Value;

    public SettingsPage SettingsPage => _settings.Value;

    public GitSetupPage GitSetupPage => _gitSetup.Value;

    /// <summary>No usable git: "Git einrichten" stands instead of the repositories, the other sections are off.</summary>
    public bool IsGitMissing { get; private set; }

    public object? CurrentPage => PageHost.Content;

    /// <summary>The items of the menu above the line, in their order (tests).</summary>
    public IReadOnlyList<MatNavItem> NavItems => Sidebar.Items;

    public MatNavItem RepositoriesNavItem => _navRepositories;

    public MatNavItem ProfilesNavItem => _navProfiles;

    public MatNavItem AccountsNavItem => _navAccounts;

    private Button CloudStatus { get; set; } = null!;

    private Ellipse CloudDot { get; set; } = null!;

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

        Select(_navRepositories, _repositories.Value);
        RememberTabs();
    }

    public void ShowProfiles()
    {
        if (!IsGitMissing)
        {
            Select(_navProfiles, _profiles.Value);
            RememberTabs();
        }
    }

    public void ShowAccounts()
    {
        if (!IsGitMissing)
        {
            Select(_navAccounts, _accounts.Value);
            RememberTabs();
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
        PageHost.Content = _about.Value;
    }

    /// <summary>
    /// Whether git is usable (start-up, after "Git einrichten" found or installed it): without it the setup page stands instead of the
    /// repositories and the other sections are off; with it everything is on again and the tabs of the last session come back.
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
            RestoreTabs();
            return;
        }

        if (wasMissing || PageHost.Content is null)
        {
            ShowRepositories();
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // The X (and Alt+F4) only hides: ThixGit keeps running in the tray / menu bar – unless "Anwendung ins Tray minimieren" is off:
        // then it ends.
        if (!IsExiting)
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
        PageHost.Content = page;
        if (page is IThixGitPage thixGitPage)
        {
            thixGitPage.Refresh();
        }
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        LastActivity = DateTime.UtcNow;
        if (e.Key == Key.F5)
        {
            if (PageHost.Content is IThixGitPage page)
            {
                e.Handled = true;
                page.Refresh();
            }
            else if (PageHost.Content is RepositoryView view)
            {
                e.Handled = true;
                _ = view.RefreshAsync();
            }

            return;
        }

        // Ctrl+Tab / Ctrl+Shift+Tab: the next / previous repository tab (also on macOS, like a browser)
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _tabs.Count > 0)
        {
            e.Handled = true;
            ShowNeighbourTab(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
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
            Key.OemComma => () => ShowSettings(),
            Key.B when !e.KeyModifiers.HasFlag(KeyModifiers.Shift) => ToggleSidebar,
            Key.W when CurrentTab is not null => () => CloseRepository(CurrentTab!.Root),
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
        else if (_tabs.FirstOrDefault(tab => tab.Item == item) is { } tab)
        {
            ShowTab(tab);
        }
        else
        {
            ShowRepositories();
        }
    }

    /// <summary>The menu: Repositories, the open repositories in tab order, Profile, Konten.</summary>
    private void RebuildNav()
    {
        var current = Sidebar.Current;
        Sidebar.Items.Clear();
        Sidebar.Items.Add(_navRepositories);
        Sidebar.Items.AddRange(_tabs.Select(tab => tab.Item));
        Sidebar.Items.Add(_navProfiles);
        Sidebar.Items.Add(_navAccounts);
        Sidebar.Select(current);
    }

    // ---- The foot of the menu ---------------------------------------------------------------------------------------------

    /// <summary>The cloud state at the foot of the menu (above the version); a waiting update is MatNav's own link.</summary>
    private void AddToMenuFoot()
    {
        CloudDot = new Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -1) };
        CloudText = new TextBlock { FontSize = MatTokens.Type.FsSm, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        CloudStatus = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children = { new Panel { Children = { new MatIcon { Icon = "cloud", Size = 18 }, CloudDot } }, CloudText },
            },
        }.Themed("MatButton.Ghost");
        CloudStatus.Click += (_, _) => ShowSettings(SettingsPage.CloudTab);
        Sidebar.Foot = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 10), Children = { CloudStatus } };
    }

    private void ApplySidebar()
    {
        var folded = IsSidebarCollapsed;
        CloudText.IsVisible = !folded;
        CloudStatus.HorizontalContentAlignment = folded ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Sidebar.UpdateVersion = UpdateService.LastResult is { IsUpdateAvailable: true, Manifest: { } manifest } ? manifest.Version : null;
        RefreshCloudStatus();
        RefreshTabs();
    }

    private void RefreshCloudStatus()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        (CloudText.Text, var dot) = status.State switch
        {
            CloudState.Online => ($"Synchronisiert · {cloud.UserName}", "Mat.Success"),
            CloudState.Syncing => ("Synchronisiere …", "Mat.Accent"),
            CloudState.Connecting => ("Verbinde …", "Mat.Accent"),
            CloudState.Offline => ("Cloud nicht erreichbar", "Mat.Warning"),
            CloudState.SignedOut => ("Abgemeldet – neu anmelden", "Mat.Danger"),
            _ => cloud.IsConnected ? ("Cloud verbunden", "Mat.Success") : ("Mit MatCloud verbinden", (string?)null),
        };
        CloudDot.IsVisible = dot is not null;
        if (dot is not null)
        {
            CloudDot.Use(Shape.FillProperty, dot);
        }

        var tip = status.LastSync is { } last ? $"{status.Message} (zuletzt {last:HH:mm:ss})" : status.Message;
        ToolTip.SetTip(CloudStatus, IsSidebarCollapsed ? $"{CloudText.Text}\n{tip}" : tip);
        AutomationProperties.SetName(CloudStatus, CloudText.Text);
    }
}

/// <summary>A page of the window: shown again (switching to it, F5, back from the tray) it reads what it shows anew.</summary>
public interface IThixGitPage
{
    void Refresh();
}
