using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;

namespace ThixGit.Tray;

/// <summary>
/// The icon in the notification area (Windows) or the menu bar (macOS), with MatDesktop's tray (TRAY-01 … TRAY-04): the menu in the order of
/// every Mat tray – "ThixGit 1.0.0", the state in words, "ThixGit öffnen", "Einstellungen …", "Log-Ordner öffnen", "Update installieren …"
/// while one waits, "Beenden". ThixGit's own items (the recent repositories, "Alle abrufen", pausing the auto fetch) come with the git step.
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
        _tray.Dispose();
    }

    private void OnSyncStatus(object? sender, SyncStatus status) => PostRefresh();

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
        _menu.TooltipText = status.State is CloudState.SignedOut or CloudState.Offline ? status.Message : "Bereit";
        _menu.InstallUpdate = _updateAvailable ? () => _app.ShowMainWindow(window => window.ShowSettings(Pages.SettingsPage.UpdatesTab)) : null;
        _menu.ClearOwn();
    }
}
