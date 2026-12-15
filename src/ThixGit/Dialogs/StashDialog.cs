using Avalonia.Automation;
using Avalonia.Controls;
using ThixGit.Controls;
using ThixGit.Core.Business;

namespace ThixGit.Dialogs;

/// <summary>"Stash": a message (optional) and "Neue Dateien mitnehmen". Stashes with GitService.StashAsync; Enter is enough.</summary>
public sealed class StashDialog : RepositoryDialog
{
    public StashDialog(string root, int changedFiles)
        : base(root, "Änderungen stashen", $"Legt {(changedFiles == 1 ? "die geänderte Datei" : $"die {changedFiles} geänderten Dateien")} beiseite – die Arbeitskopie ist danach sauber. „Pop“ holt sie zurück.")
    {
        AutomationProperties.SetName(MessageBox, "Nachricht");
        AddField("Nachricht (optional)", MessageBox, "message");
        Add(UntrackedBox);
        SetAccept("archive", "Stashen");
        FirstFocus = MessageBox;
    }

    public TextBox MessageBox { get; } = FormFields.TextBox("z. B. Halbfertige Anmeldung");

    public CheckBox UntrackedBox { get; } = Check("Neue (nicht verfolgte) Dateien mitnehmen", true);

    protected override async Task<bool> RunAsync()
    {
        var message = (MessageBox.Text ?? "").Trim();
        await GitService.StashAsync(Root, message.Length == 0 ? null : message, UntrackedBox.IsChecked == true);
        return true;
    }
}
