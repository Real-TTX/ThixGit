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
        "main-repositories", "main-profiles", "main-accounts", "main-settings", "main-git", "main-appearance", "main-cloud", "main-cloud-code",
        "main-updates", "main-advanced", "main-about", "main-folded", "dialog-confirm", "toast", "graph-demo",
        "main-repository-general", "main-repository-remote", "main-repository-profile", "main-profile-form", "main-profile-signing",
        "main-account-github", "main-account-github-access", "main-account-gitea", "main-git-setup",
        "dialog-clone", "dialog-clone-account", "dialog-init", "dialog-credential",
    ];

    /// <summary>Every file a snapshot writes (the tray icons are the same in both themes).</summary>
    public static IReadOnlyList<string> FileNames { get; } =
    [
        .. ThemedPictures.SelectMany(name => Themes.Select(theme => $"{name}-{theme}.png")),
        "tray-icon-windows.png", "tray-icon-macos.png",
    ];

    /// <summary>The command: sets Avalonia up headless, draws every picture into the folder, ends with 0 (all written) or 1.</summary>
    public static int Run(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Usage: ThixGit {Argument} <folder>");
            return 2;
        }

        var folder = Path.GetFullPath(args[index + 1]);
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();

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
        using (var sample = ShellSample.Build())
        {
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

            // TODO(merge wave B): call the pictures of the repository view and the diff here once they exist –
            //   await-free in this loop: Wait(DrawRepositoryViewAsync(folder)) (B2, Snapshot.RepositoryView.cs) and Wait(DrawDiffAsync(folder))
            //   (B3, Snapshot.Diff.cs); both draw light and dark themselves. Unify their sample repositories with ShellSample below.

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

            run.Progress.Report(new MatSetupReport($"Installiere ThixGit nach {ProgramFolder}", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Programmdatei kopiert", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Startmenü-Eintrag angelegt", MatSetupStepState.Done));
            run.Progress.Report(new MatSetupReport("Autostart bei der Windows-Anmeldung eingerichtet", MatSetupStepState.Running, 65));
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
    /// The main window with the sample data (ShellSample): the repositories with two of them open as tabs, the create/update pages of a
    /// repository (each tab), a profile and accounts (GitHub, Gitea), the settings (Git, Darstellung …), About, "Git einrichten" and the folded menu.
    /// </summary>
    private static void RenderMainWindow(string folder, string theme, SnapshotReport report, ShellSample sample)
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

        window.ShowRepositories();
        repositories.Table.SelectedItem = sample.Main;
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-repositories-{theme}.png", report);

        if (sample.Main is { } main)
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
        window.GitSetupPage.ReasonOverride = "Git wurde auf diesem Computer nicht gefunden (PATH, C:\\Program Files\\Git, MinGit von ThixGit).";
        window.ApplyGitInstallation(null);
        window.ShowRepositories();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-git-setup-{theme}.png", report);
        window.ApplyGitInstallation(settingsPage.InstallationOverride);

        window.ShowRepositories();
        window.ToggleSidebar();
        Settle(window, waitLonger: true);
        Save(window, folder, $"main-folded-{theme}.png", report);
        window.ToggleSidebar();
        Settle(window);

        foreach (var root in window.OpenRepositories)
        {
            window.CloseRepository(root);
        }

        window.IsExiting = true;
        window.Close();
    }

    /// <summary>The dialogs of the shell: Klonen (running, and from an account), Neues Repository, the sign-in git asks for.</summary>
    private static void RenderShellDialogs(string folder, string theme, SnapshotReport report, ShellSample sample)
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
        var confirm = Dialogs.ConfirmDialog.Create("Von der Cloud abmelden?",
            "Dieser Computer wird aus deinem Cloud-Konto entfernt und gleicht nicht mehr ab. Deine Daten auf diesem Computer bleiben erhalten.",
            "Abmelden", isDestructive: true);
        confirm.Show();
        Settle(confirm, waitLonger: true);
        Save(confirm, folder, $"dialog-confirm-{theme}.png", report);
        confirm.Close();
        Settle(confirm);
    }

    private static void RenderToast(string folder, string theme, SnapshotReport report)
    {
        var toast = MatNotification.Show("Mit der MatCloud verbunden", "ThixGit gleicht deine Repository-Liste, Profile und Konten jetzt mit der MatCloud ab.");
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
        return new Restore(() =>
        {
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

/// <summary>The sample data of the shell's pictures (B1): real repositories made with git, the list, profiles and accounts.</summary>
internal static partial class Snapshot
{
    /// <summary>
    /// The data the pictures of the shell show, in the snapshot's own data folder: real git repositories made with fixed names and dates
    /// (thixgit: main, feature/login and fix/header, a merge, the tags v0.1 and v0.2, a stash, an origin as a bare repository next to it, a
    /// change not committed yet; matcloud and dotfiles small ones), the list with two repositories that live only on another computer, two
    /// profiles and three accounts (one without its token on this computer). The folders show as C:\Users\Anna\Git\… (<see cref="Display"/>).
    /// Without git only the records are made. Disposing deletes the repositories and gives git its environment back.
    /// </summary>
    private sealed class ShellSample : IDisposable
    {
        private readonly Func<IReadOnlyDictionary<string, string>>? _previousEnvironment;
        private DateTimeOffset _clock = Moment.AddDays(-12).AddHours(-5);

        private ShellSample(string folder)
        {
            Base = Path.Combine(folder, "Git");
            Home = Path.Combine(folder, "home");
            _previousEnvironment = GitCli.EnvironmentForTests;
        }

        /// <summary>The folder of the repositories (shown as C:\Users\Anna\Git).</summary>
        public string Base { get; }

        private string Home { get; }

        public RepositoryRecord? Main { get; private set; }

        public IReadOnlyList<RepositoryRecord> OpenTabs { get; private set; } = [];

        public GitProfile Profile { get; private set; } = null!;

        public HostingAccount GitHub { get; private set; } = null!;

        public HostingAccount Gitea { get; private set; } = null!;

        /// <summary>A folder of the sample as the pictures show it.</summary>
        public string Display(string path)
        {
            var shown = OperatingSystem.IsMacOS() ? "/Users/anna/Git" : @"C:\Users\Anna\Git";
            return path.StartsWith(Base, StringComparison.OrdinalIgnoreCase) ? shown + path[Base.Length..] : path;
        }

        public static ShellSample Build()
        {
            var sample = new ShellSample(Path.Combine(AppPaths.DataDirectory, "sample"));
            sample.Make();
            return sample;
        }

        public void Dispose()
        {
            GitCli.EnvironmentForTests = _previousEnvironment;
            foreach (var root in new[] { Base, Home })
            {
                try
                {
                    if (Directory.Exists(root))
                    {
                        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                        {
                            File.SetAttributes(file, FileAttributes.Normal);
                        }

                        Directory.Delete(root, recursive: true);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        private void Make()
        {
            SettingsService.Update(settings => settings with { CloneFolder = OperatingSystem.IsMacOS() ? "/Users/anna/Git" : @"C:\Users\Anna\Git" });
            Profile = ProfileService.Create(new ProfileInput
            {
                DisplayName = "Privat", UserName = "Anna Berger", Email = "anna@example.com", IsDefault = true,
                SigningFormat = SigningFormat.Ssh, SigningKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOk7h2Gx9q anna@example.com",
            });
            var work = ProfileService.Create(new ProfileInput
            {
                DisplayName = "Arbeit", UserName = "Anna Berger", Email = "anna.berger@firma.example", SigningFormat = SigningFormat.OpenPgp, SigningKey = "3AA5C34371567BD2",
            });
            ProfileService.Create(new ProfileInput { DisplayName = "Open Source", UserName = "anna-b", Email = "anna-b@users.noreply.github.com" });
            GitHub = AccountService.Create(new AccountInput { Name = "GitHub", Kind = HostingKind.GitHub, UserName = "anna-berger", Token = "snapshot-token-github" });
            Gitea = AccountService.Create(new AccountInput { Name = "MatGit Familie", Kind = HostingKind.MatGit, BaseUrl = "https://git.example.com", UserName = "anna", Token = "snapshot-token-matgit" });
            AccountService.Create(new AccountInput { Name = "GitLab Firma", Kind = HostingKind.GitLab, BaseUrl = "https://gitlab.firma.example", UserName = "aberger" });

            var records = new List<RepositoryRecord>();
            if (GitService.Installation is not null)
            {
                Directory.CreateDirectory(Base);
                Directory.CreateDirectory(Home);
                var config = Path.Combine(Home, ".gitconfig");
                File.WriteAllText(config, "[user]\n\tname = Anna Berger\n\temail = anna@example.com\n[init]\n\tdefaultBranch = main\n[core]\n\tautocrlf = false\n" +
                                          "[commit]\n\tgpgsign = false\n[tag]\n\tgpgsign = false\n[protocol \"file\"]\n\tallow = always\n[safe]\n\tdirectory = *\n");
                GitCli.EnvironmentForTests = () =>
                {
                    var date = _clock.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
                    return new Dictionary<string, string>
                    {
                        ["GIT_CONFIG_GLOBAL"] = config,
                        ["GIT_CONFIG_NOSYSTEM"] = "1",
                        ["HOME"] = Home,
                        ["XDG_CONFIG_HOME"] = Path.Combine(Home, ".config"),
                        ["GIT_AUTHOR_NAME"] = "Anna Berger",
                        ["GIT_AUTHOR_EMAIL"] = "anna@example.com",
                        ["GIT_AUTHOR_DATE"] = date,
                        ["GIT_COMMITTER_NAME"] = "Anna Berger",
                        ["GIT_COMMITTER_EMAIL"] = "anna@example.com",
                        ["GIT_COMMITTER_DATE"] = date,
                    };
                };

                var thixgit = Wait(MakeMainAsync());
                var matcloud = Wait(MakeSmallAsync("matcloud", "Die Cloud der Mat-Apps", ["README.md", "src/Program.cs"]));
                var dotfiles = Wait(MakeSmallAsync("dotfiles", "", [".bashrc", ".gitconfig.sample"]));
                Main = Wait(RepositoryService.UpdateAsync(thixgit.Id, RepositoryService.ToInput(thixgit) with
                {
                    Name = "ThixGit", Description = "Der Git-Client im Stil von GitKraken", Group = "Thix", Color = "2", IsFavorite = true,
                    RemoteUrl = "https://github.com/anna-berger/thixgit.git", ProfileId = Profile.Id,
                }));
                var cloud = Wait(RepositoryService.UpdateAsync(matcloud.Id, RepositoryService.ToInput(matcloud) with
                {
                    Name = "MatCloud", Group = "Mat", Color = "0", RemoteUrl = "https://github.com/anna-berger/matcloud.git", DefaultBranch = "main", ProfileId = work.Id,
                }));
                var dots = Wait(RepositoryService.UpdateAsync(dotfiles.Id, RepositoryService.ToInput(dotfiles) with
                {
                    Description = "Shell, Editor und Git-Konfiguration", Color = "6", RemoteUrl = "git@github.com:anna-berger/dotfiles.git", DefaultBranch = "main",
                }));
                records.AddRange([Main, cloud, dots]);
                OpenTabs = [Main, cloud];
            }

            records.Add(Wait(RepositoryService.CreateAsync(new RepositoryInput
            {
                Name = "Website", Description = "anna-berger.example", Group = "Privat", Color = "1", RemoteUrl = "https://github.com/anna-berger/website.git", DefaultBranch = "main",
            })));
            records.Add(Wait(RepositoryService.CreateAsync(new RepositoryInput
            {
                Name = "MatDesign", Description = "Tokens, MatUi und MatDesktop", Group = "Mat", Color = "4", RemoteUrl = "https://git.example.com/anna/matdesign.git", DefaultBranch = "dev",
            })));

            // opened at different times (the column "Zuletzt geöffnet" and the tray's recent repositories)
            var hoursAgo = new[] { 2.0, 26, 5 * 24, 0.5, 9 * 24 };
            for (var index = 0; index < records.Count; index++)
            {
                AppClock.Pin(Moment.AddHours(-hoursAgo[index % hoursAgo.Length]));
                RepositoryService.MarkOpened(records[index].Id);
            }

            AppClock.Pin(Moment);
        }

        /// <summary>Waits for a task of the UI thread while the dispatcher runs, and returns its result.</summary>
        private static T Wait<T>(Task<T> task)
        {
            Snapshot.Wait(task);
            return task.Result;
        }

        private void Tick(double hours = 3) => _clock = _clock.AddHours(hours);

        private async Task<string> CommitAsync(string root, string message, params (string Path, string Content)[] files)
        {
            foreach (var (path, content) in files)
            {
                var full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, content.Replace("\r\n", "\n", StringComparison.Ordinal));
            }

            Tick();
            await GitService.StageAllAsync(root);
            return await GitService.CreateCommitAsync(root, new Core.Git.CommitRequest(message));
        }

        /// <summary>thixgit: a history with two branches, a merge, tags, an origin, a stash and a change not committed yet.</summary>
        private async Task<RepositoryRecord> MakeMainAsync()
        {
            var root = await GitService.InitAsync(Path.Combine(Base, "thixgit"));
            await CommitAsync(root, "Erste Version", ("README.md", "# ThixGit\n\nEin Git-Client.\n"), ("src/App.cs", "class App { }\n"));
            await CommitAsync(root, "Graph zeichnen", ("src/Graph.cs", "class Graph { }\n"));
            var first = await CommitAsync(root, "Lanes und Farben", ("src/Graph.cs", "class Graph { int Lanes; }\n"));
            await GitService.CreateTagAsync(root, "v0.1", first, "Erste Vorschau");
            await GitService.CreateBranchAsync(root, "feature/login", "main", checkout: true);
            await CommitAsync(root, "Anmeldung: Formular", ("src/Login.cs", "class Login { }\n"));
            await CommitAsync(root, "Anmeldung: Token prüfen", ("src/Login.cs", "class Login { bool Check() => true; }\n"));
            await GitService.CheckoutAsync(root, "main");
            await CommitAsync(root, "Kopfzeile: mehr Abstand", ("src/Header.cs", "class Header { int Gap = 12; }\n"));
            await GitService.CreateBranchAsync(root, "fix/header", "main", checkout: true);
            await CommitAsync(root, "Kopfzeile: Logo kleiner", ("src/Header.cs", "class Header { int Gap = 12; int Logo = 24; }\n"));
            await GitService.CheckoutAsync(root, "main");
            Tick();
            await GitService.MergeAsync(root, new Core.Git.MergeRequest("feature/login", Core.Git.FastForwardMode.Never, Message: "Merge branch 'feature/login'"));
            var second = await CommitAsync(root, "Version 0.2", ("README.md", "# ThixGit\n\nEin Git-Client im Stil von GitKraken.\n"));
            await GitService.CreateTagAsync(root, "v0.2", second, null);

            var bare = Path.Combine(Base, "origin", "thixgit.git");
            Directory.CreateDirectory(bare);
            await GitCli.RunAsync(bare, ["init", "--bare", "-b", "main"]);
            await GitService.AddRemoteAsync(root, "origin", new Uri(bare).AbsoluteUri);
            await GitService.PushAsync(root, new Core.Git.PushRequest("origin", "main", SetUpstream: true), null);
            await GitService.PushAsync(root, new Core.Git.PushRequest("origin", "feature/login", SetUpstream: true), null);
            await CommitAsync(root, "Einstellungen: Darstellung", ("src/Settings.cs", "class Settings { bool AbsoluteDates; }\n"));

            Tick(1);
            await File.WriteAllTextAsync(Path.Combine(root, "src", "Header.cs"), "class Header { int Gap = 16; }\n");
            await GitService.StashAsync(root, "Zwischenstand Kopfzeile", includeUntracked: false);
            await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "# ThixGit\n\nEin Git-Client im Stil von GitKraken – für Windows und macOS.\n");
            await File.WriteAllTextAsync(Path.Combine(root, "src", "Tray.cs"), "class Tray { }\n");
            return await RepositoryService.AddExistingAsync(root);
        }

        private async Task<RepositoryRecord> MakeSmallAsync(string name, string description, string[] files)
        {
            var root = await GitService.InitAsync(Path.Combine(Base, name));
            await CommitAsync(root, "Erste Version", files.Select(file => (file, $"{description}\n")).ToArray());
            await CommitAsync(root, "Aufgeräumt", (files[0], $"{description}\n\n{name}\n"));
            return await RepositoryService.AddExistingAsync(root);
        }
    }
}
