using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
/// The frame of the small dialogs of a repository view (Branch, Tag, Push, Reset, Stash, Pull Request): a heading, a muted sentence, the
/// fields (MatFormField, errors of the business layer at their field), a message, the buttons below left (positive to negative; Esc
/// cancels). <see cref="AcceptAsync"/> does the work (tests call it directly); the dialog closes when it worked.
/// </summary>
public abstract class RepositoryDialog : MatWindow
{
    private readonly List<MatFormField> _fields = [];
    private readonly StackPanel _body = new();
    private bool _isBusy;

    protected RepositoryDialog(string root, string title, string intro, double width = 500)
    {
        Root = root;
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        CancelButton.Click += (_, _) => Close();
        AcceptButton.Click += async (_, _) => await AcceptAsync();
        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
        var text = new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18), IsVisible = intro.Length > 0 }
            .Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
        Message.Margin = new Thickness(0, 4, 0, 12);
        Content = new StackPanel
        {
            Margin = new Thickness(24, 22, 24, 22),
            Children = { heading, text, _body, Message, new ActionBar { Children = { AcceptButton, CancelButton } } },
        };
        Opened += (_, _) => Dispatcher.UIThread.Post(() => FirstFocus?.Focus(), DispatcherPriority.Loaded);
    }

    public string Root { get; }

    /// <summary>True when the dialog did its work (or gave its result) and closed.</summary>
    public bool Accepted { get; private set; }

    public InfoBar Message { get; } = new();

    public Button AcceptButton { get; } = PageLayout.Primary("check", "OK");

    public Button CancelButton { get; } = PageLayout.Named(new Button { Content = new IconLabel { Icon = "x", Text = MatLanguage.T("Abbrechen", "Cancel") }, IsCancel = true }, MatLanguage.T("Abbrechen", "Cancel"));

    /// <summary>The control that gets the focus when the dialog opens.</summary>
    protected Control? FirstFocus { get; set; }

    /// <summary>Sets the words and icon of the positive button (and makes it red for a destructive action).</summary>
    protected void SetAccept(string icon, string text, bool destructive = false)
    {
        AcceptButton.Content = new IconLabel { Icon = icon, Text = text };
        AutomationProperties.SetName(AcceptButton, text);
        AcceptButton.Theme = Ui.Theme(destructive ? "MatButton.Danger" : "MatButton.Primary");
        AcceptButton.IsDefault = !destructive;
    }

    /// <summary>Adds a labelled field; <paramref name="field"/> is the name the business layer gives its errors.</summary>
    protected MatFormField AddField(string label, Control content, string field, string? hint = null)
    {
        var formField = FormFields.Field(label, content, field, hint);
        _fields.Add(formField);
        _body.Children.Add(formField);
        return formField;
    }

    /// <summary>A field placed by the dialog itself (side by side with another) that shows the errors of its name.</summary>
    protected MatFormField Register(MatFormField formField)
    {
        _fields.Add(formField);
        return formField;
    }

    /// <summary>Adds any control between the fields (a switch, a warning).</summary>
    protected T Add<T>(T control) where T : Control
    {
        _body.Children.Add(control);
        return control;
    }

    /// <summary>The error shown at a field (tests).</summary>
    public string? ErrorOf(string field) => _fields.FirstOrDefault(item => string.Equals(FormErrors.GetField(item), field, StringComparison.OrdinalIgnoreCase))?.Error;

    /// <summary>Shows a message at its field (or in the message when no field has that name); null clears every field.</summary>
    protected void ShowFieldError(string? field, string? message)
    {
        MatFormField? target = null;
        foreach (var formField in _fields)
        {
            formField.Error = null;
            if (field is not null && string.Equals(FormErrors.GetField(formField), field, StringComparison.OrdinalIgnoreCase) && formField.IsVisible)
            {
                target = formField;
            }
        }

        if (message is null)
        {
            return;
        }

        if (target is null)
        {
            Message.Show(message, InfoSeverity.Error);
            return;
        }

        target.Error = message;
    }

    /// <summary>Does the work: true closes the dialog. Errors go to their field or the message – never a crash.</summary>
    public async Task<bool> AcceptAsync()
    {
        if (_isBusy)
        {
            return false;
        }

        ShowFieldError(null, null);
        Message.Hide();
        _isBusy = true;
        AcceptButton.IsEnabled = false;
        try
        {
            if (!await RunAsync())
            {
                return false;
            }

            Accepted = true;
            if (IsVisible)
            {
                Close();
            }

            return true;
        }
        catch (BusinessException exception)
        {
            ShowFieldError(exception.Field, exception.Message);
            return false;
        }
        catch (GitException exception)
        {
            Message.Show(exception.Message, InfoSeverity.Error);
            return false;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or HttpRequestException)
        {
            Message.Show(exception.Message, InfoSeverity.Error);
            return false;
        }
        finally
        {
            _isBusy = false;
            AcceptButton.IsEnabled = true;
        }
    }

    /// <summary>The work of the dialog (validate, call the business layer); false keeps it open.</summary>
    protected abstract Task<bool> RunAsync();

    /// <summary>A switch with its words.</summary>
    protected static CheckBox Check(string text, bool isChecked) => new() { Content = text, IsChecked = isChecked, Margin = new Thickness(0, 0, 0, 10) };
}

/// <summary>
/// "Branch erstellen": the name (checked while typing – git's rules, not taken yet), the start point (a branch, tag or commit) and "Danach
/// auschecken". Creates the branch with GitService.CreateBranchAsync.
/// </summary>
public sealed class BranchDialog : RepositoryDialog
{
    private readonly HashSet<string> _existing;
    private readonly DispatcherTimer _check = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _checkVersion;

    public BranchDialog(string root, string startPoint, string startLabel, IEnumerable<string> existingBranches)
        : base(root, T("Branch erstellen", "Create branch"), F("Der neue Branch beginnt bei {0}.", "The new branch starts at {0}.", startLabel))
    {
        _existing = new HashSet<string>(existingBranches, StringComparer.Ordinal);
        AutomationProperties.SetName(NameBox, "Name");
        AutomationProperties.SetName(StartBox, T("Startpunkt", "Start point"));
        StartBox.Text = startPoint;
        StartBox.FontFamily = MatTheme.MonoFont();
        AddField("Name", NameBox, "name", T("z. B. feature/anmeldung – Schrägstriche gruppieren Branches.", "e.g. feature/sign-in – slashes group branches."));
        AddField(T("Startpunkt", "Start point"), StartBox, "startPoint", T("Ein Branch, ein Tag oder ein Commit (SHA).", "A branch, a tag or a commit (SHA)."));
        Add(CheckoutBox);
        SetAccept("plus", T("Branch erstellen", "Create branch"));
        FirstFocus = NameBox;
        NameBox.TextChanged += (_, _) =>
        {
            _check.Stop();
            _check.Start();
        };
        _check.Tick += async (_, _) =>
        {
            _check.Stop();
            await CheckNameAsync();
        };
    }

    public TextBox NameBox { get; } = FormFields.TextBox(T("Name des Branches", "Branch name"));

    public TextBox StartBox { get; } = FormFields.TextBox();

    public CheckBox CheckoutBox { get; } = Check(T("Danach auschecken", "Check out afterwards"), true);

    /// <summary>The branch that was created (after <see cref="RepositoryDialog.AcceptAsync"/>).</summary>
    public string? CreatedName { get; private set; }

    /// <summary>The live check of the name: empty is fine while typing, a name git refuses or one that exists shows at the field.</summary>
    public async Task CheckNameAsync()
    {
        var version = ++_checkVersion;
        var name = (NameBox.Text ?? "").Trim();
        string? error = null;
        if (name.Length > 0)
        {
            if (_existing.Contains(name))
            {
                error = F("Den Branch „{0}“ gibt es schon.", "The branch “{0}” already exists.", name);
            }
            else if (!await GitService.IsValidBranchNameAsync(Root, name))
            {
                error = T("Das ist kein gültiger Branch-Name (keine Leerzeichen, kein „..“, „~“, „^“, „:“ oder „\\“).", "That is not a valid branch name (no spaces, no “..”, “~”, “^”, “:” or “\\”).");
            }
        }

        if (version == _checkVersion)
        {
            ShowFieldError(error is null ? null : "name", error);
        }
    }

    protected override async Task<bool> RunAsync()
    {
        var name = await GitService.ValidateNewBranchNameAsync(Root, NameBox.Text ?? "", "name");
        await GitService.CreateBranchAsync(Root, name, (StartBox.Text ?? "").Trim(), CheckoutBox.IsChecked == true);
        CreatedName = name;
        return true;
    }
}

/// <summary>"Branch umbenennen": the new name (git's rules); renames with GitService.RenameBranchAsync. The upstream stays.</summary>
public sealed class RenameBranchDialog : RepositoryDialog
{
    public RenameBranchDialog(string root, string branch)
        : base(root, T("Branch umbenennen", "Rename branch"), F("Neuer Name für „{0}“. Der Branch auf dem Remote behält seinen Namen.", "New name for “{0}”. The branch on the remote keeps its name.", branch))
    {
        OldName = branch;
        NameBox.Text = branch;
        AutomationProperties.SetName(NameBox, T("Neuer Name", "New name"));
        AddField(T("Neuer Name", "New name"), NameBox, "newName");
        SetAccept("edit", T("Umbenennen", "Rename"));
        FirstFocus = NameBox;
        Opened += (_, _) => NameBox.SelectAll();
    }

    public string OldName { get; }

    public TextBox NameBox { get; } = FormFields.TextBox();

    protected override async Task<bool> RunAsync()
    {
        var name = (NameBox.Text ?? "").Trim();
        if (name == OldName)
        {
            return true;
        }

        await GitService.RenameBranchAsync(Root, OldName, name);
        return true;
    }
}
