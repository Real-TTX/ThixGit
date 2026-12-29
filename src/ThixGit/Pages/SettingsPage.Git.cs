using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;
using ThixGit.Dialogs;

namespace ThixGit.Pages;

/// <summary>
/// Einstellungen › Allgemein (the clone folder), › Git (the git program found – version, path, why it is missing –, choose / search it,
/// MinGit or the Xcode tools, the auto fetch interval, the pull mode, prune, the first branch of new repositories) and › Darstellung (dates,
/// what the graph shows, the diff defaults). Every change goes through SettingsService, which checks it; an error stands at its field.
/// </summary>
public partial class SettingsPage
{
    /// <summary>The choices of "Automatisch abrufen" in minutes (0 = aus); another stored value is added to them.</summary>
    public static readonly IReadOnlyList<int> AutoFetchChoices = [0, 5, 10, 15, 30, 60];

    private List<int> _autoFetchValues = [.. AutoFetchChoices];
    private CancellationTokenSource? _installingGit;

    /// <summary>The git the Git tab shows (the snapshots give a typical one instead of this machine's); null = GitService.Installation.</summary>
    internal GitInstallation? InstallationOverride { get; set; }

    /// <summary>Picks a folder (tests give their own; null = cancelled).</summary>
    public Func<string, Task<string?>>? PickFolder { get; set; }

    private void WireGitAndAppearance()
    {
        Commit(CloneFolderBox, () => Apply(() => SettingsService.Update(settings => settings with { CloneFolder = (CloneFolderBox.Text ?? "").Trim() })));
        Commit(GitPathBox, () => _ = SaveGitPathAsync());
        Commit(DefaultBranchBox, () => Apply(() => SettingsService.Update(settings => settings with { DefaultBranchName = (DefaultBranchBox.Text ?? "").Trim() })));
        AutoFetchChoice.SelectionChanged += (_, _) =>
        {
            if (AutoFetchChoice.SelectedIndex >= 0 && AutoFetchChoice.SelectedIndex < _autoFetchValues.Count)
            {
                var minutes = _autoFetchValues[AutoFetchChoice.SelectedIndex];
                Apply(() => SettingsService.Update(settings => settings with { AutoFetchMinutes = minutes }));
            }
        };
        PullModeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { PullMode = (PullMode)Math.Max(0, PullModeChoice.SelectedIndex) }));
        PruneSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { PruneOnFetch = PruneSwitch.IsChecked == true }));
        DatesChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { UseAbsoluteDates = DatesChoice.SelectedIndex == 1 }));
        ShowRemotesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { GraphShowRemoteBranches = ShowRemotesSwitch.IsChecked == true }));
        ShowTagsSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { GraphShowTags = ShowTagsSwitch.IsChecked == true }));
        ShowStashesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { GraphShowStashes = ShowStashesSwitch.IsChecked == true }));
        DiffLayoutChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { DiffSideBySide = DiffLayoutChoice.SelectedIndex == 1 }));
        IgnoreWhitespaceSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { DiffIgnoreWhitespace = IgnoreWhitespaceSwitch.IsChecked == true }));
        ContextLinesBox.ValueChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { DiffContextLines = (int)(ContextLinesBox.Value ?? 3) }));
        TabWidthBox.ValueChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { DiffTabWidth = (int)(TabWidthBox.Value ?? 4) }));
        if (!OperatingSystem.IsWindows())
        {
            GitPathRow.Description = T("Leer: ThixGit sucht Git selbst (PATH, die üblichen Orte).", "Empty: ThixGit finds Git itself (PATH, the usual places)."); // MinGit is for Windows
        }

        InstallGitLabel.Text = OperatingSystem.IsMacOS() ? T("Befehlszeilenwerkzeuge installieren", "Install command line tools")
            : OperatingSystem.IsLinux() ? T("Git installieren", "Install Git") : T("MinGit herunterladen", "Download MinGit");
        InstallGitRow.Description = OperatingSystem.IsMacOS()
            ? T("macOS installiert die Xcode-Befehlszeilenwerkzeuge – darin ist Git.", "macOS installs the Xcode command line tools – Git is part of them.")
            : OperatingSystem.IsLinux() ? GitSetupPage.HowOnLinux
            : T("Das offizielle, schlanke Git für Windows (rund 30 MB), nur für ThixGit, mit geprüfter Prüfsumme.", "The official, slim Git for Windows (about 30 MB), only for ThixGit, with a verified checksum.");
    }

    /// <summary>A text field applies when it loses the focus or with Enter.</summary>
    private static void Commit(TextBox box, Action apply)
    {
        string? before = null;
        box.GotFocus += (_, _) => before = box.Text;
        box.LostFocus += (_, _) =>
        {
            if (box.Text != before)
            {
                apply();
            }
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                before = box.Text;
                apply();
            }
        };
    }

    private void LoadGitAndAppearance(AppSettings settings, bool locked)
    {
        CloneFolderBox.Text = settings.CloneFolder;
        CloneFolderBox.Watermark = RepositoryService.DefaultCloneFolder;
        GitPathBox.Text = settings.GitPath;
        DefaultBranchBox.Text = settings.DefaultBranchName;
        _autoFetchValues = [.. AutoFetchChoices];
        if (!_autoFetchValues.Contains(settings.AutoFetchMinutes))
        {
            _autoFetchValues.Add(settings.AutoFetchMinutes);
            _autoFetchValues.Sort();
        }

        AutoFetchChoice.ItemsSource = _autoFetchValues.Select(Texts.AutoFetchName).ToList();
        AutoFetchChoice.SelectedIndex = _autoFetchValues.IndexOf(settings.AutoFetchMinutes);
        PullModeChoice.SelectedIndex = (int)settings.PullMode;
        PruneSwitch.IsChecked = settings.PruneOnFetch;
        DatesChoice.SelectedIndex = settings.UseAbsoluteDates ? 1 : 0;
        ShowRemotesSwitch.IsChecked = settings.GraphShowRemoteBranches;
        ShowTagsSwitch.IsChecked = settings.GraphShowTags;
        ShowStashesSwitch.IsChecked = settings.GraphShowStashes;
        DiffLayoutChoice.SelectedIndex = settings.DiffSideBySide ? 1 : 0;
        ContextLinesBox.Value = settings.DiffContextLines;
        IgnoreWhitespaceSwitch.IsChecked = settings.DiffIgnoreWhitespace;
        TabWidthBox.Value = settings.DiffTabWidth;
        foreach (var control in new Control[]
                 {
                     CloneFolderBox, PickCloneFolderButton, GitPathBox, DefaultBranchBox, AutoFetchChoice, PullModeChoice, PruneSwitch, DatesChoice,
                     ShowRemotesSwitch, ShowTagsSwitch, ShowStashesSwitch, DiffLayoutChoice, ContextLinesBox, IgnoreWhitespaceSwitch, TabWidthBox,
                 })
        {
            control.IsEnabled = !locked;
        }

        ShowInstallation();
    }

    /// <summary>The card of the Git tab: the version and path found, or why git is missing; "Git installieren" while it is.</summary>
    internal void ShowInstallation()
    {
        var installation = InstallationOverride ?? GitService.Installation;
        if (installation is not null)
        {
            GitVersionText.Text = $"Git {installation.Version}";
            GitPathText.Text = $"{installation.Path} · {SourceName(installation.Source)}";
            GitPathText.IsVisible = true;
            GitMissingText.IsVisible = false;
            GitStateIcon.Icon = "git";
        }
        else
        {
            GitVersionText.Text = T("Git fehlt", "Git is missing");
            GitPathText.IsVisible = false;
            GitMissingText.Text = GitService.MissingGitReason ?? T("Git wurde auf diesem Computer nicht gefunden.", "Git was not found on this computer.");
            GitMissingText.IsVisible = true;
            GitStateIcon.Icon = "alert";
        }

        InstallGitRow.IsVisible = installation is null || installation.Source == "MinGit";
        InstallGitButton.IsVisible = GitService.CanInstallGit;
        InstallGitButton.IsEnabled = _installingGit is null && !AccessPolicy.IsNetworkDisabled;
    }

    private static string SourceName(string source) => source switch
    {
        "settings" => T("aus den Einstellungen", "from the settings"),
        "PATH" => T("aus dem PATH", "from the PATH"),
        "MinGit" => T("MinGit von ThixGit", "ThixGit’s MinGit"),
        "Program Files" or "LocalAppData" => T("Git für Windows", "Git for Windows"),
        "Xcode" => T("Xcode-Befehlszeilenwerkzeuge", "Xcode command line tools"),
        "Homebrew" => "Homebrew",
        _ => source,
    };

    private async void OnPickCloneFolderClick(object? sender, RoutedEventArgs e)
    {
        var pick = PickFolder ?? Pickers.For(this, T("Ordner für neue Repositories", "Folder for new repositories"));
        if (await pick(CloneFolderBox.Text is { Length: > 0 } current ? current : RepositoryService.CloneFolder()) is { } folder)
        {
            CloneFolderBox.Text = folder;
            Apply(() => SettingsService.Update(settings => settings with { CloneFolder = folder }));
        }
    }

    private async void OnLocateGitClick(object? sender, RoutedEventArgs e) => await SaveGitPathAsync();

    /// <summary>Saves the git program typed (empty = find it) and looks again; the window follows (Git einrichten or everything).</summary>
    public async Task SaveGitPathAsync()
    {
        var path = (GitPathBox.Text ?? "").Trim().Trim('"');
        try
        {
            FormErrors.ShowError(this, null, "");
            GitMessage.Hide();
            if (path != SettingsService.Get().GitPath)
            {
                SettingsService.Update(settings => settings with { GitPath = path });
            }
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message, exception.Field);
            return;
        }

        LocateGitButton.IsEnabled = false;
        try
        {
            var installation = await GitService.LocateAsync();
            ShowInstallation();
            GitMessage.Show(installation is null
                ? GitService.MissingGitReason ?? T("Git wurde nicht gefunden.", "Git was not found.")
                : F("Gefunden: Git {0} ({1}).", "Found: Git {0} ({1}).", installation.Version, installation.Path), installation is null ? InfoSeverity.Warning : InfoSeverity.Success);
            (Ui.WindowOf(this) as MainWindow)?.ApplyGitInstallation(installation);
        }
        finally
        {
            LocateGitButton.IsEnabled = true;
        }
    }

    private async void OnInstallGitClick(object? sender, RoutedEventArgs e) => await InstallGitAsync();

    public async Task InstallGitAsync()
    {
        if (_installingGit is not null)
        {
            return;
        }

        _installingGit = new CancellationTokenSource();
        GitMessage.Hide();
        InstallGitButton.IsEnabled = false;
        GitInstallProgress.IsVisible = true;
        GitInstallBar.IsIndeterminate = true;
        GitInstallText.Text = GitSetupPage.ProgressStart;
        try
        {
            var installation = await GitService.InstallGitAsync(new Progress<GitProgress>(progress =>
            {
                GitInstallBar.IsIndeterminate = progress.Percent is null;
                GitInstallBar.Value = progress.Percent ?? 0;
                GitInstallText.Text = progress.Percent is { } percent ? $"{progress.Phase} {percent} %" : progress.Phase;
            }), _installingGit.Token);
            GitMessage.Show(installation is null
                ? OperatingSystem.IsMacOS() ? T("Folge dem Dialog von macOS, dann „Suchen“.", "Follow the macOS dialog, then “Search”.") : GitService.MissingGitReason ?? T("Git ist noch nicht da.", "Git is not there yet.")
                : F("Git {0} ist installiert.", "Git {0} is installed.", installation.Version), installation is null ? InfoSeverity.Info : InfoSeverity.Success);
            (Ui.WindowOf(this) as MainWindow)?.ApplyGitInstallation(installation);
        }
        catch (Exception exception) when (exception is BusinessException or GitException or HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            GitMessage.Show(exception is GitException git ? $"{git.Message} ({git.Details.Trim()})" : exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _installingGit.Dispose();
            _installingGit = null;
            GitInstallProgress.IsVisible = false;
            ShowInstallation();
        }
    }
}
