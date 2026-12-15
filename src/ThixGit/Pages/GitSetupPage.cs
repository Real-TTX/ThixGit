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
/// the Xcode command line tools), choose the program, or look again. <see cref="Found"/> tells the window when git is there.
/// </summary>
public sealed class GitSetupPage : UserControl, IThixGitPage
{
    private readonly TextBlock _reason = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ShellMessage _message = new();
    private readonly Button _installButton;
    private readonly Button _pickButton = PageLayout.Button("folder-open", "Git-Programm wählen …");
    private readonly Button _searchButton = PageLayout.Button("refresh", "Erneut suchen");
    private readonly Button _websiteButton = PageLayout.Button("external", "git-scm.com");
    private readonly StackPanel _progress = new() { Spacing = 6, IsVisible = false, Margin = new Thickness(0, 0, 0, 16) };
    private readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _progressText = new();
    private CancellationTokenSource? _installing;

    public GitSetupPage()
    {
        PickProgram = () => Pickers.FileAsync(this, "Git-Programm wählen");
        this.Use(BackgroundProperty, "Mat.Surface");
        _installButton = PageLayout.Primary("download", OperatingSystem.IsMacOS() ? "Befehlszeilenwerkzeuge installieren" : "Git installieren");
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
                    new TextBlock { Text = "Was passiert beim Installieren?", FontWeight = FontWeight.SemiBold },
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = OperatingSystem.IsMacOS()
                            ? "macOS fragt, ob es die Xcode-Befehlszeilenwerkzeuge installieren soll – darin ist Git. Nach der Installation hier „Erneut suchen“."
                            : "ThixGit lädt MinGit (das offizielle, schlanke Git für Windows, rund 30 MB) von GitHub, prüft die Prüfsumme und legt es nur für ThixGit in seinen Datenordner. Hast du Git schon woanders installiert, wähle das Programm.",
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
                    new TextBlock { Text = "Git einrichten", Margin = new Thickness(0, 0, 0, 8) }.Themed("MatText.PageTitle"),
                    new TextBlock
                    {
                        Text = $"ThixGit arbeitet mit dem Git-Programm deines Computers (mindestens Version {GitLocator.MinimumVersion}). Es wurde keins gefunden, das passt.",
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
        _reason.Text = ReasonOverride ?? GitService.MissingGitReason ?? "Git wurde auf diesem Computer nicht gefunden.";
        _installButton.IsEnabled = _installing is null && !AccessPolicy.IsNetworkDisabled && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS());
        ToolTip.SetTip(_installButton, AccessPolicy.IsNetworkDisabled ? "Von deiner Organisation ausgeschaltet (Richtlinie DisableNetwork)." : null);
    }

    /// <summary>Shows an installation in progress (also the snapshots).</summary>
    internal void ShowProgress(GitProgress progress)
    {
        _progress.IsVisible = true;
        _progressBar.IsIndeterminate = progress.Percent is null;
        _progressBar.Value = progress.Percent ?? 0;
        _progressText.Text = progress.Phase.Length > 0 ? (progress.Percent is { } percent ? $"{progress.Phase} {percent} %" : progress.Phase) : "Lade MinGit …";
    }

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
                ? "Folge dem Dialog von macOS. Ist die Installation fertig, klicke „Erneut suchen“."
                : GitService.MissingGitReason ?? "Git ist noch nicht da.", InfoSeverity.Info);
        }
        catch (OperationCanceledException)
        {
            _message.Show("Abgebrochen.", InfoSeverity.Info);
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
        _message.Show("Noch immer kein passendes Git gefunden.", InfoSeverity.Warning);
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
