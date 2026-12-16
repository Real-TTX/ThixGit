using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using ThixGit.Controls;
using ThixGit.Core.Business;

namespace ThixGit.Dialogs;

/// <summary>
/// "Tag erstellen": the name, a message (with one it is an annotated tag, without a light one) and "Gleich pushen" to a remote. Creates the
/// tag with GitService.CreateTagAsync; the push (network, with progress) is the view's job afterwards (<see cref="PushRemote"/>).
/// </summary>
public sealed class TagDialog : RepositoryDialog
{
    private readonly MatDesktop.MatFormField _remoteField;

    public TagDialog(string root, string sha, string commitLabel, IReadOnlyList<string> remotes)
        : base(root, T("Tag erstellen", "Create tag"), F("Der Tag markiert {0}.", "The tag marks {0}.", commitLabel))
    {
        Sha = sha;
        AutomationProperties.SetName(NameBox, "Name");
        AutomationProperties.SetName(MessageBox, T("Nachricht", "Message"));
        AutomationProperties.SetName(RemoteBox, "Remote");
        MessageBox.AcceptsReturn = true;
        MessageBox.TextWrapping = TextWrapping.Wrap;
        MessageBox.MinHeight = 72;
        AddField("Name", NameBox, "name", T("z. B. v1.2.0", "e.g. v1.2.0"));
        AddField(T("Nachricht (optional)", "Message (optional)"), MessageBox, "message", T("Mit Nachricht wird es ein annotierter Tag (mit Autor und Datum).", "With a message it becomes an annotated tag (with author and date)."));
        RemoteBox.ItemsSource = remotes;
        RemoteBox.SelectedIndex = remotes.Count > 0 ? 0 : -1;
        var canPush = remotes.Count > 0 && !AccessPolicy.IsNetworkDisabled;
        PushBox.IsVisible = canPush;
        Add(PushBox);
        _remoteField = AddField("Remote", RemoteBox, "remote");
        _remoteField.IsVisible = false;
        PushBox.IsCheckedChanged += (_, _) => _remoteField.IsVisible = PushBox.IsChecked == true && remotes.Count > 1;
        SetAccept("tag", T("Tag erstellen", "Create tag"));
        FirstFocus = NameBox;
    }

    public string Sha { get; }

    public TextBox NameBox { get; } = FormFields.TextBox(T("Name des Tags", "Tag name"));

    public TextBox MessageBox { get; } = FormFields.TextBox(T("Wofür steht diese Version?", "What does this version stand for?"));

    public CheckBox PushBox { get; } = Check(T("Gleich pushen", "Push right away"), false);

    public ComboBox RemoteBox { get; } = new() { MinWidth = 200 };

    /// <summary>The tag that was created.</summary>
    public string? CreatedName { get; private set; }

    /// <summary>Where to push the new tag (null: not now).</summary>
    public string? PushRemote => Accepted && PushBox.IsVisible && PushBox.IsChecked == true ? RemoteBox.SelectedItem as string : null;

    protected override async Task<bool> RunAsync()
    {
        var name = (NameBox.Text ?? "").Trim();
        var message = (MessageBox.Text ?? "").Trim();
        await GitService.CreateTagAsync(Root, name, Sha, message.Length == 0 ? null : message);
        CreatedName = name;
        return true;
    }
}
