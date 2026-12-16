using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;

namespace ThixGit.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of
/// every Mat tray – "ThixGit 1.0.0", the state in words, "ThixGit öffnen", "Einstellungen …", "Log-Ordner öffnen", "Update installieren …"
/// while one waits, "Beenden" – and ThixGit's own items after "öffnen": the repositories opened last (a click opens their tab), "Alle abrufen"
/// (one round of the auto fetch now) and "Auto-Fetch pausieren" / "fortsetzen".
/// The state is the dot of the icon: ready green, the cloud signed out or unreachable amber.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private bool _updateAvailable;
    private int _refreshPosted;

    public TrayIcon(App app)
    {
        _app = app;
        _menu = new MatTrayMenu(AppInfo.ProductName, AppInfo.Version, () => _ = _app.RequestExitAsync())
        {
            Open = () => _app.ShowMainWindow(),
            Settings = () => _app.ShowMainWindow(window => window.ShowSettings()),
            LogFolder = () => Ui.OpenExternal(AppPaths.LogDirectory),
        };
        Update();
        _tray = new MatTray(app, _menu, Mark());
        _tray.MenuOpening += (_, _) => Update();
        SyncService.StatusChanged += OnSyncStatus;
        DataEvents.Changed += OnDataChanged;
    }

    /// <summary>The model of the menu (MatTray builds the menu from it).</summary>
    public MatTrayMenu Menu => _menu;

    /// <summary>The state of the tray: ready (green), the cloud signed out or not reachable (amber).</summary>
    public static MatState State => SyncService.Status.State is CloudState.SignedOut or CloudState.Offline ? MatState.Waiting : MatState.Running;

    /// <summary>The mark the tray icons are drawn from: the logo on Windows, the template image (black on transparent) on macOS.</summary>
    public static Bitmap Mark(bool? template = null) =>
        new(AssetLoader.Open(new Uri((template ?? OperatingSystem.IsMacOS()) ? "avares://ThixGit/Assets/tray-macos.png" : "avares://ThixGit/Assets/logo-64.png")));

    public void SetUpdateAvailable(bool available)
    {
        _updateAvailable = available;
        Refresh();
    }

    /// <summary>A notification of ThixGit's own (TRAY-04); a click opens the window.</summary>
    public void ShowNotification(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        MatNotification.Show(title, text, isWarning, () => _app.ShowMainWindow(navigate));

    public void Dispose()
    {
        SyncService.StatusChanged -= OnSyncStatus;
        DataEvents.Changed -= OnDataChanged;
        _tray.Dispose();
    }

    private void OnSyncStatus(object? sender, SyncStatus status) => PostRefresh();

    private void OnDataChanged(object? sender, DataChange change) => PostRefresh();

    /// <summary>Something changed (any thread): the menu and the icon follow, once for many changes in a row.</summary>
    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPosted, 1) == 1)
        {
            return;
        }

        Ui.Post(() =>
        {
            Interlocked.Exchange(ref _refreshPosted, 0);
            Refresh();
        });
    }

    private void Refresh()
    {
        Update();
        _tray.Refresh();
    }

    /// <summary>The model: the state and whether an update waits.</summary>
    private void Update()
    {
        var status = SyncService.Status;
        _menu.State = State;
        _menu.TooltipText = status.State is CloudState.SignedOut or CloudState.Offline ? status.Message : T("Bereit", "Ready");
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();

        // the repositories opened last (on this computer): a click opens the window with that repository's tab
        foreach (var record in RecentRepositories())
        {
            var shown = record;
            _menu.AddOwn(record.Name, () => _app.ShowMainWindow(window => window.OpenRepository(shown)));
        }

        _menu.AddOwnSeparator();
        _menu.AddOwn(IsFetching ? T("Rufe ab …", "Fetching …") : T("Alle abrufen", "Fetch all"), AccessPolicy.IsNetworkDisabled || IsFetching ? null : () => _ = FetchAllAsync());
        _menu.AddOwn(AutoFetchService.IsPaused ? T("Auto-Fetch fortsetzen", "Resume auto-fetch") : T("Auto-Fetch pausieren", "Pause auto-fetch"), ToggleAutoFetch);
    }

    /// <summary>"Alle abrufen" runs right now (tests).</summary>
    public bool IsFetching { get; private set; }

    /// <summary>The repositories of the tray menu: on this computer, opened last first, at most <see cref="RecentCount"/>.</summary>
    public static IReadOnlyList<Core.Models.RepositoryRecord> RecentRepositories() => RepositoryService.List()
        .Where(record => record.LastOpened is not null && RepositoryService.ExistsHere(record))
        .OrderByDescending(record => record.LastOpened)
        .Take(RecentCount)
        .ToList();

    public const int RecentCount = 5;

    /// <summary>"Auto-Fetch pausieren" / "fortsetzen".</summary>
    public void ToggleAutoFetch()
    {
        AutoFetchService.IsPaused = !AutoFetchService.IsPaused;
        Refresh();
    }

    /// <summary>The notification after "Alle abrufen": what the round did, or why it did nothing.</summary>
    internal static string FetchAllText(AutoFetchRound round)
    {
        if (round.NetworkDisabled)
        {
            return T("Das Netzwerk ist per Richtlinie ausgeschaltet – es wurde nichts abgerufen.", "The network is turned off by policy – nothing was fetched.");
        }

        if (round.AlreadyRunning)
        {
            return T("Es wird gerade schon abgerufen – gleich sind das geöffnete Repository und die zuletzt benutzten auf dem neuesten Stand.",
                "A fetch is already running – the open repository and the ones used last will be up to date in a moment.");
        }

        if (round.Repositories == 0)
        {
            return T("Kein offenes Repository zum Abrufen – öffne eins in ThixGit.", "No open repository to fetch – open one in ThixGit.");
        }

        static string Repositories(int count) => count == 1 ? T("1 Repository", "1 repository") : F("{0} Repositories", "{0} repositories", count);
        var parts = new List<string>();
        if (round.Fetched > 0 || (round.Failed == 0 && round.Skipped == 0))
        {
            parts.Add(F("{0} abgerufen", "{0} fetched", Repositories(round.Fetched)));
        }

        if (round.Failed > 0)
        {
            parts.Add(F("{0} fehlgeschlagen (Details im Protokoll)", "{0} failed (details in the log)", Repositories(round.Failed)));
        }

        if (round.Skipped > 0)
        {
            parts.Add(F("{0} übersprungen (kein Remote, oder gerade ein Vorgang)", "{0} skipped (no remote, or an operation in progress)", Repositories(round.Skipped)));
        }

        return string.Join(", ", parts) + ".";
    }

    /// <summary>"Alle abrufen": one round of the auto fetch now (the watched repositories); a notification says how it went.</summary>
    public async Task FetchAllAsync()
    {
        if (IsFetching)
        {
            return;
        }

        IsFetching = true;
        Refresh();
        try
        {
            // the person asked: runs even while the auto fetch is paused – without touching the pause (it may be toggled meanwhile)
            var round = await AutoFetchService.FetchAllAsync();
            ShowNotification(T("Abgerufen", "Fetched"), FetchAllText(round));
        }
        finally
        {
            IsFetching = false;
            Refresh();
        }
    }
}
