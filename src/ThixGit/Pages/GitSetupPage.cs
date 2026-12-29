using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;
using ThixGit.Dialogs;

namespace ThixGit.Pages;

/// <summary>
/// "Git einrichten": shown instead of the repositories while no usable git is found (GitService.Installation is null). Why (missing / too old),
/// and the ways out: install it (Windows: MinGit from the official Git for Windows release into ThixGit's data folder, with progress; macOS:
/// the Xcode command line tools; Linux: the package manager of the system), choose the program, or look again. <see cref="Found"/> tells the window when git is there.
/// </summary>
public sealed class GitSetupPage : UserControl, IThixGitPage
{
    private readonly TextBlock _reason = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ShellMessage _message = new();
    private readonly Button _installButton;
    private readonly Button _pickButton = PageLayout.Button("folder-open", T("Git-Programm wählen …", "Choose Git program …"));
    private readonly Button _searchButton = PageLayout.Button("refresh", T("Erneut suchen", "Search again"));
    private readonly Button _websiteButton = PageLayout.Button("external", "git-scm.com");
    private readonly StackPanel _progress = new() { Spacing = 6, IsVisible = false, Margin = new Thickness(0, 0, 0, 16) };
    private readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _progressText = new();
    private CancellationTokenSource? _installing;

    public GitSetupPage()
    {
        PickProgram = () => Pickers.FileAsync(this, T("Git-Programm wählen", "Choose Git program"));
        this.Use(BackgroundProperty, "Mat.Surface");
        _installButton = PageLayout.Primary("download", OperatingSystem.IsMacOS() ? T("Befehlszeilenwerkzeuge installieren", "Install command line tools") : T("Git installieren", "Install Git"));
        _progressBar.Theme = Ui.Theme("MatProgress");
        _progressText.Themed("MatText.Muted");
        _progress.Children.Add(_progressBar);
        _progress.Children.Add(_progressText);
        _reason.Themed("MatText.Muted");
        _installButton.Click += async (_, _) => await InstallAsync();
        _pickButton.Click += async (_, _) =>
        {
            if (await PickProgram() is { } path)
            {
                await UsePathAsync(path);
            }
        };
        _searchButton.Click += async (_, _) => await SearchAsync();
        _websiteButton.Click += (_, _) => Ui.OpenExternal("https://git-scm.com/downloads");

        var icon = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(18),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 18),
            Child = new MatIcon { Icon = "git", Size = 32, HorizontalAlignment = HorizontalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
        }.Use(Border.BackgroundProperty, "Mat.AccentSoft");
        var how = new Border
        {
            Margin = new Thickness(0, 0, 0, 18),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = GitService.CanInstallGit ? T("Was passiert beim Installieren?", "What happens when you install?") : T("Git installieren", "Install Git"), FontWeight = FontWeight.SemiBold },
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = OperatingSystem.IsMacOS()
                            ? T("macOS fragt, ob es die Xcode-Befehlszeilenwerkzeuge installieren soll – darin ist Git. Nach der Installation hier „Erneut suchen“.", "macOS asks whether to install the Xcode command line tools – Git is part of them. After the installation, click “Search again” here.")
                            : OperatingSystem.IsLinux() ? HowOnLinux
                            : T("ThixGit lädt MinGit (das offizielle, schlanke Git für Windows, rund 30 MB) von GitHub, prüft die Prüfsumme und legt es nur für ThixGit in seinen Datenordner. Hast du Git schon woanders installiert, wähle das Programm.", "ThixGit downloads MinGit (the official, lean Git for Windows, about 30 MB) from GitHub, checks its checksum and puts it in its data folder, for ThixGit only. If you already installed Git elsewhere, choose the program."),
                    }.Themed("MatText.Muted"),
                },
            },
        }.Themed("MatCard");
        how.MaxWidth = 640;
        how.HorizontalAlignment = HorizontalAlignment.Left;

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(48, 44, 48, 28),
                MaxWidth = 700,
                HorizontalAlignment = HorizontalAlignment.Left,
                Children =
                {
                    icon,
                    new TextBlock { Text = T("Git einrichten", "Set up Git"), Margin = new Thickness(0, 0, 0, 8) }.Themed("MatText.PageTitle"),
                    new TextBlock
                    {
                        Text = F("ThixGit arbeitet mit dem Git-Programm deines Computers (mindestens Version {0}). Es wurde keins gefunden, das passt.", "ThixGit works with your computer's Git program (version {0} or later). None that fits was found.", GitLocator.MinimumVersion),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 10),
                        FontSize = MatTokens.Type.FsLg,
                    },
                    _reason,
                    new Border { Height = 20 },
                    _message,
                    how,
                    _progress,
                    new ActionBar { Children = { _installButton, _pickButton, _searchButton, _websiteButton } },
                },
            },
        };
        Refresh();
    }

    /// <summary>Linux: what the button does (also Einstellungen › Git), or what to do where ThixGit does not know the package manager.</summary>
    internal static string HowOnLinux => GitService.LinuxInstallCommand is { } command
        ? F("Dein System fragt nach deinem Passwort und installiert Git mit „{0}“.", "Your system asks for your password and installs Git with “{0}”.", command)
        : T("Installiere Git mit der Paketverwaltung deines Systems und klicke dann „Erneut suchen“.", "Install Git with your system's package manager, then click “Search again”.");

    /// <summary>A usable git was found (installed, chosen or found on a new search): the window shows everything again.</summary>
    public event EventHandler<GitInstallation>? Found;

    /// <summary>Picks the git program (tests give their own; null = cancelled).</summary>
    public Func<Task<string?>> PickProgram { get; set; }

    public string ReasonText => _reason.Text ?? "";

    public ShellMessage Message => _message;

    public Button InstallButton => _installButton;

    public Button SearchButton => _searchButton;

    public bool IsInstalling => _installing is not null;

    /// <summary>Why git is missing (the snapshots give a typical reason instead of this machine's).</summary>
    public string? ReasonOverride { get; set; }

    public void Refresh()
    {
        _reason.Text = ReasonOverride ?? GitService.MissingGitReason ?? T("Git wurde auf diesem Computer nicht gefunden.", "Git was not found on this computer.");
        _installButton.IsVisible = GitService.CanInstallGit;
        _installButton.IsEnabled = _installing is null && !AccessPolicy.IsNetworkDisabled;
        ToolTip.SetTip(_installButton, AccessPolicy.IsNetworkDisabled ? T("Von deiner Organisation ausgeschaltet (Richtlinie DisableNetwork).", "Turned off by your organization (policy DisableNetwork).") : null);
    }

    /// <summary>Shows an installation in progress (also the snapshots).</summary>
    internal void ShowProgress(GitProgress progress)
    {
        _progress.IsVisible = true;
        _progressBar.IsIndeterminate = progress.Percent is null;
        _progressBar.Value = progress.Percent ?? 0;
        _progressText.Text = progress.Phase.Length > 0 ? (progress.Percent is { } percent ? $"{progress.Phase} {percent} %" : progress.Phase) : ProgressStart;
    }

    /// <summary>What the progress says before the first step names itself.</summary>
    internal static string ProgressStart => OperatingSystem.IsWindows() ? T("Lade MinGit …", "Downloading MinGit …") : T("Installiere Git …", "Installing Git …");

    public async Task InstallAsync()
    {
        if (_installing is not null)
        {
            return;
        }

        _installing = new CancellationTokenSource();
        _message.Hide();
        Refresh();
        ShowProgress(new GitProgress("", null, ""));
        try
        {
            var installation = await GitService.InstallGitAsync(new Progress<GitProgress>(ShowProgress), _installing.Token);
            if (installation is not null)
            {
                Found?.Invoke(this, installation);
                return;
            }

            _message.Show(OperatingSystem.IsMacOS()
                ? T("Folge dem Dialog von macOS. Ist die Installation fertig, klicke „Erneut suchen“.", "Follow the macOS dialog. When the installation is done, click “Search again”.")
                : GitService.MissingGitReason ?? T("Git ist noch nicht da.", "Git isn't there yet."), InfoSeverity.Info);
        }
        catch (OperationCanceledException)
        {
            _message.Show(T("Abgebrochen.", "Canceled."), InfoSeverity.Info);
        }
        catch (Exception exception) when (exception is BusinessException or GitException or HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _message.ShowError(exception);
        }
        finally
        {
            _installing.Dispose();
            _installing = null;
            _progress.IsVisible = false;
            Refresh();
        }
    }

    public async Task SearchAsync()
    {
        _message.Hide();
        if (await GitService.LocateAsync() is { } installation)
        {
            Found?.Invoke(this, installation);
            return;
        }

        Refresh();
        _message.Show(T("Noch immer kein passendes Git gefunden.", "Still no suitable Git found."), InfoSeverity.Warning);
    }

    /// <summary>The program the person chose: kept in the settings (Einstellungen › Git), then searched again.</summary>
    public async Task UsePathAsync(string path)
    {
        try
        {
            SettingsService.Update(settings => settings with { GitPath = path });
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
            return;
        }

        await SearchAsync();
    }
}
