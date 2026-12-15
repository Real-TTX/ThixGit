using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using MatDesktop;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Models;

namespace ThixGit.Dialogs;

/// <summary>
/// "Neues Repository": the name (the new folder), where it goes (the clone folder of the settings), the first branch (the default of the
/// settings, usually main), a .gitignore from a small built-in list and a README. No commit: the first one is the person's. The repository is
/// then in the list (<see cref="Result"/>) and the caller opens it.
/// </summary>
public sealed class InitDialog : ShellDialog
{
    private readonly TextBox _name = FormFields.TextBox("z. B. mein-projekt");
    private readonly TextBox _folder = FormFields.TextBox();
    private readonly Button _pickFolder = PageLayout.Button("folder-open", "Auswählen …");
    private readonly TextBox _branch = FormFields.TextBox();
    private readonly ComboBox _gitIgnore = new() { MinWidth = 240 };
    private readonly CheckBox _readme = FormFields.Check("README.md mit dem Namen als Überschrift anlegen");
    private readonly TextBlock _where = new() { TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private readonly ShellMessage _message = new();
    private readonly Button _createButton = PageLayout.Primary("plus", "Anlegen");
    private readonly Button _cancelButton = CancelButton();

    public InitDialog(string? folder = null)
        : base("Neues Repository", 560)
    {
        _name.Named("Name");
        _folder.Named("Ablageort");
        _branch.Named("Erster Branch");
        _gitIgnore.Named(".gitignore");
        _where.Themed("MatText.Muted");
        _folder.Text = folder ?? RepositoryService.CloneFolder();
        _branch.Text = SettingsService.Get().DefaultBranchName;
        _gitIgnore.ItemsSource = RepositoryTemplates.GitIgnores.Select(template => template.Name).ToList();
        _gitIgnore.SelectedIndex = 0;
        _readme.IsChecked = true;
        _name.TextChanged += (_, _) => ShowWhere();
        _folder.TextChanged += (_, _) => ShowWhere();
        _pickFolder.Click += async (_, _) =>
        {
            if (await PickFolder(_folder.Text ?? "") is { } picked)
            {
                _folder.Text = picked;
            }
        };

        _createButton.IsDefault = true;
        _createButton.Click += async (_, _) => await CreateAsync();
        _cancelButton.Click += (_, _) => Close();
        var branchAndIgnore = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 16 };
        var branchField = FormFields.Field("Erster Branch", _branch, "InitialBranch");
        var ignoreField = FormFields.Field(".gitignore", _gitIgnore, "GitIgnore");
        _gitIgnore.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(ignoreField, 1);
        branchAndIgnore.Children.Add(branchField);
        branchAndIgnore.Children.Add(ignoreField);

        Content = new StackPanel
        {
            Margin = new Thickness(24, 22),
            Children =
            {
                Heading("Neues Repository"),
                Muted("Ein neuer Ordner mit einem leeren Git-Repository. Den ersten Commit machst du – die neuen Dateien stehen dann in der Staging-Area."),
                _message,
                FormFields.Field("Name", _name, "Name"),
                FormFields.Field("Ablageort", WithPicker(_folder, _pickFolder), "Folder"),
                _where,
                new Border { Height = 14 },
                branchAndIgnore,
                _readme,
                new ActionBar { Margin = new Thickness(0, 10, 0, 0), Children = { _createButton, _cancelButton } },
            },
        };
        ShowWhere();
        Opened += (_, _) => Dispatcher.UIThread.Post(() => _name.Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>The new repository in the list (null: cancelled).</summary>
    public RepositoryRecord? Result { get; private set; }

    public TextBox NameBox => _name;

    public TextBox FolderBox => _folder;

    public TextBox BranchBox => _branch;

    public ComboBox GitIgnoreChoice => _gitIgnore;

    public CheckBox ReadmeBox => _readme;

    public ShellMessage Message => _message;

    public Button CreateButton => _createButton;

    /// <summary>Creates the repository; true when it is in the list (the dialog closes).</summary>
    public async Task<bool> CreateAsync()
    {
        FormErrors.ShowError(this, null, "");
        _message.Hide();
        _createButton.IsEnabled = false;
        try
        {
            var template = RepositoryTemplates.GitIgnores[Math.Max(0, _gitIgnore.SelectedIndex)].Id;
            Result = await RepositoryTemplates.CreateAsync(_folder.Text ?? "", _name.Text ?? "", _branch.Text ?? "", template, _readme.IsChecked == true);
            Close();
            return true;
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                _message.Show(exception.Message, InfoSeverity.Error);
            }
        }
        catch (Exception exception) when (exception is Core.Git.GitException or IOException or UnauthorizedAccessException)
        {
            _message.ShowError(exception);
        }
        finally
        {
            _createButton.IsEnabled = true;
        }

        return false;
    }

    private void ShowWhere()
    {
        var name = (_name.Text ?? "").Trim();
        var folder = (_folder.Text ?? "").Trim();
        _where.Text = name.Length > 0 && folder.Length > 0 ? $"Wird angelegt in {Path.Combine(folder, name)}" : "";
        _where.IsVisible = _where.Text.Length > 0;
    }
}
