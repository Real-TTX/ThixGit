using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatCloud.Contract;
using MatDesktop;
using ThixGit.Core.Business;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit;

/// <summary>
/// "ThixGit --snapshot &lt;folder&gt;": draws the windows of ThixGit into PNG files without a screen (Avalonia headless
/// with Skia, the real windows, themes and fonts of the machine), in light and dark, at 1x and their natural size – the
/// pictures of the design system and of docs/images, in MatDesktop's look. It works in a temporary data folder (Program sets it) with a pinned
/// clock, version 1.0.0 on the release channel and a fixed computer name: no git, tray icon, registry value, network or update check is touched.
/// </summary>
internal static partial class Snapshot
{
    public const string Argument = "--snapshot";

    /// <summary>"--language en" draws the pictures in English (German without it).</summary>
    public const string LanguageArgument = "--language";

    /// <summary>The tests' look at every window right before it is drawn into its picture (LanguageTests: no German text in English).</summary>
    internal static Action<TopLevel, string>? DrawnForTests { get; set; }

    /// <summary>The tests' look at the sample once it is registered (LanguageTests collects its words as data).</summary>
    internal static Action<SampleRepositories>? SampleForTests { get; set; }

    /// <summary>What every picture shows as version, channel and computer.</summary>
    public const string Version = "1.0.0";

    public const string Channel = "release";

    public const string MachineName = "ANNA-PC";

    /// <summary>"Now" in every picture (local time): Monday, 30 November 2026, 14:32.</summary>
    public static readonly DateTimeOffset Moment = new(new DateTime(2026, 11, 30, 14, 32, 0, DateTimeKind.Local));

    private const string ProgramFolder = @"C:\Users\Anna\AppData\Local\Programs\ThixGit";
    private const string DataFolder = @"C:\Users\Anna\AppData\Local\ThixGit";
    private const string CloudAddress = "https://cloud.example.com";

    private static readonly string[] Themes = ["light", "dark"];

    private static readonly string[] ThemedPictures =
    [
        "setup-welcome", "setup-options", "setup-progress", "setup-finish", "setup-update", "setup-uninstall",
        "main-repositories", "main-no-repository", "main-repository", "main-repository-changes", "main-repository-wip", "main-repository-tabs",
        "main-repository-pull", "main-repository-history", "main-repository-clean", "main-repository-picker", "main-repository-search", "main-profiles", "main-accounts", "main-settings", "main-git", "main-appearance", "main-cloud", "main-cloud-code",
        "main-updates", "main-advanced", "main-about", "main-folded", "dialog-confirm", "toast", "graph-demo",
        "main-repository-general", "main-repository-remote", "main-repository-profile", "main-profile-form", "main-profile-signing",
        "main-account-github", "main-account-github-access", "main-account-gitea", "main-git-setup",
        "main-folders", "main-folder-general", "main-folder-scan", "main-folder-repositories",
        "dialog-clone", "dialog-clone-account", "dialog-init", "dialog-credential",
    ];

    /// <summary>
    /// Every file a snapshot writes (the tray icons are the same in both themes). Computed on each call: the lists of the partial files
    /// (repository view, diff) must not depend on the order of static initialisers across files.
    /// </summary>
    public static IReadOnlyList<string> FileNames =>
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        .. RepositoryViewFileNames,
        .. DiffFileNames,
        "tray-icon-windows.png", "tray-icon-macos.png",
    ];

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: ThixGit {Argument} <folder> [{LanguageArgument} de|en]");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        var language = Array.IndexOf(args, LanguageArgument) is var at and >= 0 && at + 1 < args.Length ? MatDesktop.MatLanguage.Normalize(args[at + 1]) ?? MatDesktop.MatLanguage.German : MatDesktop.MatLanguage.German;
        App.ApplyLanguage(language);

        int exitCode;
        try
        {
            var report = Render(folder);
            foreach (var file in report.Written)
            {
                Console.WriteLine($"written  {Path.Combine(folder, file)}");
            }

            foreach (var (file, reason) in report.Skipped)
            {
                Console.WriteLine($"skipped  {file}: {reason}");
            }

            exitCode = report.Written.Count + report.Skipped.Count == FileNames.Count ? 0 : 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Snapshot failed: {exception}");
            exitCode = 1;
        }

        // The temporary data folder goes again.
        ThixGitStore.Close();
        try
        {
            Directory.Delete(AppPaths.DataDirectory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return exitCode;
    }

    /// <summary>
    /// Draws every picture into <paramref name="folder"/> (Avalonia must run headless, the data folder must be a fresh
    /// one: the command and the UI tests take care of both). Existing files of the same names are replaced.
    /// </summary>
    public static SnapshotReport Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new SnapshotReport();
        var previousTheme = Application.Current!.RequestedThemeVariant;
        using (Isolate())
        using (var sample = Wait(SampleRepositories.CreateAsync(Path.Combine(AppPaths.DataDirectory, "sample"))))
        {
            Wait(sample.RegisterAsync());
            SampleForTests?.Invoke(sample);
            foreach (var theme in Themes)
            {
                Application.Current.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                RenderSetup(folder, theme, report);
                RenderMainWindow(folder, theme, report, sample);
                RenderDialogs(folder, theme, report);
                RenderShellDialogs(folder, theme, report, sample);
                RenderToast(folder, theme, report);
                RenderGraphDemo(folder, theme, report);
            }

            // the repository view with its dialogs, then the diff (each draws light and dark itself); the repository view ends with a merge
            // conflict in atlas-web, so it comes after the main window
            if (sample.HasRepositories)
            {
                report.Written.AddRange(Wait(DrawRepositoryViewAsync(folder, sample)));
                report.Written.AddRange(Wait(DrawDiffAsync(folder, sample)));
            }
            else
            {
                report.Skipped.AddRange(RepositoryViewFileNames.Concat(DiffFileNames).Select(file => (file, "git is missing on this computer: no sample repository")));
            }

            Application.Current.RequestedThemeVariant = previousTheme;
            RenderTrayIcons(folder, report);
        }

        Application.Current.RequestedThemeVariant = previousTheme;
        return report;
    }

    private static void RenderSetup(string folder, string theme, SnapshotReport report)
    {
        foreach (var page in Enum.GetValues<SetupSnapshotPage>())
        {
            var name = $"setup-{page.ToString().ToLowerInvariant()}";
            if (!OperatingSystem.IsWindows())
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the setup assistant exists on Windows only (macOS: the app bundle and the dmg)"));
                continue;
            }

            RenderSetupPage(folder, $"{name}-{theme}.png", page, report);
        }
    }

    /// <summary>
    /// One page of the setup with fixed values (MatSetupWindow, ThixGitSetup.Create): nothing is installed, removed or asked
    /// from the system. Progress shows the steps of an installation two thirds along (the running bar would show wherever its
    /// animation happens to be), Finish the end of one that worked.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RenderSetupPage(string folder, string file, SetupSnapshotPage page, SnapshotReport report)
    {
        // An update brings 1.0.0 over 0.9.0; the uninstall removes the installed 1.0.0.
        var installed = page == SetupSnapshotPage.Update ? "0.9.0" : Version;
        var hold = new TaskCompletionSource();
        var window = Setup.ThixGitSetup.Create(page == SetupSnapshotPage.Uninstall, page == SetupSnapshotPage.Update, installed, ProgramFolder, async run =>
        {
            if (page != SetupSnapshotPage.Progress)
            {
                return;
            }

            // the same words as InstallService's progress
            run.Progress.Report(new MatSetupReport(F("Installiere ThixGit nach {0}", "Installing ThixGit to {0}", ProgramFolder), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Programmdatei kopiert", "Program file copied"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Startmenü-Eintrag angelegt", "Start menu entry created"), MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport(T("Autostart bei der Windows-Anmeldung eingerichtet", "Autostart at Windows sign-in set up"), MatSetupStepState.Running, 65));
            await hold.Task;
        });
        window.Show();
        Settle(window);
        if (page == SetupSnapshotPage.Options)
        {
            window.GoTo(MatSetupStepKind.Options);
        }
        else if (page is SetupSnapshotPage.Progress or SetupSnapshotPage.Finish)
        {
            _ = window.RunAsync();
        }

        Settle(window);
        Save(window, folder, file, report);
        hold.TrySetResult();
        Settle(window);
        window.Close();
    }

    /// <summary>
    /// The main window with the sample data (SampleRepositories): the repositories with two of them open as tabs, the open repository, the create/update pages of a
    /// repository (each tab), a profile and accounts (GitHub, Gitea), the settings (Git, Darstellung …), About, "Git einrichten" and the folded menu.
    /// </summary>
    private static void RenderMainWindow(string folder, string theme, SnapshotReport report, SampleRepositories sample)
    {
        var settings = SettingsService.Get();
        var window = new MainWindow();
        window.ShowFromTray();
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;
        var repositories = window.RepositoriesPage;
        repositories.PathDisplay = sample.Display;
        foreach (var record in sample.OpenTabs)
        {
            window.OpenRepository(record);
        }

        // the list marks and selects the repository open in the title bar (the one opened last)
        window.ShowRepositories();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-repositories-{theme}.png", report);

        RenderOpenRepository(window, folder, theme, report, sample);
        window.Width = settings.WindowWidth;
        window.Height = settings.WindowHeight;

        if (sample.Atlas is { } main)
        {
            repositories.ShowEdit(main);
            repositories.Form.FolderBox.Text = sample.Display(RepositoryService.LocalPath(main) ?? "");
            foreach (var (name, tab) in new[] { ("general", 0), ("remote", 1), ("profile", 2) })
            {
                repositories.Form.Tabs.SelectedIndex = tab;
                Settle(window, waitLonger: tab == 0);
                Save(window, folder, $"main-repository-{name}-{theme}.png", report);
            }

            repositories.ShowList();
        }
        else
        {
            foreach (var name in new[] { "general", "remote", "profile" })
            {
                report.Skipped.Add(($"main-repository-{name}-{theme}.png", "git is missing on this computer: no sample repository"));
            }
        }

        RenderFolders(window, folder, theme, report, sample);

        window.ShowProfiles();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-profiles-{theme}.png", report);
        window.ProfilesPage.ShowEdit(sample.Profile);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-profile-form-{theme}.png", report);
        window.ProfilesPage.Form.Tabs.SelectedIndex = 1;
        Settle(window);
        Save(window, folder, $"main-profile-signing-{theme}.png", report);
        window.ProfilesPage.ShowList();

        window.ShowAccounts();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-accounts-{theme}.png", report);
        window.AccountsPage.ShowEdit(sample.GitHub);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-account-github-{theme}.png", report);
        window.AccountsPage.Form.Tabs.SelectedIndex = 1;
        Settle(window);
        Save(window, folder, $"main-account-github-access-{theme}.png", report);
        window.AccountsPage.ShowEdit(sample.Gitea);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-account-gitea-{theme}.png", report);
        window.AccountsPage.ShowList();

        // The settings show a typical git and folders instead of this machine's.
        var settingsPage = window.SettingsPage;
        settingsPage.InstallationOverride = OperatingSystem.IsMacOS()
            ? new Core.Git.GitInstallation("/opt/homebrew/bin/git", new Version(2, 47, 1), "Homebrew")
            : new Core.Git.GitInstallation(@"C:\Program Files\Git\cmd\git.exe", new Version(2, 47, 1), "Program Files");
        window.ShowSettings(Pages.SettingsPage.GeneralTab);
        settingsPage.ShowInstallation();
        Settle(window);
        Save(window, folder, $"main-settings-{theme}.png", report);
        foreach (var (name, tab) in new[] { ("git", Pages.SettingsPage.GitTab), ("appearance", Pages.SettingsPage.AppearanceTab) })
        {
            window.ShowSettings(tab);
            Settle(window);
            Save(window, folder, $"main-{name}-{theme}.png", report);
        }

        // The cloud tab: the sign-in in the browser first, then the code it shows while the person confirms it there (no network: the code is
        // a fixed one).
        window.ShowSettings(Pages.SettingsPage.CloudTab);
        settingsPage.ServerUrlBox.Text = CloudAddress;
        Settle(window);
        Save(window, folder, $"main-cloud-{theme}.png", report);
        settingsPage.ShowBrowserCode(new DeviceLinkStart("KXQ4-7MPA", $"{CloudAddress}/Connect?code=KXQ4-7MPA", "", 600, 2));
        Settle(window);
        Save(window, folder, $"main-cloud-code-{theme}.png", report);
        settingsPage.ShowSignInWay(password: false);
        Settle(window);
        foreach (var (name, tab) in new[] { ("updates", Pages.SettingsPage.UpdatesTab), ("advanced", Pages.SettingsPage.AdvancedTab) })
        {
            window.ShowSettings(tab);
            settingsPage.DataFolderRow.Description = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/ThixGit" : DataFolder;
            settingsPage.LogFolderRow.Description = Path.Combine(OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/ThixGit" : DataFolder, "logs");
            Settle(window);
            Save(window, folder, $"main-{name}-{theme}.png", report);
        }

        // The about page tells this machine's system and folder: the pictures show a typical installation instead.
        window.ShowAbout();
        var about = (Pages.AboutPage)window.CurrentPage!;
        about.SystemText.Text = OperatingSystem.IsMacOS()
            ? $"macOS 15.5 ({UpdateService.PlatformKey}), .NET 10.0.0"
            : $"Microsoft Windows 10.0.26100 ({UpdateService.PlatformKey}), .NET 10.0.0";
        about.DataText.Text = OperatingSystem.IsMacOS() ? "/Users/anna/Library/Application Support/ThixGit" : DataFolder;
        Settle(window);
        Save(window, folder, $"main-about-{theme}.png", report);

        // No git on this computer: "Git einrichten" instead of everything (with a typical reason instead of this machine's).
        window.GitSetupPage.ReasonOverride = T("Git wurde auf diesem Computer nicht gefunden (PATH, C:\\Program Files\\Git, MinGit von ThixGit).",
            "Git was not found on this computer (PATH, C:\\Program Files\\Git, ThixGit’s MinGit).");
        window.ApplyGitInstallation(null);
        window.ShowRepositories();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-git-setup-{theme}.png", report);
        window.ApplyGitInstallation(settingsPage.InstallationOverride);

        // folded to a rail: the open repository with its groups as icons
        if (sample.Atlas is { } folded && window.OpenRepository(folded) is { } foldedView)
        {
            Wait(foldedView.Loading);
            foldedView.ShowHistory();
        }
        else
        {
            window.ShowRepositories();
        }

        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);

        foreach (var root in window.OpenRepositories)
        {
            window.CloseRepository(root);
        }

        // none open: "Repository wählen" in the title bar, the list
        window.ShowRepositories();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-no-repository-{theme}.png", report);

        window.IsExiting = true;
        window.Close();
    }

    /// <summary>
    /// The hero pictures: atlas-web as the open repository of the main window (wider than the default window, like a typical desktop) –
    /// main-repository: tab Verlauf with a commit selected and the diff of its first file below the graph, the repository's groups in the menu;
    /// main-repository-changes (and main-repository-wip, the name the launcher's catalog shows): tab Änderungen with staged and unstaged files,
    /// the diff of a file and a message; main-repository-tabs: a commit, a file's history and a pull request opened as tabs;
    /// main-repository-picker: the title bar's picker open.
    /// </summary>
    private static void RenderOpenRepository(MainWindow window, string folder, string theme, SnapshotReport report, SampleRepositories sample)
    {
        string[] names =
        [
            "main-repository", "main-repository-changes", "main-repository-wip", "main-repository-tabs", "main-repository-pull", "main-repository-history",
            "main-repository-clean", "main-repository-picker", "main-repository-search",
        ];
        if (sample.Atlas is not { } atlas || window.OpenRepository(atlas) is not { } view)
        {
            foreach (var name in names)
            {
                report.Skipped.Add(($"{name}-{theme}.png", "git is missing on this computer: no sample repository"));
            }

            return;
        }

        window.Width = 1600;
        window.Height = 960;
        window.RepositoryPicker.PathDisplay = sample.Display;
        Wait(view.Loading);
        view.ShowHistory();
        view.Nav.SetCollapsed(Views.SidebarSection.Tags, false);
        view.SelectCommit(sample.DetailsSha);
        Wait(Settled(window, view));
        Save(window, folder, $"main-repository-{theme}.png", report);

        // Änderungen: a changed file's diff beside the lists, a message typed
        view.ShowChanges();
        if ((view.Status?.Unstaged.FirstOrDefault(file => file.Kind != Core.Git.FileChangeKind.Untracked) ?? view.Status?.Unstaged.FirstOrDefault()) is { } changed)
        {
            Wait(view.ShowFileDiffAsync(changed, Views.ChangeListKind.Unstaged, null));
        }

        view.StagingPanel.SummaryBox.Text = "Kopfzeile: Suche rechts ausrichten";
        view.StagingPanel.DescriptionBox.Text = "Auf schmalen Fenstern rutscht das Suchfeld unter das Logo.\nJetzt steht es rechts neben der Navigation.";
        Wait(Settled(window, view));
        Save(window, folder, $"main-repository-changes-{theme}.png", report);
        Save(window, folder, $"main-repository-wip-{theme}.png", report);
        view.StagingPanel.ClearMessage();

        // opened as tabs: a pull request, a file's history and a commit (shown) – then the pull request and the history shown
        if (view.PullRequests?.FirstOrDefault() is { } pull)
        {
            view.OpenPullRequestTab(pull);
        }

        Wait(view.ShowFileHistoryAsync("src/login.js"));
        var older = view.Commits.Skip(1).FirstOrDefault(commit => commit.Sha != sample.DetailsSha && !commit.IsMerge) ?? view.Commits[0];
        Wait(view.OpenCommitTabAsync(older.Sha, 0));
        Wait(Settled(window, view));
        Save(window, folder, $"main-repository-tabs-{theme}.png", report);
        foreach (var (name, prefix) in new[] { ("main-repository-pull", "pull:"), ("main-repository-history", "history:") })
        {
            if (view.Tabs.Tabs.FirstOrDefault(tab => tab.Key.StartsWith(prefix, StringComparison.Ordinal)) is { } tab)
            {
                view.Tabs.Select(tab);
                Wait(Settled(window, view));
                Save(window, folder, $"{name}-{theme}.png", report);
            }
            else
            {
                report.Skipped.Add(($"{name}-{theme}.png", "the sample has no such tab"));
            }
        }

        while (view.Tabs.Tabs.Any(tab => tab.IsClosable))
        {
            view.Tabs.Close(view.Tabs.Tabs.Last(tab => tab.IsClosable));
        }

        // the picker of the title bar over Verlauf – and with its search box (shown from the first repository for the picture)
        view.ShowHistory();
        window.OpenPicker();
        Wait(Settled(window, view));
        Save(window, folder, $"main-repository-picker-{theme}.png", report);
        window.ClosePicker();
        window.RepositoryPicker.SearchThreshold = 0;
        window.OpenPicker();
        window.RepositoryPicker.SearchBox.Text = "at";
        Wait(Settled(window, view));
        Save(window, folder, $"main-repository-search-{theme}.png", report);
        window.ClosePicker();
        window.RepositoryPicker.SearchThreshold = Views.RepositoryPicker.DefaultSearchThreshold;
        view.Nav.SetCollapsed(Views.SidebarSection.Tags, true);

        // a clean working tree: Änderungen says so (dotfiles has nothing uncommitted)
        if (RepositoryService.FindByPath(sample.DotfilesRoot) is { } dotfiles && window.OpenRepository(dotfiles) is { } clean)
        {
            Wait(clean.Loading);
            clean.ShowChanges();
            Wait(Settled(window, clean));
            Save(window, folder, $"main-repository-clean-{theme}.png", report);
            window.CloseRepository(clean.Root);
            window.OpenRepository(atlas);
        }
        else
        {
            report.Skipped.Add(($"main-repository-clean-{theme}.png", "the sample has no dotfiles"));
        }

        window.ShowRepositories();
        Settle(window);
    }


    /// <summary>
    /// The Projektordner: the tab of the repositories page with "Source" (scanned twelve minutes ago) and "Kunden" (its scan in the background
    /// found shop-api, not taken in), then the page of "Source" – Allgemein, Durchsuchen and Repositories with the result of its scan (three
    /// taken in, one on the list "Nicht mehr aufnehmen"). Nothing is scanned again here: the pictures show what the sample's scans left.
    /// </summary>
    private static void RenderFolders(MainWindow window, string folder, string theme, SnapshotReport report, SampleRepositories sample)
    {
        string[] names = ["main-folders", "main-folder-general", "main-folder-scan", "main-folder-repositories"];
        if (sample.Source is not { } source)
        {
            foreach (var name in names)
            {
                report.Skipped.Add(($"{name}-{theme}.png", "git is missing on this computer: no sample repository"));
            }

            return;
        }

        var repositories = window.RepositoriesPage;
        window.ShowRepositories();
        repositories.ShowFolders();
        repositories.Folders.Table.SelectedItem = repositories.Folders.Table.Items.FirstOrDefault(row => row is RepositoryFolder each && each.Id == source.Id);
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folders-{theme}.png", report);

        repositories.ShowFolderEdit(RepositoryFolderService.Get(source.Id) ?? source);
        foreach (var (name, tab) in new[] { ("general", 0), ("scan", 1), ("repositories", 2) })
        {
            repositories.FolderForm.Tabs.SelectedIndex = tab;
            Settle(window, waitLonger: tab == 0);
            Save(window, folder, $"main-folder-{name}-{theme}.png", report);
        }

        repositories.ShowList();
        repositories.Tabs.SelectedItem = repositories.RepositoriesTab;
    }

    /// <summary>The dialogs of the shell: Klonen (running, and from an account), Neues Repository, the sign-in git asks for.</summary>
    private static void RenderShellDialogs(string folder, string theme, SnapshotReport report, SampleRepositories sample)
    {
        var clone = new Dialogs.CloneDialog("https://github.com/anna-berger/matcloud.git", sample.Display(Path.Combine(sample.Base, "matcloud-2")));
        clone.Show();
        clone.ShowRunning(new Core.Git.GitProgress("Receiving objects", 45, "Receiving objects:  45% (2113/4695), 3.20 MiB | 6.40 MiB/s"), running: true);
        Settle(clone, waitLonger: true);
        Save(clone, folder, $"dialog-clone-{theme}.png", report);
        clone.Close();
        Settle(clone);

        // the repositories of the account come from here: no network in a snapshot
        IReadOnlyList<RemoteRepository> listed =
        [
            new RemoteRepository("anna-berger/matcloud", "Die Cloud der Mat-Apps", "https://github.com/anna-berger/matcloud.git", "git@github.com:anna-berger/matcloud.git", "https://github.com/anna-berger/matcloud", false, Moment.AddDays(-1)),
            new RemoteRepository("anna-berger/notizen", "Private Notizen und Entwürfe", "https://github.com/anna-berger/notizen.git", "git@github.com:anna-berger/notizen.git", "https://github.com/anna-berger/notizen", true, Moment.AddDays(-3)),
            new RemoteRepository("anna-berger/website", "", "https://github.com/anna-berger/website.git", "git@github.com:anna-berger/website.git", "https://github.com/anna-berger/website", false, Moment.AddDays(-9)),
            new RemoteRepository("anna-berger/dotfiles", "Shell, Editor und Git-Konfiguration", "https://github.com/anna-berger/dotfiles.git", "git@github.com:anna-berger/dotfiles.git", "https://github.com/anna-berger/dotfiles", false, Moment.AddDays(-30)),
        ];
        var fromAccount = new Dialogs.CloneDialog { LoadRepositories = (_, _, _) => Task.FromResult(listed) };
        fromAccount.Show();
        fromAccount.Source.SelectedIndex = 1;
        Settle(fromAccount);
        fromAccount.Repositories.SelectedIndex = 1;
        fromAccount.TargetBox.Text = sample.Display(Path.Combine(sample.Base, "notizen"));
        Settle(fromAccount, waitLonger: true);
        Save(fromAccount, folder, $"dialog-clone-account-{theme}.png", report);
        fromAccount.Close();
        Settle(fromAccount);

        var init = new Dialogs.InitDialog(sample.Display(sample.Base));
        init.NameBox.Text = "haushaltsbuch";
        init.GitIgnoreChoice.SelectedIndex = 1;
        init.Show();
        Settle(init, waitLonger: true);
        Save(init, folder, $"dialog-init-{theme}.png", report);
        init.Close();
        Settle(init);

        var credential = new Dialogs.CredentialDialog(new Core.Git.CredentialPrompt("Password for 'https://anna-berger@git.example.com': ", "git.example.com", IsSecret: true, IsPassphrase: false));
        credential.Show();
        Settle(credential, waitLonger: true);
        Save(credential, folder, $"dialog-credential-{theme}.png", report);
        credential.Close();
        Settle(credential);
    }

    /// <summary>The question before something that cannot be undone (one code base for every confirmation).</summary>
    private static void RenderDialogs(string folder, string theme, SnapshotReport report)
    {
        // the same question as Einstellungen › Cloud › Abmelden
        var confirm = Dialogs.ConfirmDialog.Create(T("Von der Cloud abmelden?", "Sign out of the cloud?"),
            T("Dieser Computer wird aus deinem Cloud-Konto entfernt und gleicht nicht mehr ab. Deine Daten auf diesem Computer bleiben erhalten.",
                "This computer is removed from your cloud account and no longer syncs. Your data on this computer is kept."),
            T("Abmelden", "Sign out"), isDestructive: true);
        confirm.Show();
        Settle(confirm, waitLonger: true);
        Save(confirm, folder, $"dialog-confirm-{theme}.png", report);
        confirm.Close();
        Settle(confirm);
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show(T("Mit der MatCloud verbunden", "Connected to MatCloud"),
            T("ThixGit gleicht deine Repository-Liste, Profile und Konten jetzt mit der MatCloud ab.", "ThixGit now syncs your repository list, profiles and accounts with MatCloud."));
        Settle(toast);
        Save(toast, folder, $"toast-{theme}.png", report);
        toast.Close();
        Settle(toast);
    }

    /// <summary>The commit graph on its own (Controls/CommitGraphView with the made-up history of GraphSampleData): HEAD selected, "Graph" searched.</summary>
    private static void RenderGraphDemo(string folder, string theme, SnapshotReport report)
    {
        var view = new Controls.CommitGraphView
        {
            Items = Controls.Graph.GraphSampleData.Create(Moment),
            Highlight = "Graph",
        };
        view.SelectedSha = view.Items[2].Sha;
        var window = new Window { Width = 1100, Height = 560, Content = view };
        window.Use(Window.BackgroundProperty, "Mat.Surface");
        window.Show();
        Settle(window, waitLonger: true);
        Save(window, folder, $"graph-demo-{theme}.png", report);
        window.Close();
        Settle(window);
    }

    /// <summary>The tray / menu bar icons at 64 px, as MatDesktop draws them (TRAY-02): the mark with the green dot – and on macOS the template image.</summary>
    private static void RenderTrayIcons(string folder, SnapshotReport report)
    {
        foreach (var (template, platform) in new[] { (false, "windows"), (true, "macos") })
        {
            var name = $"tray-icon-{platform}.png";
            using var mark = Tray.TrayIcon.Mark(template);
            File.WriteAllBytes(Path.Combine(folder, name), MatTrayIcons.Png(mark, MatState.Running, template));
            report.Written.Add(name);
        }
    }

    /// <summary>Waits for a task of the UI thread while the dispatcher keeps running (its continuations come back to this thread).</summary>
    private static void Wait(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        task.GetAwaiter().GetResult();
    }

    /// <summary>Waits for a task of the UI thread while the dispatcher keeps running, and returns its result.</summary>
    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    /// <summary>Lets the dispatcher, the layout and the render timer run; longer for the background image decoding and animations.</summary>
    private static void Settle(TopLevel topLevel, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 40 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 40 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        topLevel.UpdateLayout();
    }

    private static void Save(TopLevel topLevel, string folder, string name, SnapshotReport report)
    {
        // a text set in code leaves the caret in front of it (it would cut through the first letter): behind the text, as after typing
        if (topLevel.FocusManager?.GetFocusedElement() is TextBox { Text: { Length: > 0 } text } box && box.CaretIndex != text.Length)
        {
            box.CaretIndex = text.Length;
            Dispatcher.UIThread.RunJobs();
            topLevel.UpdateLayout();
        }

        DrawnForTests?.Invoke(topLevel, name);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        // "using" keeps the bitmap alive until Skia has encoded it (otherwise the finalizer may free its pixels mid-encode) and frees it right after
        using var frame = topLevel.CaptureRenderedFrame() ?? throw new InvalidOperationException($"{name}: no frame was rendered");
        frame.Save(Path.Combine(folder, name));
        report.Written.Add(name);
    }

    /// <summary>Pins clock, version and computer name and keeps tokens, policies, autostart and the addresses of this computer in memory.</summary>
    private static IDisposable Isolate()
    {
        AppClock.Pin(Moment);
        AppInfo.Pin(Version, Channel, buildNumber: 0, MachineName);
        AutostartService.UseInMemoryEntry(true);
        TokenStore.UseMemoryForTests(true);
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        var previousHandler = HttpClients.HandlerForTests;
        HttpClients.HandlerForTests = new SampleRepositories.Hoster();
        return new Restore(() =>
        {
            HttpClients.HandlerForTests = previousHandler;
            ProcessRunner.ForTests = null;
            AccessPolicy.UsePolicyReaderForTests(null);
            TokenStore.UseMemoryForTests(false);
            AutostartService.UseInMemoryEntry(null);
            AppInfo.Pin(null);
            AppClock.Pin(null);
        });
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}

/// <summary>What a snapshot wrote (file names) and what it left out, with the reason.</summary>
internal sealed class SnapshotReport
{
    public List<string> Written { get; } = [];

    public List<(string File, string Reason)> Skipped { get; } = [];
}

/// <summary>The pages of the setup that "ThixGit --snapshot" draws (setup-welcome ... setup-uninstall).</summary>
internal enum SetupSnapshotPage
{
    Welcome,
    Options,
    Progress,
    Finish,
    Update,
    Uninstall,
}
