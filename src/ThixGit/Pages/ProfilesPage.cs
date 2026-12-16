using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;
using ThixGit.Dialogs;

namespace ThixGit.Pages;

/// <summary>
/// "Profile": the Git identities (name, e-mail, how commits are signed) – one is the default, a repository may pick another. The toolbar above
/// (search, filter, sort), the table, the actions below (Neues Profil, Bearbeiten, Als Standard … Löschen) and the create/update page of one
/// (<see cref="ProfileForm"/>).
/// </summary>
public sealed class ProfilesPage : UserControl, IThixGitPage
{
    private static string[] Filters => [T("Alle", "All"), T("Signiert", "Signed"), T("Nicht signiert", "Not signed")];
    private static string[] Sorts => [T("Nach Name", "By name"), T("Nach E-Mail", "By email"), T("Zuletzt geändert", "Last changed")];

    private readonly ListToolbar _toolbar = new(T("Profile suchen", "Search profiles"), Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _newButton = PageLayout.Primary("plus", T("Neues Profil", "New profile"));
    private readonly Button _editButton = PageLayout.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _defaultButton = PageLayout.Button("star", T("Als Standard", "Make default"));
    private readonly Button _deleteButton = PageLayout.Delete();
    private readonly Control _listView;
    private readonly ProfileForm _form = new();
    private IReadOnlyList<GitProfile> _profiles = [];

    public ProfilesPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Profil", "Profile"), new GridLength(2.4, GridUnitType.Star), row => DataTable.TwoLines(((GitProfile)row).DisplayName, ((GitProfile)row).UserName, "user-circle")),
            new TableColumn(T("E-Mail", "Email"), new GridLength(2.4, GridUnitType.Star), row => DataTable.Text(((GitProfile)row).Email)),
            new TableColumn(T("Signieren", "Signing"), new GridLength(1.4, GridUnitType.Star), row => DataTable.Text(Texts.SigningFormatName(((GitProfile)row).SigningFormat), muted: ((GitProfile)row).SigningFormat == SigningFormat.None)),
            new TableColumn("", new GridLength(110), row => ((GitProfile)row).IsDefault ? DataTable.Badge(T("Standard", "Default")) : new Panel()),
            new TableColumn("Cloud", new GridLength(150), row => DataTable.Text(Texts.CloudState(((GitProfile)row).SyncState), muted: true)),
        ], T("Profile", "Profiles"))
        {
            KeyOf = row => ((GitProfile)row).Id,
            EmptyText = T("Noch kein Profil. Lege eins an – oder übernimm Name und E-Mail aus deiner globalen Git-Konfiguration.", "No profile yet. Create one – or take the name and email from your global Git configuration."),
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowEdit((GitProfile)row);
        _form.Closed += (_, result) =>
        {
            if (result is not null)
            {
                _message.Show(result.Message, InfoSeverity.Success);
            }
            else
            {
                _message.Hide();
            }

            ShowList();
            if (result?.Select is { } id && _profiles.FirstOrDefault(profile => profile.Id == id) is { } saved)
            {
                _table.SelectedItem = saved;
            }
        };
        _toolbar.Changed += (_, _) => Show();
        _newButton.Click += (_, _) => ShowNew();
        _editButton.Click += (_, _) =>
        {
            if (Selected() is { } profile)
            {
                ShowEdit(profile);
            }
        };
        _defaultButton.Click += (_, _) => MakeDefault();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _listView = PageLayout.List(T("Profile", "Profiles"),
            T("Deine Git-Identitäten: Name und E-Mail der Commits, auf Wunsch signiert. Das Standardprofil gilt, wo ein Repository kein eigenes wählt.", "Your Git identities: name and email of the commits, signed if you like. The default profile applies where a repository doesn't choose its own."),
            _toolbar, _message, _table, new ActionBar { Children = { _newButton, _editButton, _defaultButton, _deleteButton } }, _count);
        Content = _listView;
        DataEvents.Changed += (_, _) => Ui.Post(Refresh);
        Load();
    }

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public ProfileForm Form => _form;

    public ListToolbar Toolbar => _toolbar;

    public Button NewButton => _newButton;

    public Button EditButton => _editButton;

    public Button DefaultButton => _defaultButton;

    public Button DeleteButton => _deleteButton;

    public bool IsFormShown => Content == _form;

    public void Refresh()
    {
        if (Content == _listView)
        {
            Load();
        }
    }

    public void ShowList()
    {
        Content = _listView;
        Load();
    }

    public void ShowNew()
    {
        Content = _form;
        _form.Load(null, new ProfileInput { IsDefault = ProfileService.Default() is null });
    }

    public void ShowEdit(GitProfile profile)
    {
        Content = _form;
        _form.Load(profile, ProfileService.ToInput(profile));
    }

    private void Load()
    {
        _profiles = ProfileService.List();
        Show();
    }

    private void Show()
    {
        IEnumerable<GitProfile> shown = _profiles.Where(profile => _toolbar.Matches(profile.DisplayName, profile.UserName, profile.Email));
        shown = _toolbar.FilterIndex switch
        {
            1 => shown.Where(profile => profile.SigningFormat != SigningFormat.None),
            2 => shown.Where(profile => profile.SigningFormat == SigningFormat.None),
            _ => shown,
        };
        var byName = StringComparer.CurrentCultureIgnoreCase;
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(profile => profile.Email, byName),
            2 => shown.OrderByDescending(profile => profile.UpdateDate),
            _ => shown.OrderByDescending(profile => profile.IsDefault).ThenBy(profile => profile.DisplayName, byName),
        };
        var list = shown.ToList();
        _table.Items = list.Cast<object>().ToList();
        _count.Text = list.Count == _profiles.Count ? Texts.Count(list.Count, T("Profil", "profile"), T("Profile", "profiles")) : F("{0} von {1}", "{0} of {1}", list.Count, _profiles.Count);
        UpdateActions();
    }

    private GitProfile? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as GitProfile : null;

    private void UpdateActions()
    {
        var selected = Selected();
        var locked = AccessPolicy.IsConfigurationLocked;
        _newButton.IsEnabled = !locked;
        _editButton.IsEnabled = selected is not null;
        _defaultButton.IsEnabled = selected is { IsDefault: false } && !locked;
        _deleteButton.IsEnabled = selected is not null && !locked;
    }

    private void MakeDefault()
    {
        if (Selected() is not { } profile)
        {
            return;
        }

        try
        {
            ProfileService.Update(profile.Id, ProfileService.ToInput(profile) with { IsDefault = true });
            _message.Show(F("„{0}“ ist jetzt das Standardprofil.", "“{0}” is now the default profile.", profile.DisplayName), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        Load();
    }

    private async Task DeleteAsync()
    {
        if (Selected() is not { } profile)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Profil löschen?", "Delete profile?"),
                F("„{0}“ wird gelöscht – auf allen deinen Computern. Repositories mit diesem Profil nehmen danach das Standardprofil. Die Git-Konfiguration der Repositories bleibt, wie sie ist.", "“{0}” will be deleted – on all your computers. Repositories with this profile then use the default profile. The repositories' Git configuration stays as it is.", profile.DisplayName),
                T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        try
        {
            ProfileService.Delete(profile.Id);
            _message.Show(F("„{0}“ ist gelöscht.", "“{0}” was deleted.", profile.DisplayName), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        Load();
    }
}

/// <summary>
/// The create/update page of a profile: tabs Allgemein (display name, user.name, user.email, default; "Aus globaler Git-Konfiguration
/// übernehmen") | Signieren (none / OpenPGP / SSH – the key field only with a format, never a private key). Buttons Speichern, Zurück … Löschen.
/// </summary>
public sealed class ProfileForm : UserControl
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TabControl _tabs = new();
    private readonly TextBox _displayName = FormFields.TextBox(T("z. B. Arbeit", "e.g. Work"));
    private readonly TextBox _userName = FormFields.TextBox(T("Vorname Nachname", "First name Last name"));
    private readonly TextBox _email = FormFields.TextBox("name@example.com");
    private readonly CheckBox _isDefault = FormFields.Check(T("Standardprofil – gilt, wo ein Repository kein eigenes wählt", "Default profile – applies where a repository doesn't choose its own"));
    private readonly Button _fromGlobalButton = PageLayout.Button("download", T("Aus globaler Git-Konfiguration übernehmen", "Take from global Git configuration"));
    private readonly ComboBox _format = new() { MinWidth = 240 };
    private readonly TextBox _signingKey = new() { AcceptsReturn = false, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly MatFormField _signingKeyField;
    private readonly Button _saveButton = PageLayout.Primary("save", T("Speichern", "Save"));
    private readonly Button _deleteButton = PageLayout.Delete();
    private GitProfile? _profile;

    public ProfileForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _displayName.Named(T("Anzeigename", "Display name"));
        _userName.Named("Name");
        _email.Named(T("E-Mail", "Email"));
        _format.Named(T("Signierformat", "Signing format"));
        _signingKey.Named(T("Signierschlüssel", "Signing key"));
        _signingKey.Use(TextBox.FontFamilyProperty, "Mat.Mono");
        _format.ItemsSource = Enum.GetValues<SigningFormat>().Select(Texts.SigningFormatName).ToList();
        _format.SelectionChanged += (_, _) => ShowSigning();
        _signingKeyField = FormFields.Field(T("Signierschlüssel", "Signing key"), _signingKey, nameof(ProfileInput.SigningKey));
        _fromGlobalButton.Click += async (_, _) => await FillFromGlobalAsync();

        var general = FormFields.Column(
            FormFields.Field(T("Anzeigename", "Display name"), _displayName, nameof(ProfileInput.DisplayName), T("So heißt das Profil in ThixGit.", "What the profile is called in ThixGit.")),
            FormFields.Field(T("Name (user.name)", "Name (user.name)"), _userName, nameof(ProfileInput.UserName), T("Steht als Autor in deinen Commits.", "Shown as the author of your commits.")),
            FormFields.Field(T("E-Mail (user.email)", "Email (user.email)"), _email, nameof(ProfileInput.Email), T("Die Hoster ordnen Commits über diese Adresse deinem Konto zu.", "Hosts match commits to your account by this address.")),
            FormFields.Field(T("Standard", "Default"), _isDefault, nameof(ProfileInput.IsDefault)),
            new ActionBar { Margin = new Thickness(0, 4, 0, 0), Children = { _fromGlobalButton } });
        var signing = FormFields.Column(
            FormFields.Field(T("Commits signieren", "Sign commits"), _format, nameof(ProfileInput.SigningFormat)),
            _signingKeyField);
        _tabs.ItemsSource = new[] { PageLayout.Tab(T("Allgemein", "General"), general), PageLayout.Tab(T("Signieren", "Signing"), signing) };

        _saveButton.IsDefault = true;
        _saveButton.Click += (_, _) =>
        {
            if (Save() is { } saved)
            {
                Closed?.Invoke(this, new FormResult(F("„{0}“ ist gespeichert.", "“{0}” was saved.", saved.DisplayName), saved.Id));
            }
        };
        var back = PageLayout.Back();
        back.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, _tabs, new ActionBar { Children = { _saveButton, back, _deleteButton } });
    }

    public event EventHandler<FormResult?>? Closed;

    public TabControl Tabs => _tabs;

    public InfoBar Message => _message;

    public TextBox DisplayNameBox => _displayName;

    public TextBox UserNameBox => _userName;

    public TextBox EmailBox => _email;

    public CheckBox DefaultBox => _isDefault;

    public ComboBox FormatChoice => _format;

    public TextBox SigningKeyBox => _signingKey;

    public MatFormField SigningKeyField => _signingKeyField;

    public Button FromGlobalButton => _fromGlobalButton;

    public Button SaveButton => _saveButton;

    public Button DeleteButton => _deleteButton;

    public void Load(GitProfile? profile, ProfileInput input)
    {
        _profile = profile;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        Fill(input);
        _title.Text = profile is null ? T("Neues Profil", "New profile") : profile.DisplayName;
        _subtitle.Text = profile is null
            ? T("Eine Git-Identität: Name und E-Mail deiner Commits, auf Wunsch mit Signatur.", "A Git identity: name and email of your commits, with a signature if you like.")
            : $"{profile.UserName} <{profile.Email}>{(profile.IsDefault ? T(" · Standardprofil", " · Default profile") : "")} · {Texts.CloudState(profile.SyncState)}";
        _deleteButton.IsVisible = profile is not null;
        _fromGlobalButton.IsVisible = profile is null;
        var locked = AccessPolicy.IsConfigurationLocked;
        _saveButton.IsEnabled = _deleteButton.IsEnabled = !locked;
        _tabs.SelectedIndex = 0;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _displayName.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    public ProfileInput Read() => new()
    {
        DisplayName = _displayName.Text ?? "",
        UserName = _userName.Text ?? "",
        Email = _email.Text ?? "",
        SigningFormat = (SigningFormat)Math.Max(0, _format.SelectedIndex),
        SigningKey = _signingKey.Text ?? "",
        IsDefault = _isDefault.IsChecked == true,
    };

    public GitProfile? Save()
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        try
        {
            var input = Read();
            var profile = _profile is null ? ProfileService.Create(input) : ProfileService.Update(_profile.Id, input);
            _profile = profile;
            return profile;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
            return null;
        }
    }

    /// <summary>"Aus globaler Git-Konfiguration übernehmen": user.name, user.email and the signing key of git config --global.</summary>
    public async Task FillFromGlobalAsync()
    {
        var input = await ProfileService.FromGlobalConfigAsync();
        if (input.UserName.Length == 0 && input.Email.Length == 0)
        {
            _message.Show(T("In deiner globalen Git-Konfiguration stehen weder Name noch E-Mail.", "Your global Git configuration has neither a name nor an email."), InfoSeverity.Info);
            return;
        }

        Fill(input with { DisplayName = (_displayName.Text ?? "").Length > 0 ? _displayName.Text! : input.DisplayName, IsDefault = _isDefault.IsChecked == true || input.IsDefault });
        _message.Show(T("Aus der globalen Git-Konfiguration übernommen – prüfen und speichern.", "Taken from the global Git configuration – check and save."), InfoSeverity.Success);
    }

    private void Fill(ProfileInput input)
    {
        _displayName.Text = input.DisplayName;
        _userName.Text = input.UserName;
        _email.Text = input.Email;
        _isDefault.IsChecked = input.IsDefault;
        _format.SelectedIndex = (int)input.SigningFormat;
        _signingKey.Text = input.SigningKey;
        ShowSigning();
    }

    /// <summary>The key field only with a format; its hint says what git wants.</summary>
    private void ShowSigning()
    {
        var format = (SigningFormat)Math.Max(0, _format.SelectedIndex);
        _signingKeyField.IsVisible = format != SigningFormat.None;
        (_signingKey.Watermark, _signingKeyField.Hint) = format switch
        {
            SigningFormat.Ssh => (T("ssh-ed25519 AAAA… oder ~/.ssh/id_ed25519.pub", "ssh-ed25519 AAAA… or ~/.ssh/id_ed25519.pub"),
                T("Dein öffentlicher SSH-Schlüssel oder der Pfad zur .pub-Datei (user.signingkey). Nie der private Schlüssel.", "Your public SSH key or the path to the .pub file (user.signingkey). Never the private key.")),
            _ => (T("z. B. 3AA5C34371567BD2", "e.g. 3AA5C34371567BD2"),
                T("Die Schlüssel-ID deines GPG-Schlüssels (gpg --list-secret-keys --keyid-format=long). Der Schlüssel selbst bleibt in GPG.", "The key ID of your GPG key (gpg --list-secret-keys --keyid-format=long). The key itself stays in GPG.")),
        };
    }

    private async Task DeleteAsync()
    {
        if (_profile is not { } profile)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Profil löschen?", "Delete profile?"),
                F("„{0}“ wird gelöscht – auf allen deinen Computern. Repositories mit diesem Profil nehmen danach das Standardprofil.", "“{0}” will be deleted – on all your computers. Repositories with this profile then use the default profile.", profile.DisplayName), T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        try
        {
            ProfileService.Delete(profile.Id);
            Closed?.Invoke(this, new FormResult(F("„{0}“ ist gelöscht.", "“{0}” was deleted.", profile.DisplayName), null));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
