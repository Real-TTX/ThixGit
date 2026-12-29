using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;
using ThixGit.Dialogs;

namespace ThixGit.Pages;

/// <summary>
/// "Konten": the accounts at hosters (GitHub, GitLab, Gitea, MatGit) – pull requests, the repositories to clone, and the answer when git asks
/// for a password. The account syncs, its token never (on another computer: "Token fehlt auf diesem Computer"). The toolbar above, the table,
/// the actions below (Neues Konto, Bearbeiten, Verbindung testen … Löschen) and the create/update page of one (<see cref="AccountForm"/>).
/// </summary>
public sealed class AccountsPage : UserControl, IThixGitPage
{
    private static string[] Filters => [T("Alle", "All"), "GitHub", "GitLab", "Gitea", "MatGit", T("Token fehlt", "Token missing")];
    private static string[] Sorts => [T("Nach Name", "By name"), T("Nach Art", "By type"), T("Zuletzt geändert", "Last changed")];

    private readonly ListToolbar _toolbar = new(T("Konten suchen", "Search accounts"), Filters, Sorts);
    private readonly DataTable _table;
    private readonly InfoBar _message = new();
    private readonly TextBlock _count = new();
    private readonly Button _newButton = PageLayout.Primary("plus", T("Neues Konto", "New account"));
    private readonly Button _editButton = PageLayout.Button("edit", T("Bearbeiten", "Edit"));
    private readonly Button _testButton = PageLayout.Button("plug", T("Verbindung testen", "Test connection"));
    private readonly Button _deleteButton = PageLayout.Delete();
    private readonly Control _listView;
    private readonly AccountForm _form = new();
    private IReadOnlyList<HostingAccount> _accounts = [];

    public AccountsPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _table = new DataTable(
        [
            new TableColumn(T("Konto", "Account"), new GridLength(2.2, GridUnitType.Star), row => DataTable.TwoLines(((HostingAccount)row).Name, ((HostingAccount)row).UserName, Texts.HostingIcon(((HostingAccount)row).Kind))),
            new TableColumn(T("Art", "Type"), new GridLength(110), row => DataTable.Badge(Texts.HostingKindName(((HostingAccount)row).Kind))),
            new TableColumn(T("Adresse", "Address"), new GridLength(2, GridUnitType.Star), row => DataTable.Text(Address((HostingAccount)row), muted: true)),
            new TableColumn("Token", new GridLength(2.3, GridUnitType.Star), row => TokenCell((HostingAccount)row)),
            new TableColumn("Cloud", new GridLength(140), row => DataTable.Text(Texts.CloudState(((HostingAccount)row).SyncState), muted: true)),
        ], T("Konten", "Accounts"))
        {
            KeyOf = row => ((HostingAccount)row).Id,
            EmptyText = T("Noch kein Konto. Verbinde GitHub, GitLab, Gitea oder MatGit mit einem Zugriffstoken.", "No account yet. Connect GitHub, GitLab, Gitea or MatGit with an access token."),
        };
        _table.SelectionChanged += (_, _) => UpdateActions();
        _table.RowActivated += (_, row) => ShowEdit((HostingAccount)row);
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
            if (result?.Select is { } id && _accounts.FirstOrDefault(account => account.Id == id) is { } saved)
            {
                _table.SelectedItem = saved;
            }
        };
        _toolbar.Changed += (_, _) => Show();
        _newButton.Click += (_, _) => ShowNew();
        _editButton.Click += (_, _) =>
        {
            if (Selected() is { } account)
            {
                ShowEdit(account);
            }
        };
        _testButton.Click += async (_, _) => await TestAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _listView = PageLayout.List(T("Konten", "Accounts"),
            T("Deine Konten bei GitHub, GitLab, Gitea und MatGit – für Pull Requests, zum Klonen und für die Anmeldung beim Abrufen und Pushen. Das Token bleibt auf diesem Computer.", "Your accounts at GitHub, GitLab, Gitea and MatGit – for pull requests, cloning and signing in when you fetch and push. The token stays on this computer."),
            _toolbar, _message, _table, new ActionBar { Children = { _newButton, _editButton, _testButton, _deleteButton } }, _count);
        Content = _listView;
        DataEvents.Changed += (_, _) => Ui.Post(Refresh);
        Load();
    }

    public DataTable Table => _table;

    public InfoBar Message => _message;

    public AccountForm Form => _form;

    public ListToolbar Toolbar => _toolbar;

    public Button NewButton => _newButton;

    public Button EditButton => _editButton;

    public Button TestButton => _testButton;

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

    public void ShowNew(HostingKind kind = HostingKind.GitHub)
    {
        Content = _form;
        _form.Load(null, new AccountInput { Kind = kind, Name = Texts.HostingKindName(kind), BaseUrl = AccountService.DefaultBaseUrl(kind) });
    }

    public void ShowEdit(HostingAccount account)
    {
        Content = _form;
        _form.Load(account, AccountService.ToInput(account));
    }

    private static string Address(HostingAccount account) => account.Kind switch
    {
        HostingKind.GitHub when account.BaseUrl.Length == 0 => "github.com",
        _ => account.BaseUrl.Length > 0 ? account.BaseUrl.Replace("https://", "", StringComparison.OrdinalIgnoreCase) : AccountService.DefaultBaseUrl(account.Kind).Replace("https://", "", StringComparison.OrdinalIgnoreCase),
    };

    private static Control TokenCell(HostingAccount account)
    {
        if (AccountService.HasToken(account))
        {
            return new IconLabel { Icon = "check-circle", Text = T("Gespeichert", "Saved"), IconSize = 14, Spacing = 6 }.Use(TextBlock.ForegroundProperty, "Mat.SuccessText");
        }

        var missing = new IconLabel { Icon = "alert", Text = T("Fehlt auf diesem Computer", "Missing on this computer"), IconSize = 14, Spacing = 6 }.Use(TextBlock.ForegroundProperty, "Mat.WarningText");
        ToolTip.SetTip(missing, T("Tokens gehen nie in die Cloud: unter „Bearbeiten › Zugang“ trägst du es hier ein.", "Tokens never go to the cloud: enter it here under “Edit › Access”."));
        return missing;
    }

    private void Load()
    {
        _accounts = AccountService.List();
        Show();
    }

    private void Show()
    {
        IEnumerable<HostingAccount> shown = _accounts.Where(account => _toolbar.Matches(account.Name, account.UserName, account.BaseUrl, Texts.HostingKindName(account.Kind)));
        shown = _toolbar.FilterIndex switch
        {
            >= 1 and <= 4 => shown.Where(account => account.Kind == (HostingKind)(_toolbar.FilterIndex - 1)),
            5 => shown.Where(account => !AccountService.HasToken(account)),
            _ => shown,
        };
        var byName = StringComparer.CurrentCultureIgnoreCase;
        shown = _toolbar.SortIndex switch
        {
            1 => shown.OrderBy(account => account.Kind).ThenBy(account => account.Name, byName),
            2 => shown.OrderByDescending(account => account.UpdateDate),
            _ => shown.OrderBy(account => account.Name, byName),
        };
        var list = shown.ToList();
        _table.Items = list.Cast<object>().ToList();
        _count.Text = list.Count == _accounts.Count ? Texts.Count(list.Count, T("Konto", "account"), T("Konten", "accounts")) : F("{0} von {1}", "{0} of {1}", list.Count, _accounts.Count);
        UpdateActions();
    }

    private HostingAccount? Selected() => _table.SelectedItems.Count == 1 ? _table.SelectedItem as HostingAccount : null;

    private void UpdateActions()
    {
        var selected = Selected();
        var locked = AccessPolicy.IsConfigurationLocked;
        _newButton.IsEnabled = !locked;
        _editButton.IsEnabled = selected is not null;
        _testButton.IsEnabled = selected is not null && AccountService.HasToken(selected) && !AccessPolicy.IsNetworkDisabled;
        _deleteButton.IsEnabled = selected is not null && !locked;
    }

    private async Task TestAsync()
    {
        if (Selected() is not { } account)
        {
            return;
        }

        _testButton.IsEnabled = false;
        _message.Show(F("Frage {0} …", "Asking {0} …", Texts.HostingKindName(account.Kind)), InfoSeverity.Info);
        try
        {
            _message.Show(F("„{0}“: {1}.", "“{0}”: {1}.", account.Name, await AccountService.TestAsync(account.Id)), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(F("„{0}“: {1}", "“{0}”: {1}", account.Name, exception.Message), InfoSeverity.Error);
        }
        finally
        {
            UpdateActions();
        }
    }

    private async Task DeleteAsync()
    {
        if (Selected() is not { } account)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Konto löschen?", "Delete account?"),
                F("„{0}“ wird gelöscht – auf allen deinen Computern –, sein Token auf diesem Computer auch. Beim Hoster bleibt alles, wie es ist; widerrufe das Token dort, wenn du es nicht mehr brauchst.", "“{0}” will be deleted – on all your computers – and its token on this computer too. Everything at the host stays as it is; revoke the token there if you no longer need it.", account.Name),
                T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        try
        {
            AccountService.Delete(account.Id);
            _message.Show(F("„{0}“ ist gelöscht.", "“{0}” was deleted.", account.Name), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }

        Load();
    }
}

/// <summary>
/// The create/update page of an account: tabs Allgemein (kind, name, address – hidden for GitHub, prefilled for GitLab –, user name) | Zugang
/// (the token: empty keeps the stored one; where to create it at this hoster; "Verbindung testen"). Buttons Speichern, Zurück … Löschen.
/// </summary>
public sealed class AccountForm : UserControl
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TabControl _tabs = new();
    private readonly ComboBox _kind = new() { MinWidth = 240 };
    private readonly TextBox _name = FormFields.TextBox(T("z. B. GitHub privat", "e.g. GitHub personal"));
    private readonly TextBox _baseUrl = FormFields.TextBox("https://git.example.com");
    private readonly TextBox _userName = FormFields.TextBox(T("Dein Benutzername beim Hoster", "Your user name at the host"));
    private readonly TextBox _token = ShellNames.SecretBox();
    private readonly CheckBox _forgetToken = FormFields.Check(T("Token von diesem Computer entfernen", "Remove the token from this computer"));
    private readonly TextBlock _tokenState = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _tokenHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _tokenPageButton = PageLayout.Button("external", T("Token-Seite öffnen", "Open token page"));
    private readonly Button _testButton = PageLayout.Button("plug", T("Verbindung testen", "Test connection"));
    private readonly MatFormField _baseUrlField;
    private readonly MatFormField _tokenField;
    private readonly Button _saveButton = PageLayout.Primary("save", T("Speichern", "Save"));
    private readonly Button _deleteButton = PageLayout.Delete();
    private HostingAccount? _account;
    private HostingKind _shownKind;

    public AccountForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _kind.Named(T("Art", "Type"));
        _name.Named("Name");
        _baseUrl.Named(T("Adresse", "Address"));
        _userName.Named(T("Benutzername", "User name"));
        _token.Named("Token");
        _tokenHint.Themed("MatText.Muted");
        _kind.ItemsSource = Enum.GetValues<HostingKind>().Select(Texts.HostingKindName).ToList();
        _kind.SelectionChanged += (_, _) => KindChanged();
        _baseUrlField = FormFields.Field(T("Adresse", "Address"), _baseUrl, nameof(AccountInput.BaseUrl));
        _tokenField = FormFields.Field(T("Zugriffstoken", "Access token"), _token, nameof(AccountInput.Token));
        _tokenPageButton.Click += (_, _) =>
        {
            if (Texts.TokenPage(SelectedKind, (_baseUrl.Text ?? "").Trim()) is { } page)
            {
                Ui.OpenExternal(page);
            }
        };
        _testButton.Click += async (_, _) => await TestAsync();
        _forgetToken.IsCheckedChanged += (_, _) => _token.IsEnabled = _forgetToken.IsChecked != true;

        var general = FormFields.Column(
            FormFields.Field(T("Art", "Type"), _kind, nameof(AccountInput.Kind)),
            FormFields.Field(T("Name", "Name"), _name, nameof(AccountInput.Name), T("So heißt das Konto in ThixGit.", "What the account is called in ThixGit.")),
            _baseUrlField,
            FormFields.Field(T("Benutzername", "User name"), _userName, nameof(AccountInput.UserName), T("Für die Anmeldung von git (leer: ThixGit nimmt den üblichen Namen für Tokens).", "For git's sign-in (empty: ThixGit uses the usual name for tokens).")));
        var hint = new Border
        {
            Margin = new Thickness(0, 0, 0, 16),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { _tokenState, _tokenHint, new ActionBar { Margin = new Thickness(0, 2, 0, 0), Children = { _tokenPageButton } } },
            },
        }.Themed("MatCard");
        var access = FormFields.Column(hint, _tokenField, _forgetToken, new ActionBar { Margin = new Thickness(0, 8, 0, 0), Children = { _testButton } });
        _tabs.ItemsSource = new[] { PageLayout.Tab(T("Allgemein", "General"), general), PageLayout.Tab(T("Zugang", "Access"), access) };

        _saveButton.IsDefault = true;
        _saveButton.Click += (_, _) =>
        {
            if (Save() is { } saved)
            {
                Closed?.Invoke(this, new FormResult(F("„{0}“ ist gespeichert.", "“{0}” was saved.", saved.Name), saved.Id));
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

    public ComboBox KindChoice => _kind;

    public TextBox NameBox => _name;

    public TextBox BaseUrlBox => _baseUrl;

    public MatFormField BaseUrlField => _baseUrlField;

    public TextBox UserNameBox => _userName;

    public TextBox TokenBox => _token;

    public MatFormField TokenField => _tokenField;

    public CheckBox ForgetTokenBox => _forgetToken;

    public string TokenState => _tokenState.Text ?? "";

    public string TokenHint => _tokenHint.Text ?? "";

    public Button TestButton => _testButton;

    public Button SaveButton => _saveButton;

    public Button DeleteButton => _deleteButton;

    public HostingKind SelectedKind => (HostingKind)Math.Max(0, _kind.SelectedIndex);

    public void Load(HostingAccount? account, AccountInput input)
    {
        _account = account;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        _shownKind = input.Kind;
        _kind.SelectedIndex = (int)input.Kind;
        _name.Text = input.Name;
        _baseUrl.Text = input.BaseUrl;
        _userName.Text = input.UserName;
        _token.Text = "";
        _forgetToken.IsChecked = false;
        _title.Text = account is null ? T("Neues Konto", "New account") : account.Name;
        _subtitle.Text = account is null
            ? T("Ein Konto bei einem Hoster, angemeldet mit einem persönlichen Zugriffstoken.", "An account at a host, signed in with a personal access token.")
            : $"{Texts.HostingKindName(account.Kind)}{(account.UserName.Length > 0 ? $" · {account.UserName}" : "")} · {Texts.CloudState(account.SyncState)}";
        _deleteButton.IsVisible = account is not null;
        var locked = AccessPolicy.IsConfigurationLocked;
        _saveButton.IsEnabled = _deleteButton.IsEnabled = !locked;
        _tabs.SelectedIndex = 0;
        ShowKind();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => (account is null ? (Control)_kind : _name).Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    public AccountInput Read()
    {
        var token = _forgetToken.IsChecked == true ? "" : (_token.Text ?? "").Trim();
        return new AccountInput
        {
            Kind = SelectedKind,
            Name = _name.Text ?? "",
            BaseUrl = SelectedKind == HostingKind.GitHub ? "" : _baseUrl.Text ?? "",
            UserName = _userName.Text ?? "",
            Token = _forgetToken.IsChecked == true ? "" : token.Length > 0 ? token : null,
        };
    }

    public HostingAccount? Save()
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        try
        {
            var input = Read();
            var account = _account is null ? AccountService.Create(input) : AccountService.Update(_account.Id, input);
            _account = account;
            return account;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
            return null;
        }
    }

    /// <summary>"Verbindung testen": saves what is typed, then asks the hoster who the token belongs to.</summary>
    public async Task TestAsync()
    {
        if (Save() is not { } account)
        {
            return;
        }

        _token.Text = "";
        ShowKind();
        _testButton.IsEnabled = false;
        _message.Show(F("Frage {0} …", "Asking {0} …", Texts.HostingKindName(account.Kind)), InfoSeverity.Info);
        try
        {
            _message.Show($"{await AccountService.TestAsync(account.Id)}.", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            _message.Hide();
            PageLayout.ShowError(this, _tabs, _message, exception);
        }
        finally
        {
            _testButton.IsEnabled = !AccessPolicy.IsNetworkDisabled;
        }
    }

    /// <summary>A new kind: GitLab gets gitlab.com, GitHub needs no address; a name that was the old kind's follows.</summary>
    private void KindChanged()
    {
        var kind = SelectedKind;
        if (kind == _shownKind)
        {
            return;
        }

        var previous = _shownKind;
        _shownKind = kind;
        var address = (_baseUrl.Text ?? "").Trim();
        if (address.Length == 0 || address == AccountService.DefaultBaseUrl(previous))
        {
            _baseUrl.Text = AccountService.DefaultBaseUrl(kind);
        }

        if ((_name.Text ?? "").Trim() is var name && (name.Length == 0 || name == Texts.HostingKindName(previous)))
        {
            _name.Text = Texts.HostingKindName(kind);
        }

        ShowKind();
    }

    private void ShowKind()
    {
        var kind = SelectedKind;
        _baseUrlField.IsVisible = kind != HostingKind.GitHub;
        _baseUrlField.Hint = kind switch
        {
            HostingKind.GitLab => T("gitlab.com oder die Adresse deines eigenen GitLab.", "gitlab.com or the address of your own GitLab."),
            HostingKind.MatGit => T("Die Adresse deines MatGit, z. B. https://git.example.com.", "The address of your MatGit, e.g. https://git.example.com."),
            _ => T("Die Adresse deines Gitea-Servers, z. B. https://gitea.example.com.", "The address of your Gitea server, e.g. https://gitea.example.com."),
        };
        _tokenHint.Text = Texts.TokenHint(kind);
        _tokenPageButton.IsVisible = Texts.TokenPage(kind, (_baseUrl.Text ?? "").Trim()) is not null;
        var hasToken = _account is not null && AccountService.HasToken(_account);
        _tokenState.Text = _account is null ? T("Noch kein Token", "No token yet") : hasToken ? T("Token auf diesem Computer gespeichert", "Token saved on this computer") : T("Token fehlt auf diesem Computer", "Token missing on this computer");
        _tokenField.Hint = hasToken
            ? T("Leer lassen = behalten. Das Token bleibt geschützt auf diesem Computer und geht nie in die Cloud.", "Leave empty to keep it. The token stays protected on this computer and never goes to the cloud.")
            : T("Bleibt geschützt auf diesem Computer (Windows: DPAPI, macOS und Linux: Schlüsselbund) und geht nie in die Cloud.", "Stays protected on this computer (Windows: DPAPI, macOS and Linux: keychain) and never goes to the cloud.");
        _token.Watermark = hasToken ? T("●●●●●●●● (gespeichert)", "●●●●●●●● (saved)") : T("Token einfügen", "Paste token");
        _forgetToken.IsVisible = hasToken;
        if (!hasToken)
        {
            // nothing left to remove (e.g. "Verbindung testen" saved the removal): a hidden tick must not keep the token box locked
            _forgetToken.IsChecked = false;
            _token.IsEnabled = true;
        }

        _testButton.IsEnabled = !AccessPolicy.IsNetworkDisabled;
    }

    private async Task DeleteAsync()
    {
        if (_account is not { } account)
        {
            return;
        }

        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Konto löschen?", "Delete account?"),
                F("„{0}“ wird gelöscht – auf allen deinen Computern –, sein Token auf diesem Computer auch.", "“{0}” will be deleted – on all your computers – and its token on this computer too.", account.Name), T("Löschen", "Delete"), isDestructive: true))
        {
            return;
        }

        try
        {
            AccountService.Delete(account.Id);
            Closed?.Invoke(this, new FormResult(F("„{0}“ ist gelöscht.", "“{0}” was deleted.", account.Name), null));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
