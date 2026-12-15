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
                ? $"„{record.Name}“ verschwindet aus der Liste – auf allen deinen Computern – und der Projektordner „{folder.Name}“ nimmt es nicht wieder auf (Nicht mehr aufnehmen; zurück holst du es auf seiner Seite unter Repositories). Der Ordner und seine Dateien bleiben unangetastet."
                : $"„{record.Name}“ verschwindet aus der Liste – auf allen deinen Computern. Der Ordner und seine Dateien bleiben unangetastet.";
        }

        var inFolders = records.Count(record => RepositoryFolderService.FolderContaining(record) is not null);
        var text = $"{records.Count} Repositories verschwinden aus der Liste – auf allen deinen Computern.";
        if (inFolders > 0)
        {
            text += inFolders == 1
                ? " Eins davon liegt in einem Projektordner, der es nicht wieder aufnimmt (Nicht mehr aufnehmen)."
                : $" {inFolders} davon liegen in Projektordnern, die sie nicht wieder aufnehmen (Nicht mehr aufnehmen).";
        }

        return text + " Die Ordner und ihre Dateien bleiben unangetastet.";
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
                ? $"„{records[0].Name}“ ist aus der Liste entfernt – „{folder.Name}“ nimmt es nicht wieder auf. Der Ordner bleibt."
                : $"„{records[0].Name}“ ist aus der Liste entfernt. Der Ordner bleibt.";
        }

        return $"{records.Count} Repositories sind aus der Liste entfernt. Die Ordner bleiben.";
    }
}
