using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Dialogs;

/// <summary>
/// "Repository klonen": the address – typed, or picked from the repositories of an account (HostingService.RepositoriesAsync with a search) –
/// and the target folder (the clone folder of the settings + the repository's name, until the person changes it). While git clones: the bar
/// with git's phase and Abbrechen. Afterwards the repository is in the list (<see cref="Result"/>); the caller opens it.
/// </summary>
public sealed class CloneDialog : ShellDialog
{
    private readonly TabControl _source = new();
    private readonly TextBox _url = FormFields.TextBox(T("https://github.com/name/repository.git oder git@github.com:name/repository.git", "https://github.com/name/repository.git or git@github.com:name/repository.git"));
    private readonly ComboBox _account = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _search = new() { Watermark = T("Repositories durchsuchen", "Search repositories") };
    private readonly ListBox _repositories = new() { MaxHeight = 236, MinHeight = 120 };
    private readonly TextBlock _repositoriesNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0) };
    private readonly TextBox _target = FormFields.TextBox();
    private readonly Button _pickTarget = PageLayout.Button("folder-open", T("Auswählen …", "Choose …"));
    private readonly StackPanel _progress = new() { Spacing = 6, IsVisible = false, Margin = new Thickness(0, 4, 0, 14) };
    private readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _progressText = new();
    private readonly ShellMessage _message = new();
    private readonly Button _cloneButton = PageLayout.Primary("download", T("Klonen", "Clone"));
    private readonly Button _cancelButton = CancelButton();
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private CancellationTokenSource? _running;
    private CancellationTokenSource? _loading;
    private bool _targetEdited;
    private bool _settingTarget;

    /// <param name="url">An address to start with ("Hier klonen" of a repository that is not on this computer).</param>
    /// <param name="target">The folder to clone into (else the clone folder + the name).</param>
    public CloneDialog(string? url = null, string? target = null)
        : base(T("Repository klonen", "Clone repository"), 600)
    {
        _url.Named(T("Adresse", "Address"));
        _target.Named(T("Zielordner", "Target folder"));
        _search.Theme = Ui.Theme("MatSearchBox");
        _search.Named(T("Repositories durchsuchen", "Search repositories"));
        _account.Named(T("Konto", "Account"));
        _repositories.Theme = Ui.Theme("MatList");
        _repositories.ItemContainerTheme = Ui.Theme("MatChoiceRow");
        _repositories.ItemTemplate = new FuncDataTemplate<RemoteRepository>((repository, _) => repository is null ? new Panel() : RepositoryRow(repository), supportsRecycling: false);
        _repositories.Named(T("Repositories des Kontos", "Repositories of the account"));
        _repositoriesNote.Themed("MatText.Muted");
        _progressText.Themed("MatText.Muted");
        _progressBar.Theme = Ui.Theme("MatProgress");
        _progress.Children.Add(_progressBar);
        _progress.Children.Add(_progressText);

        var accounts = AccountService.List();
        _account.ItemsSource = accounts;
        _account.ItemTemplate = new FuncDataTemplate<HostingAccount>((account, _) => new TextBlock { Text = account is null ? "" : $"{account.Name} · {Texts.HostingKindName(account.Kind)}" }, supportsRecycling: false);

        var byAddress = FormFields.Column(FormFields.Field(T("Adresse", "Address"), _url, "url", T("HTTPS oder SSH. Für private Repositories meldet ThixGit sich mit dem passenden Konto an.", "HTTPS or SSH. For private repositories ThixGit signs in with the matching account.")));
        byAddress.Margin = new Thickness(0, 12, 0, 0);
        byAddress.MaxWidth = double.PositiveInfinity;
        byAddress.HorizontalAlignment = HorizontalAlignment.Stretch;
        var fromAccount = new StackPanel
        {
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                FormFields.Field(T("Konto", "Account"), _account, "Account"),
                _search,
                new Border { Margin = new Thickness(0, 10, 0, 0), Child = _repositories },
                _repositoriesNote,
            },
        };
        _source.ItemsSource = new[] { PageLayout.Tab(T("Adresse", "Address"), byAddress, scroll: false), PageLayout.Tab(T("Aus einem Konto", "From an account"), fromAccount, scroll: false) };
        _source.Margin = new Thickness(0, 0, 0, 6);

        // PropertyChanged, not TextChanged: that one comes later (posted), after SetTarget has let go of its flag
        _url.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                SuggestTarget();
            }
        };
        _target.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty && !_settingTarget)
            {
                _targetEdited = true;
            }
        };
        _pickTarget.Click += async (_, _) =>
        {
            if (await PickFolder(Path.GetDirectoryName(_target.Text ?? "") ?? RepositoryService.CloneFolder()) is { } parent)
            {
                _target.Text = Path.Combine(parent, NameFromUrl(_url.Text ?? "") is { Length: > 0 } name ? name : "repository");
            }
        };
        _account.SelectionChanged += (_, _) => _ = LoadRepositoriesAsync();
        _search.TextChanged += (_, _) =>
        {
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            _ = LoadRepositoriesAsync();
        };
        _repositories.SelectionChanged += (_, _) =>
        {
            if (_repositories.SelectedItem is RemoteRepository repository)
            {
                _url.Text = repository.CloneUrl.Length > 0 ? repository.CloneUrl : repository.SshUrl;
            }
        };
        _source.SelectionChanged += (_, _) =>
        {
            if (_source.SelectedIndex == 1 && _account.SelectedItem is null && accounts.Count > 0)
            {
                _account.SelectedIndex = 0;
            }
        };

        _cloneButton.IsDefault = true;
        _cloneButton.Click += async (_, _) => await CloneAsync();
        _cancelButton.Click += (_, _) =>
        {
            if (_running is { } running)
            {
                running.Cancel();
                return;
            }

            Close();
        };

        if (accounts.Count == 0)
        {
            _repositoriesNote.Text = T("Noch kein Konto – unter „Konten“ verbindest du GitHub, GitLab, Gitea oder MatGit.", "No account yet – connect GitHub, GitLab, Gitea or MatGit under “Accounts”.");
        }

        Content = new StackPanel
        {
            Margin = new Thickness(24, 22),
            Children =
            {
                Heading(T("Repository klonen", "Clone repository")),
                Muted(T("Von einer Adresse oder aus einem deiner Konten. ThixGit legt den Ordner an, nimmt das Repository in die Liste auf und öffnet es.", "From an address or from one of your accounts. ThixGit creates the folder, adds the repository to the list and opens it.")),
                _message,
                _source,
                FormFields.Field(T("Zielordner", "Target folder"), WithPicker(_target, _pickTarget), "targetFolder", T("Ein neuer, leerer Ordner.", "A new, empty folder.")),
                _progress,
                new ActionBar { Margin = new Thickness(0, 6, 0, 0), Children = { _cloneButton, _cancelButton } },
            },
        };

        if (target is not null)
        {
            SetTarget(target);
            _targetEdited = true;
        }

        _url.Text = url ?? "";
        Opened += (_, _) => Dispatcher.UIThread.Post(() => _url.Focus(), DispatcherPriority.Loaded);
        Closed += (_, _) =>
        {
            _searchTimer.Stop();
            _loading?.Cancel();
            _running?.Cancel();
        };
    }

    /// <summary>Lists the repositories of an account (the snapshots give their own; default: HostingService.RepositoriesAsync).</summary>
    public Func<Guid, string?, CancellationToken, Task<IReadOnlyList<RemoteRepository>>> LoadRepositories { get; set; } =
        (account, search, cancellationToken) => HostingService.RepositoriesAsync(account, search, cancellationToken);

    /// <summary>The repository that was cloned and added to the list (null: cancelled).</summary>
    public RepositoryRecord? Result { get; private set; }

    public TabControl Source => _source;

    public TextBox UrlBox => _url;

    public TextBox TargetBox => _target;

    public ComboBox AccountChoice => _account;

    public ListBox Repositories => _repositories;

    public ShellMessage Message => _message;

    public Button CloneButton => _cloneButton;

    public Button CancelButtonControl => _cancelButton;

    public bool IsCloning => _running is not null;

    public string ProgressText => _progressText.Text ?? "";

    /// <summary>"https://github.com/o/r.git" → "r".</summary>
    public static string NameFromUrl(string url)
    {
        var text = (url ?? "").Trim().TrimEnd('/', '\\');
        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^4];
        }

        var cut = text.LastIndexOfAny(['/', '\\', ':']);
        var name = cut >= 0 ? text[(cut + 1)..] : text;
        return name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "" : name;
    }

    /// <summary>Clones; true when the repository is cloned and in the list (the dialog closes).</summary>
    public async Task<bool> CloneAsync()
    {
        if (_running is not null)
        {
            return false;
        }

        FormErrors.ShowError(this, null, "");
        _message.Hide();
        _running = new CancellationTokenSource();
        SetRunning(true);
        ShowRunning(new GitProgress("", null, ""));
        try
        {
            var progress = new Progress<GitProgress>(value => ShowProgress(_progressBar, _progressText, value));
            var root = await GitService.CloneAsync(_url.Text ?? "", _target.Text ?? "", progress, _running.Token);
            Result = await RepositoryService.AddExistingAsync(root);
            Close();
            return true;
        }
        catch (OperationCanceledException)
        {
            _message.Show(T("Abgebrochen – der angefangene Ordner ist wieder weg.", "Canceled – the partly cloned folder has been removed."), InfoSeverity.Info);
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        catch (Exception exception) when (exception is GitException or IOException or UnauthorizedAccessException)
        {
            _message.ShowError(exception);
        }
        finally
        {
            _running?.Dispose();
            _running = null;
            SetRunning(false);
        }

        return false;
    }

    /// <summary>Shows the progress of a running clone (also the snapshots).</summary>
    internal void ShowRunning(GitProgress progress, bool running = false)
    {
        if (running)
        {
            SetRunning(true);
        }

        _progress.IsVisible = true;
        ShowProgress(_progressBar, _progressText, progress);
    }

    private void SetRunning(bool running)
    {
        _cloneButton.IsEnabled = !running;
        _url.IsReadOnly = _target.IsReadOnly = running;
        _pickTarget.IsEnabled = _source.IsEnabled = !running;
        _progress.IsVisible = running;
        _cancelButton.Content = new IconLabel { Icon = "x", Text = running ? T("Klonen abbrechen", "Cancel clone") : T("Abbrechen", "Cancel") };
    }

    private void SuggestTarget()
    {
        if (_targetEdited)
        {
            return;
        }

        var name = NameFromUrl(_url.Text ?? "");
        SetTarget(name.Length == 0 ? "" : Path.Combine(RepositoryService.CloneFolder(), name));
    }

    private void SetTarget(string text)
    {
        _settingTarget = true;
        _target.Text = text;
        _settingTarget = false;
    }

    private async Task LoadRepositoriesAsync()
    {
        _loading?.Cancel();
        if (_account.SelectedItem is not HostingAccount account)
        {
            return;
        }

        var loading = _loading = new CancellationTokenSource();
        _repositoriesNote.Text = T("Lade Repositories …", "Loading repositories …");
        try
        {
            var search = (_search.Text ?? "").Trim();
            var repositories = await LoadRepositories(account.Id, search.Length > 0 ? search : null, loading.Token);
            if (loading.IsCancellationRequested)
            {
                return;
            }

            _repositories.ItemsSource = repositories;
            _repositoriesNote.Text = repositories.Count == 0 ? (search.Length > 0 ? F("Nichts gefunden für „{0}“.", "Nothing found for “{0}”.", search) : T("Dieses Konto hat keine Repositories.", "This account has no repositories.")) : "";
        }
        catch (OperationCanceledException)
        {
        }
        catch (BusinessException exception)
        {
            if (!loading.IsCancellationRequested)
            {
                _repositories.ItemsSource = Array.Empty<RemoteRepository>();
                _repositoriesNote.Text = exception.Message;
            }
        }
    }

    private static Control RepositoryRow(RemoteRepository repository)
    {
        var name = new TextBlock { Text = repository.FullName, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        line.Children.Add(new MatIcon { Icon = repository.IsPrivate ? "lock" : "git", Size = 15 }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted"));
        var text = new StackPanel { Spacing = 1, Children = { name } };
        if (repository.Description.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = repository.Description, FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Themed("MatText.Muted"));
        }

        Grid.SetColumn(text, 1);
        line.Children.Add(text);
        return line;
    }
}
