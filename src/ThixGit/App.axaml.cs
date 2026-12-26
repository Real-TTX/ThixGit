using System.Net.NetworkInformation;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using TrayIcon = ThixGit.Tray.TrayIcon;

namespace ThixGit;

/// <summary>
/// Start-up and end of ThixGit: the window, the tray, the sync with MatCloud, the updates.
///  - Windows: the published ThixGit.exe is also its setup (RunSetupIfRequested).
///  - The look is MatDesktop's theme with ThixGit's accent (DESK-02).
///  - One instance per user and data folder (MatSingleInstance, DESK-05): a second start opens the window of the first one.
///  - "--autostart" (sign-in) and "--tray" (after an update) start hidden in the tray / menu bar. After an update
///    asked for in the window (or with the window open) the window shows again (UpdateService.TakeShowWindowAfterUpdate).
///  - "Anwendung ins Tray minimieren" off (TrayBehavior): no tray icon, closing the window ends ThixGit, every start shows the window.
/// </summary>
public partial class App : Application
{
    public const string TrayArgument = "--tray";

    /// <summary>
    /// ThixGit's accent (IDENT-01, the sea green of its icon): MatDesktop derives every accent token of light and dark from it –
    /// the one place ThixGit names a colour of its own.
    /// </summary>
    public const string Accent = "#10B094";

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MatSingleInstance? _instance;
    private TrayIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private bool _isExiting;

    /// <summary>The program file; the autostart entry points to it.</summary>
    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ThixGit");

    public static App Instance => (App)Current!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // German or English (the system, or the setting Language): MatDesktop's texts, the windows and the core library follow this one choice.
        ApplyLanguage(LanguageForTests ?? SettingsService.Get().Language);
        // the icon of every window (MatWindow.DefaultIcon): the main window, the dialogs, the setup
        MatTheme.Install(this, new MatThemeOptions(Accent) { Icon = Ui.AppIcon });
        // the menu of the program on macOS (instead of "About Avalonia"): Über ThixGit = the About page, Einstellungen … = the settings page, beenden (⌘Q) = the same end as the tray's "Beenden"
        MatAppMenu.Install(this, "ThixGit",
            about: () => ShowMainWindow(window => window.ShowAbout()),
            settings: () => ShowMainWindow(window => window.ShowSettings()),
            quit: () => _ = RequestExitAsync());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        _desktop = desktop;
        var args = desktop.Args ?? [];

        var selfTest = Array.IndexOf(args, SelfTest.Argument);
        if (selfTest >= 0)
        {
            var report = selfTest + 1 < args.Length ? args[selfTest + 1] : Path.Combine(AppPaths.DataDirectory, "self-test.txt");
            Dispatcher.UIThread.Post(async () => EndProcess(await SelfTest.RunAsync(report)));
            return;
        }

        if (RunSetupIfRequested(args))
        {
            return;
        }

        if (!TakeSingleInstance())
        {
            EndProcess(0);
            return;
        }

        Start(args);
    }

    /// <summary>The main window (null during setup).</summary>
    public MainWindow? MainWindow => _mainWindow;

    /// <summary>The main window is on the screen (not only in the tray).</summary>
    public bool IsMainWindowShown => _mainWindow is { IsVisible: true };

    /// <summary>
    /// Ends the process through the main loop. Shutting down straight from OnFrameworkInitializationCompleted (update,
    /// quiet uninstall, second instance) throws "Dispatcher shut down" because the loop has not started yet.
    /// </summary>
    private void EndProcess(int exitCode) => Dispatcher.UIThread.Post(() => _desktop?.Shutdown(exitCode));

    /// <summary>Installed by MatLauncher: its sign-in at MatCloud goes along (in the background; a cloud that does not answer changes nothing).</summary>
    private async Task ConnectFromLauncherAsync()
    {
        if (await Task.Run(() => SyncService.ConnectFromLauncherAsync()) is { } account)
        {
            Ui.Post(() => _trayIcon?.ShowNotification(T("Mit der MatCloud verbunden", "Connected to MatCloud"),
                F("ThixGit gleicht deine Repository-Liste, Profile und Konten jetzt mit der MatCloud ab (Konto {0}, angemeldet von MatLauncher).",
                    "ThixGit now syncs your repository list, profiles and accounts with MatCloud (account {0}, signed in by MatLauncher).", account)));
        }
    }

    private void Start(string[] args)
    {
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        ReleaseAtExitOf(_desktop!);
        UiWatchdog.Start();
        Log.Info($"ThixGit {AppInfo.Version} starting on {UpdateService.PlatformKey} ({string.Join(' ', args)})");

        ApplyTheme(SettingsService.Get().Theme);
        SettingsService.Changed += (_, settings) => Ui.Post(() => ApplyTheme(settings.Theme));

        _mainWindow = new MainWindow();
        _mainWindow.ExitRequested += (_, _) => Dispatcher.UIThread.Post(() => ExitApplication());
        _trayIcon = new TrayIcon(this);
        // "Anwendung ins Tray minimieren": the icon only while it is on (Einstellungen › Allgemein changes it at once)
        TrayBehavior.ApplyTrayIcon();
        SettingsService.Changed += (_, _) => Ui.Post(TrayBehavior.ApplyTrayIcon);

        SyncService.Start();
        _ = ConnectFromLauncherAsync();
        StartGitServices();

        // After an update asked for in the window (or with the window open) the window comes back, even though the restart says "--tray".
        // Without the tray a start in the background would leave nothing to see: then the window shows.
        var startHidden = (args.Contains(TrayArgument) || args.Contains(AutostartService.StartupArgument)) && !UpdateService.TakeShowWindowAfterUpdate()
                          && TrayBehavior.MinimizeToTray;
        if (!startHidden)
        {
            _mainWindow.ShowFromTray();
        }

        // Crashed or hung last time: say so, with the report.
        Dispatcher.UIThread.Post(() => Dialogs.ProblemReportDialog.ShowUnseen(), DispatcherPriority.Background);

        // macOS: opening the app again (Finder, Spotlight, Dock) shows the window.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, activation) =>
            {
                if (activation.Kind == ActivationKind.Reopen)
                {
                    ShowMainWindow();
                }
            };
        }

        UpdateCoordinator.Checked += (_, result) =>
        {
            _trayIcon?.SetUpdateAvailable(result.IsUpdateAvailable);
            if (result is { IsUpdateAvailable: true, Manifest: { } manifest } && (!SettingsService.Get().InstallUpdatesAutomatically || !UpdateService.MayInstallAutomatically(manifest)))
            {
                _trayIcon?.ShowNotification(T("Update verfügbar", "Update available"),
                    F("ThixGit {0} kann installiert werden (Einstellungen › Updates).", "ThixGit {0} can be installed (Settings › Updates).", manifest.Version));
            }
        };
        UpdateCoordinator.Start();

        // After sleep, a network change or a new Wi-Fi the cloud is asked at once.
        NetworkChange.NetworkAvailabilityChanged += (_, availability) =>
        {
            if (availability.IsAvailable)
            {
                SyncService.Kick();
            }
        };
        NetworkChange.NetworkAddressChanged += (_, _) => SyncService.Kick();

        SyncService.StatusChanged += (_, status) =>
        {
            if (status.State == CloudState.SignedOut)
            {
                Ui.Post(() => _trayIcon?.ShowNotification("MatCloud", status.Message, isWarning: true));
            }
        };
    }

    /// <summary>
    /// The askpass pipe (git asks ThixGit for credentials: GIT_ASKPASS = this executable, CredentialService) and the auto fetch. Only the real
    /// program (ThixGit.exe / the app bundle's ThixGit) – never a test host, which is no askpass program.
    /// </summary>
    private void StartGitServices()
    {
        var isThixGit = IsThixGitProcess(Environment.ProcessPath);
        if (isThixGit)
        {
            CredentialService.Start(Environment.ProcessPath!);
        }

        // git asks and no account answers: the dialog, on the UI thread (over the window, or alone while ThixGit is in the tray)
        CredentialService.PromptRequested = Dialogs.CredentialDialog.AskAsync;
        AutoFetchService.NewCommitsOnUpstream += (_, change) => Ui.Post(() => NotifyNewCommits(change.Root, change.Branch, change.NewCommits));
        AutoFetchService.Start();

        // the Projektordner: a watcher per folder and a scan of all now and every 15 minutes – only the real program, like the askpass pipe
        // (a test host or the snapshot never scans folders in the background); what a background scan found is told once (FolderScanNotifier)
        var folderNotifier = new FolderScanNotifier(
            folderId => _mainWindow is { IsActive: true } window && window.IsShowingFolder(folderId),
            notice => Notify(notice.Title, notice.Text, navigate: notice.Target == FolderNoticeTarget.Folder
                ? window => window.ShowFolder(notice.FolderId)
                : window => window.ShowFolderRepositories(notice.FolderId)));
        RepositoryFolderService.Scanned += (_, result) => Ui.Post(() => folderNotifier.Handle(result));
        if (isThixGit)
        {
            RepositoryFolderService.Start();
        }
    }

    /// <summary>Whether <paramref name="executable"/> is ThixGit itself (ThixGit.exe, the app bundle's ThixGit) – never a test host.</summary>
    internal static bool IsThixGitProcess(string? executable) =>
        executable is { Length: > 0 } && Path.GetFileNameWithoutExtension(executable).Equals(AppInfo.ProductName, StringComparison.OrdinalIgnoreCase);

    /// <summary>"3 neue Commits auf origin/main" – a click opens the repository's tab.</summary>
    private void NotifyNewCommits(string root, string branch, int count)
    {
        var record = RepositoryService.FindByPath(root);
        var name = record?.Name ?? Path.GetFileName(root.TrimEnd('/', '\\'));
        Notify($"{name} – ThixGit", count == 1 ? F("1 neuer Commit auf {0}", "1 new commit on {0}", branch) : F("{0} neue Commits auf {1}", "{0} new commits on {1}", count, branch),
            navigate: window => window.OpenRepository(root, record));
    }

    /// <summary>"Beenden" from the tray or the menu.</summary>
    public Task RequestExitAsync()
    {
        ExitApplication();
        return Task.CompletedTask;
    }

    /// <summary>A notification of ThixGit (a click opens the window).</summary>
    public void Notify(string title, string text, bool isWarning = false, Action<MainWindow>? navigate = null) =>
        _trayIcon?.ShowNotification(title, text, isWarning, navigate);

    /// <summary>Opens the main window (tray, second start, Dock) and optionally navigates.</summary>
    public void ShowMainWindow(Action<MainWindow>? navigate = null)
    {
        if (_mainWindow is null || _isExiting)
        {
            return;
        }

        _mainWindow.ShowFromTray();
        navigate?.Invoke(_mainWindow);
    }

    /// <summary>The setting "Erscheinungsbild": Wie das System, Hell, Dunkel (DESK-02).</summary>
    public static void ApplyTheme(ThemeChoice theme) => MatTheme.SetAppearance(theme switch
    {
        ThemeChoice.Light => MatAppearance.Light,
        ThemeChoice.Dark => MatAppearance.Dark,
        _ => MatAppearance.System,
    });

    /// <summary>The language the tests run in, whatever the system and the settings say (set before the test app starts; else an English runner of CI starts the app in English).</summary>
    internal static string? LanguageForTests { get; set; }

    /// <summary>Sets the language of the process (null = the system); at the start, and in the tests and the snapshots.</summary>
    public static string ApplyLanguage(string? setting) => MatLanguage.Apply(setting);

    /// <summary>"Jetzt neu starten" of the setting Language: a new process waits for this one, which ends as Beenden does.</summary>
    public void Restart()
    {
        if (MatRestart.Start())
        {
            ExitApplication();
        }
    }

    /// <summary>
    /// Ends the application (<paramref name="forUpdate"/>: the update of the window or the automatic one, the setup that asks a running
    /// ThixGit to end). The sync ends, the store is closed.
    /// </summary>
    public void ExitApplication(bool forUpdate = false)
    {
        if (_isExiting)
        {
            return;
        }

        Release(forUpdate);
        _desktop?.Shutdown(0);
    }

    /// <summary>Logging off, a restart of the computer and "Beenden" in the Dock end ThixGit without <see cref="ExitApplication"/>: what it holds goes there too.</summary>
    internal void ReleaseAtExitOf(IControlledApplicationLifetime lifetime) => lifetime.Exit += (_, _) => Release();

    private void Release(bool forUpdate = false)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        UiWatchdog.Stop();
        Log.Info(forUpdate ? "ThixGit exiting for an update" : "ThixGit exiting");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Step(string name, Action action)
        {
            var started = watch.ElapsedMilliseconds;
            action();
            if (watch.ElapsedMilliseconds - started > 300)
            {
                Log.Warning($"Exit step {name} took {watch.ElapsedMilliseconds - started} ms");
            }
        }

        Step("sync", SyncService.Stop);
        Step("auto fetch", AutoFetchService.Stop);
        Step("project folders", RepositoryFolderService.Stop);
        Step("askpass", CredentialService.Stop);
        Step("tray icon", () => _trayIcon?.Dispose());
        if (_mainWindow is not null)
        {
            _mainWindow.IsExiting = true;
            Step("main window", _mainWindow.Close);
        }

        Step("database", ThixGitStore.Close);
        _instance?.Dispose();
        Log.Info($"ThixGit ended after {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// The command line of SETUP-05 with the install options of SETUP-08 (InstallerOptions; a wrong value: exit code 2).
    /// Windows: the published ThixGit.exe is its own setup (InstallService):
    ///  - "--uninstall" (from "Installierte Apps"): the uninstall assistant, or silently with "--quiet".
    ///  - "--quiet [options]" (MatLauncher, ThixInstall, an administrator): installs without a window; "--start" starts it in the tray.
    ///  - "--update [options]" (downloaded by the update check): installs itself silently and starts the installed ThixGit in the tray.
    ///  - started anywhere else than the program folder (e.g. from Downloads): the setup assistant.
    /// Both systems: "--configure [options]" applies the options to the installed ThixGit and ends (macOS: MatLauncher calls
    /// it after it copied the bundle). A development build (not single-file) runs as the application otherwise.
    /// </summary>
    private bool RunSetupIfRequested(string[] args)
    {
        SetupRequest request;
        try
        {
            request = InstallerOptions.Parse(args);
        }
        catch (BusinessException exception)
        {
            Log.Warning($"Setup arguments refused: {exception.Message}");
            Console.Error.WriteLine(exception.Message);
            EndProcess(2);
            return true;
        }

        if (request.Action == SetupAction.Configure)
        {
            var executable = OperatingSystem.IsWindows() && File.Exists(InstallService.InstalledExecutable) ? InstallService.InstalledExecutable : ExecutablePath;
            InstallerOptions.Apply(request.Choices, executable, Log.Info);
            EndProcess(0);
            return true;
        }

        return OperatingSystem.IsWindows() && RunWindowsSetup(request);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private bool RunWindowsSetup(SetupRequest request)
    {
        if (request.Action == SetupAction.Uninstall)
        {
            if (request.Quiet)
            {
                if (InstallService.Uninstall(deleteUserData: false, Log.Info))
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
                return true;
            }

            Setup.ThixGitSetup.Run(isUninstall: true, removeProgramFolder =>
            {
                if (removeProgramFolder)
                {
                    InstallService.ScheduleProgramFolderRemoval();
                }

                EndProcess(0);
            });
            return true;
        }

        if (request.Action is SetupAction.Install or SetupAction.Update)
        {
            var exitCode = 0;
            try
            {
                InstallService.Install(ExecutablePath, request.Choices, Log.Info);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
                                                  or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
            {
                Log.Error(request.Action == SetupAction.Update ? "Update failed" : "Quiet install failed", exception);
                Console.Error.WriteLine(exception.Message);
                exitCode = 1;
            }

            // an update starts ThixGit again in the tray; a quiet install only with "--start"
            if ((request.Action == SetupAction.Update || request.Start) && File.Exists(InstallService.InstalledExecutable))
            {
                InstallService.StartInstalled(TrayArgument);
            }

            EndProcess(exitCode);
            return true;
        }

#if SINGLE_FILE
        const bool isPublishedBuild = true;
#else
        const bool isPublishedBuild = false;
#endif
        if (isPublishedBuild && !InstallService.IsInstalledExecutable(ExecutablePath))
        {
            Setup.ThixGitSetup.Run(isUninstall: false, _ => EndProcess(0));
            return true;
        }

        return false;
    }

    /// <summary>
    /// One instance per user and data folder (MatSingleInstance, DESK-05: a named mutex and a pipe, on macOS a lock file
    /// and a socket): a second start hands its arguments to the first one, which shows its window, and ends. A development
    /// run with its own THIXGIT_DATA_DIR does not meet the installed one. On Windows the setup may also ask the running
    /// instance to end (ListenForExitSignal).
    /// </summary>
    private bool TakeSingleInstance()
    {
        _instance = new MatSingleInstance(AppInfo.ProductName, AppPaths.HasOverride ? AppPaths.DataDirectory : null);
        _instance.SecondStart += (_, _) => Ui.Post(() => ShowMainWindow());
        if (!_instance.TryClaim(_desktop?.Args ?? []))
        {
            Log.Info("ThixGit runs already: its window was asked to show");
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            ListenForExitSignal();
        }

        return true;
    }

    /// <summary>
    /// The setup asks a running ThixGit to end (install, update, uninstall); an update starts ThixGit again afterwards.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void ListenForExitSignal()
    {
        if (AppPaths.HasOverride)
        {
            return; // a development run with its own data folder is none of the setup's business
        }

        var exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstallService.ExitSignalName);
        var listener = new Thread(() =>
        {
            exitSignal.WaitOne();
            Ui.Post(() =>
            {
                Log.Info("Setup asked ThixGit to end");
                ExitApplication(forUpdate: true);
            });
        })
        {
            IsBackground = true,
            Name = "ThixGit exit signal listener",
        };
        listener.Start();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled error", e.Exception);
        e.Handled = true;
        if (e.Exception is BusinessException business)
        {
            _trayIcon?.ShowNotification("ThixGit", business.Message, isWarning: true);
            return;
        }

        _trayIcon?.ShowNotification(T("Unerwarteter Fehler", "Unexpected error"),
            F("{0} – Details im Protokoll ({1}).", "{0} – details in the log ({1}).", e.Exception.Message, AppPaths.LogDirectory), isWarning: true);
    }
}
