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
        : base(root, "Tag erstellen", $"Der Tag markiert {commitLabel}.")
    {
        Sha = sha;
        AutomationProperties.SetName(NameBox, "Name");
        AutomationProperties.SetName(MessageBox, "Nachricht");
        AutomationProperties.SetName(RemoteBox, "Remote");
        MessageBox.AcceptsReturn = true;
        MessageBox.TextWrapping = TextWrapping.Wrap;
        MessageBox.MinHeight = 72;
        AddField("Name", NameBox, "name", "z. B. v1.2.0");
        AddField("Nachricht (optional)", MessageBox, "message", "Mit Nachricht wird es ein annotierter Tag (mit Autor und Datum).");
        RemoteBox.ItemsSource = remotes;
        RemoteBox.SelectedIndex = remotes.Count > 0 ? 0 : -1;
        var canPush = remotes.Count > 0 && !AccessPolicy.IsNetworkDisabled;
        PushBox.IsVisible = canPush;
        Add(PushBox);
        _remoteField = AddField("Remote", RemoteBox, "remote");
        _remoteField.IsVisible = false;
        PushBox.IsCheckedChanged += (_, _) => _remoteField.IsVisible = PushBox.IsChecked == true && remotes.Count > 1;
        SetAccept("tag", "Tag erstellen");
        FirstFocus = NameBox;
    }

    public string Sha { get; }

    public TextBox NameBox { get; } = FormFields.TextBox("Name des Tags");

    public TextBox MessageBox { get; } = FormFields.TextBox("Wofür steht diese Version?");

    public CheckBox PushBox { get; } = Check("Gleich pushen", false);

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
