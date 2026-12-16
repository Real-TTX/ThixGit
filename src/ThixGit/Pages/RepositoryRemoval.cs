using ThixGit.Core.Business;
using ThixGit.Core.Models;

namespace ThixGit.Pages;

/// <summary>
/// Removing repositories from the list (the list's and the form's "Entfernen"): a repository that lies in a Projektordner is not taken in
/// again by its scans ("Nicht mehr aufnehmen", <see cref="RepositoryFolderService.IgnoreRepository"/>) – the question and the message say so.
/// The folders and their files are never touched.
/// </summary>
internal static class RepositoryRemoval
{
    /// <summary>The question before removing.</summary>
    public static string Question(IReadOnlyList<RepositoryRecord> records)
    {
        if (records.Count == 1)
        {
            var record = records[0];
            return RepositoryFolderService.FolderContaining(record) is { } folder
                ? F("„{0}“ verschwindet aus der Liste – auf allen deinen Computern – und der Projektordner „{1}“ nimmt es nicht wieder auf (Nicht mehr aufnehmen; zurück holst du es auf seiner Seite unter Repositories). Der Ordner und seine Dateien bleiben unangetastet.", "“{0}” leaves the list – on all your computers – and the project folder “{1}” won't add it again (Don't add again; you get it back on the folder's page under Repositories). The folder and its files stay untouched.", record.Name, folder.Name)
                : F("„{0}“ verschwindet aus der Liste – auf allen deinen Computern. Der Ordner und seine Dateien bleiben unangetastet.", "“{0}” leaves the list – on all your computers. The folder and its files stay untouched.", record.Name);
        }

        var inFolders = records.Count(record => RepositoryFolderService.FolderContaining(record) is not null);
        var text = F("{0} Repositories verschwinden aus der Liste – auf allen deinen Computern.", "{0} repositories leave the list – on all your computers.", records.Count);
        if (inFolders > 0)
        {
            text += inFolders == 1
                ? T(" Eins davon liegt in einem Projektordner, der es nicht wieder aufnimmt (Nicht mehr aufnehmen).", " One of them is in a project folder that won't add it again (Don't add again).")
                : F(" {0} davon liegen in Projektordnern, die sie nicht wieder aufnehmen (Nicht mehr aufnehmen).", " {0} of them are in project folders that won't add them again (Don't add again).", inFolders);
        }

        return text + T(" Die Ordner und ihre Dateien bleiben unangetastet.", " The folders and their files stay untouched.");
    }

    /// <summary>Removes the record – and, when it lies in a Projektordner, remembers it there so no scan takes it in again.</summary>
    public static void Remove(RepositoryRecord record)
    {
        if (RepositoryFolderService.FolderContaining(record) is not null)
        {
            RepositoryFolderService.IgnoreRepository(record.Id);
            return;
        }

        RepositoryService.Delete(record.Id);
    }

    /// <summary>What the list says afterwards (<paramref name="folders"/>: the Projektordner of each record before it went).</summary>
    public static string Done(IReadOnlyList<RepositoryRecord> records, IReadOnlyList<RepositoryFolder?> folders)
    {
        if (records.Count == 1)
        {
            return folders[0] is { } folder
                ? F("„{0}“ ist aus der Liste entfernt – „{1}“ nimmt es nicht wieder auf. Der Ordner bleibt.", "“{0}” was removed from the list – “{1}” won't add it again. The folder stays.", records[0].Name, folder.Name)
                : F("„{0}“ ist aus der Liste entfernt. Der Ordner bleibt.", "“{0}” was removed from the list. The folder stays.", records[0].Name);
        }

        return F("{0} Repositories sind aus der Liste entfernt. Die Ordner bleiben.", "{0} repositories were removed from the list. The folders stay.", records.Count);
    }
}
