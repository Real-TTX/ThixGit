using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;
using ThixGit.Dialogs;

namespace ThixGit.Pages;

/// <summary>What a form says when it closes: the message for the list and the row to select.</summary>
public sealed record FormResult(string Message, Guid? Select);

/// <summary>
/// The create/update page of a repository: tabs Allgemein (name, description, group, colour, favourite, the folder on this computer) | Remote
/// (origin's address, the default branch) | Profil (the Git identity, "Profil jetzt anwenden"). Buttons Speichern, Öffnen, Zurück … Entfernen
/// (the record only – the folder stays).
/// </summary>
public sealed class RepositoryForm : UserControl
{
    private readonly TextBlock _title = new();
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly TabControl _tabs = new();
    private readonly TextBox _name = FormFields.TextBox("z. B. ThixGit");
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 72, Watermark = "Wofür ist dieses Repository? (optional)" };
    private readonly ComboBox _group = new() { IsEditable = true, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Keine Gruppe" };
    private readonly WrapPanel _colors = new() { Orientation = Orientation.Horizontal };
    private readonly CheckBox _favorite = FormFields.Check("Favorit – steht oben in der Liste");
    private readonly TextBox _folder = FormFields.TextBox("Ordner auf diesem Computer");
    private readonly Button _pickFolder = PageLayout.Button("folder-open", "Auswählen …");
    private readonly TextBox _remote = FormFields.TextBox("https://github.com/name/repository.git", mono: true);
    private readonly TextBox _defaultBranch = FormFields.TextBox("main");
    private readonly ComboBox _profile = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _profileNote = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _profileIdentity = new() { FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly TextBlock _profileSigning = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly StackPanel _profileFacts = new() { Spacing = 3 };
    private readonly Button _applyProfileButton = PageLayout.Button("user-circle", "Profil jetzt anwenden");
    private readonly Button _saveButton = PageLayout.Primary("save", "Speichern");
    private readonly Button _openButton = PageLayout.Button("folder-open", "Öffnen");
    private readonly Button _deleteButton = PageLayout.Delete("Entfernen");
    private RepositoryRecord? _record;
    private string _color = "";
    private IReadOnlyList<GitProfile> _profiles = [];

    public RepositoryForm()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _name.Named("Name");
        _description.Named("Beschreibung");
        _group.Named("Gruppe");
        _folder.Named("Ordner");
        _remote.Named("Remote-Adresse");
        _defaultBranch.Named("Standard-Branch");
        _profile.Named("Profil");
        _profileNote.Themed("MatText.Muted");
        _profileSigning.Themed("MatText.Muted");
        _profileFacts.Children.Add(_profileIdentity);
        _profileFacts.Children.Add(_profileSigning);
        Grid.SetColumn(_profileFacts, 1);
        PickFolder = Pickers.For(this, "Repository-Ordner wählen");

        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { _folder } };
        Grid.SetColumn(_pickFolder, 1);
        folderRow.Children.Add(_pickFolder);
        _pickFolder.Click += async (_, _) =>
        {
            if (await PickFolder(_folder.Text is { Length: > 0 } current ? current : RepositoryService.CloneFolder()) is { } picked)
            {
                _folder.Text = picked;
            }
        };

        var general = FormFields.Column(
            FormFields.Field("Name", _name, nameof(RepositoryInput.Name)),
            FormFields.Field("Beschreibung", _description, nameof(RepositoryInput.Description)),
            FormFields.Field("Gruppe", _group, nameof(RepositoryInput.Group), "Eine vorhandene wählen oder eine neue eintippen – die Liste filtert und sortiert danach."),
            FormFields.Field("Farbe", _colors, nameof(RepositoryInput.Color), "Markiert das Repository in der Liste und in der Auswahl oben in der Titelleiste."),
            _favorite,
            FormFields.Field("Ordner auf diesem Computer", folderRow, nameof(RepositoryInput.LocalPath),
                "Jeder Computer hat seinen eigenen Ordner – die anderen behalten ihren. Leer: nicht auf diesem Computer."));
        var remote = FormFields.Column(
            FormFields.Field("Remote-Adresse (origin)", _remote, nameof(RepositoryInput.RemoteUrl),
                "Damit klonen deine anderen Computer das Repository. Ohne Passwort oder Token – die Anmeldung übernimmt ein Konto."),
            FormFields.Field("Standard-Branch", _defaultBranch, nameof(RepositoryInput.DefaultBranch), "Der Haupt-Branch, z. B. main – Ziel von Pull Requests."));
        _applyProfileButton.Click += async (_, _) => await ApplyProfileAsync();
        var profile = FormFields.Column(
            FormFields.Field("Profil", _profile, nameof(RepositoryInput.ProfileId), "Name, E-Mail und Signatur der Commits in diesem Repository."),
            new Border
            {
                Margin = new Thickness(0, 4, 0, 16),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    ColumnSpacing = 14,
                    Children =
                    {
                        new MatIcon { Icon = "user-circle", Size = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) }.Use(MatIcon.ForegroundProperty, "Mat.AccentText"),
                        _profileFacts,
                    },
                },
            }.Themed("MatCard"),
            _profileNote,
            new ActionBar { Margin = new Thickness(0, 10, 0, 0), Children = { _applyProfileButton } });
        _tabs.ItemsSource = new[] { PageLayout.Tab("Allgemein", general), PageLayout.Tab("Remote", remote), PageLayout.Tab("Profil", profile) };
        _profile.SelectionChanged += (_, _) => ShowProfileNote();

        _saveButton.IsDefault = true;
        _saveButton.Click += async (_, _) =>
        {
            if (await SaveAsync() is { } saved)
            {
                Closed?.Invoke(this, new FormResult($"„{saved.Name}“ ist gespeichert.", saved.Id));
            }
        };
        _openButton.Click += (_, _) =>
        {
            if (_record is { } record && RepositoryService.ExistsHere(record))
            {
                OpenRequested?.Invoke(this, record);
            }
        };
        var back = PageLayout.Back();
        back.Click += (_, _) => Closed?.Invoke(this, null);
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, _tabs,
            new ActionBar { Children = { _saveButton, _openButton, back, _deleteButton } });
        ActualThemeVariantChanged += (_, _) => BuildColors();
    }

    public event EventHandler<FormResult?>? Closed;

    /// <summary>"Öffnen": the repository should open as a tab.</summary>
    public event EventHandler<RepositoryRecord>? OpenRequested;

    /// <summary>Picks a folder (tests give their own; null = cancelled).</summary>
    public Func<string, Task<string?>> PickFolder { get; set; }

    /// <summary>Asks before the repository leaves the list (tests answer and read the question; null: the dialog).</summary>
    public Func<string, Task<bool>>? ConfirmRemove { get; set; }

    /// <summary>How a folder is shown in the subtitle (the snapshots show a typical one).</summary>
    public Func<string, string> PathDisplay { get; set; } = path => path;

    public TabControl Tabs => _tabs;

    public InfoBar Message => _message;

    public TextBox NameBox => _name;

    public TextBox DescriptionBox => _description;

    public ComboBox GroupBox => _group;

    public CheckBox FavoriteBox => _favorite;

    public TextBox FolderBox => _folder;

    public TextBox RemoteBox => _remote;

    public TextBox DefaultBranchBox => _defaultBranch;

    public ComboBox ProfileChoice => _profile;

    public Button ApplyProfileButton => _applyProfileButton;

    public Button SaveButton => _saveButton;

    public Button OpenButton => _openButton;

    public Button DeleteButton => _deleteButton;

    /// <summary>The colour chosen ("" = none, else the index in the data palette).</summary>
    public string Color
    {
        get => _color;
        set
        {
            _color = value;
            BuildColors();
        }
    }

    public void Load(RepositoryRecord? record, RepositoryInput input)
    {
        _record = record;
        _message.Hide();
        FormErrors.ShowError(this, null, "");
        _name.Text = input.Name;
        _description.Text = input.Description;
        _group.ItemsSource = RepositoryService.Groups();
        _group.Text = input.Group;
        _group.SelectedItem = RepositoryService.Groups().FirstOrDefault(group => string.Equals(group, input.Group, StringComparison.CurrentCultureIgnoreCase));
        _favorite.IsChecked = input.IsFavorite;
        _folder.Text = input.LocalPath;
        _remote.Text = input.RemoteUrl;
        _defaultBranch.Text = input.DefaultBranch;
        Color = input.Color;
        _profiles = ProfileService.List();
        var defaultProfile = ProfileService.Default();
        var choices = new List<string> { defaultProfile is null ? "Standardprofil (noch keins angelegt)" : $"Standardprofil ({defaultProfile.DisplayName})" };
        choices.AddRange(_profiles.Select(each => $"{each.DisplayName} · {each.Email}"));
        _profile.ItemsSource = choices;
        var index = input.ProfileId is { } id ? _profiles.ToList().FindIndex(each => each.Id == id) : -1;
        _profile.SelectedIndex = index + 1;

        var here = record is not null && RepositoryService.ExistsHere(record);
        _title.Text = record is null ? "Repository hinzufügen" : record.Name;
        _subtitle.Text = record is null
            ? "Ein Ordner dieses Computers – oder nur der Eintrag mit seiner Remote-Adresse, zum Klonen auf einem anderen Computer."
            : here ? $"{PathDisplay(RepositoryService.LocalPath(record)!)} · {Texts.CloudState(record.SyncState)}"
            : $"Nicht auf diesem Computer · {Texts.CloudState(record.SyncState)}";
        _deleteButton.IsVisible = record is not null;
        _openButton.IsVisible = here;
        var locked = AccessPolicy.IsConfigurationLocked;
        _saveButton.IsEnabled = _deleteButton.IsEnabled = !locked;
        _tabs.SelectedIndex = 0;
        ShowProfileNote();
        Dispatcher.UIThread.Post(() => _name.Focus(), DispatcherPriority.Loaded);
    }

    public RepositoryInput Read() => new()
    {
        Name = _name.Text ?? "",
        Description = _description.Text ?? "",
        Group = (_group.Text ?? _group.SelectedItem as string ?? "").Trim(),
        Color = _color,
        IsFavorite = _favorite.IsChecked == true,
        RemoteUrl = _remote.Text ?? "",
        DefaultBranch = _defaultBranch.Text ?? "",
        ProfileId = _profile.SelectedIndex > 0 && _profile.SelectedIndex - 1 < _profiles.Count ? _profiles[_profile.SelectedIndex - 1].Id : null,
        LocalPath = (_folder.Text ?? "").Trim(),
    };

    public async Task<RepositoryRecord?> SaveAsync()
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        _saveButton.IsEnabled = false;
        try
        {
            var input = Read();
            var record = _record is null ? await RepositoryService.CreateAsync(input) : await RepositoryService.UpdateAsync(_record.Id, input);
            _record = record;
            return record;
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
            return null;
        }
        finally
        {
            _saveButton.IsEnabled = !AccessPolicy.IsConfigurationLocked;
        }
    }

    /// <summary>Saves, then writes the profile's identity into the repository's own git config.</summary>
    public async Task ApplyProfileAsync()
    {
        if (await SaveAsync() is not { } record)
        {
            return;
        }

        try
        {
            await RepositoryService.ApplyProfileAsync(record.Id);
            var profile = (record.ProfileId is { } id ? ProfileService.Get(id) : null) ?? ProfileService.Default();
            _message.Show($"„{profile?.DisplayName}“ gilt jetzt in „{record.Name}“ (user.name, user.email{(profile?.SigningFormat is SigningFormat.None or null ? "" : ", Signierschlüssel")}).", InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            PageLayout.ShowError(this, _tabs, _message, exception);
        }
        catch (Core.Git.GitException exception)
        {
            _message.Show($"{exception.Message} ({exception.Details.Trim()})", InfoSeverity.Error);
        }
    }

    private void ShowProfileNote()
    {
        var chosen = _profile.SelectedIndex > 0 && _profile.SelectedIndex - 1 < _profiles.Count ? _profiles[_profile.SelectedIndex - 1] : ProfileService.Default();
        _profileIdentity.Text = chosen is null ? "Noch kein Profil" : $"{chosen.UserName} <{chosen.Email}>";
        _profileSigning.Text = chosen is null
            ? "Unter „Profile“ legst du deine Git-Identitäten an. Bis dahin gilt die globale Git-Konfiguration."
            : chosen.SigningFormat == SigningFormat.None ? "Commits werden nicht signiert." : $"Commits werden signiert ({Texts.SigningFormatName(chosen.SigningFormat)}).";
        _profileNote.Text = "„Profil jetzt anwenden“ schreibt Name, E-Mail und Signatur in die Git-Konfiguration dieses Repositorys.";
        _applyProfileButton.IsEnabled = chosen is not null && _record is not null && RepositoryService.ExistsHere(_record);
    }

    private void BuildColors()
    {
        _colors.Children.Clear();
        _colors.Children.Add(Swatch("", null));
        foreach (var color in DataPalette.Colors)
        {
            _colors.Children.Add(Swatch(color.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), color));
        }
    }

    private Button Swatch(string value, PaletteColor? color)
    {
        var selected = _color == value;
        var dot = new Ellipse { Width = 20, Height = 20 };
        if (color is not null)
        {
            dot.Fill = DataColors.Brush(color.Index);
        }
        else
        {
            dot.StrokeThickness = 1.5;
            dot.Use(Shape.StrokeProperty, "Mat.BorderStrong");
        }

        var face = new Panel { Width = 20, Height = 20, Children = { dot } };
        if (selected)
        {
            var check = new MatIcon { Icon = "check", Size = 13, StrokeWidth = 3, HorizontalAlignment = HorizontalAlignment.Center };
            if (color is not null)
            {
                check.Foreground = DataColors.LabelOnFill();
            }
            else
            {
                check.Use(MatIcon.ForegroundProperty, "Mat.Text");
            }

            face.Children.Add(check);
        }

        var ring = new Border { Padding = new Thickness(3), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2), Child = face };
        ring.Use(Border.BorderBrushProperty, selected ? "Mat.FocusRing" : "Mat.Surface");
        var button = new Button { Content = ring, Padding = new Thickness(1), Margin = new Thickness(0, 0, 4, 4) }.Themed("MatButton.Icon");
        var name = color?.Name ?? "Keine Farbe";
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => Color = value;
        return button;
    }

    private async Task DeleteAsync()
    {
        if (_record is not { } record)
        {
            return;
        }

        var question = RepositoryRemoval.Question([record]);
        if (!await (ConfirmRemove ?? (text => ConfirmDialog.AskAsync(Ui.WindowOf(this), "Aus der Liste entfernen?", text, "Entfernen", isDestructive: true)))(question))
        {
            return;
        }

        try
        {
            var folder = RepositoryFolderService.FolderContaining(record);
            RepositoryRemoval.Remove(record);
            Closed?.Invoke(this, new FormResult(RepositoryRemoval.Done([record], [folder]), null));
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
