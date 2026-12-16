using Avalonia.Automation;
using Avalonia.Controls;
using ThixGit.Controls;
using ThixGit.Core.Business;

namespace ThixGit.Dialogs;

/// <summary>"Stash": a message (optional) and "Neue Dateien mitnehmen". Stashes with GitService.StashAsync; Enter is enough.</summary>
public sealed class StashDialog : RepositoryDialog
{
    public StashDialog(string root, int changedFiles)
        : base(root, T("Änderungen stashen", "Stash changes"), changedFiles == 1
            ? T("Legt die geänderte Datei beiseite – die Arbeitskopie ist danach sauber. „Pop“ holt sie zurück.", "Puts the changed file aside – the working copy is clean afterwards. “Pop” brings it back.")
            : F("Legt die {0} geänderten Dateien beiseite – die Arbeitskopie ist danach sauber. „Pop“ holt sie zurück.", "Puts the {0} changed files aside – the working copy is clean afterwards. “Pop” brings them back.", changedFiles))
    {
        AutomationProperties.SetName(MessageBox, T("Nachricht", "Message"));
        AddField(T("Nachricht (optional)", "Message (optional)"), MessageBox, "message");
        Add(UntrackedBox);
        SetAccept("archive", T("Stashen", "Stash"));
        FirstFocus = MessageBox;
    }

    public TextBox MessageBox { get; } = FormFields.TextBox(T("z. B. Halbfertige Anmeldung", "e.g. Half-done sign-in"));

    public CheckBox UntrackedBox { get; } = Check(T("Neue (nicht verfolgte) Dateien mitnehmen", "Include new (untracked) files"), true);

    protected override async Task<bool> RunAsync()
    {
        var message = (MessageBox.Text ?? "").Trim();
        await GitService.StashAsync(Root, message.Length == 0 ? null : message, UntrackedBox.IsChecked == true);
        return true;
    }
}
