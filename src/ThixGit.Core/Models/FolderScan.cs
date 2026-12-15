namespace ThixGit.Core.Models;

/// <summary>
/// What one scan of a project folder (RepositoryFolderService.ScanAsync) found and did on this computer. <see cref="Problem"/> is set when the
/// folder could not be scanned at all (not set on this computer, gone, a drive unplugged): then nothing was added, marked or removed.
/// </summary>
public sealed record FolderScanResult
{
    public Guid FolderId { get; init; }

    public string FolderName { get; init; } = "";

    /// <summary>This computer's folder (null: not set here).</summary>
    public string? Root { get; init; }

    /// <summary>A scan in the background (the watcher, every 15 minutes) – not one the person started.</summary>
    public bool IsBackground { get; init; }

    /// <summary>When the scan ended (AppClock).</summary>
    public DateTimeOffset ScannedAt { get; init; }

    /// <summary>New records (with the folder's group, profile and <see cref="RepositoryRecord.FolderId"/>).</summary>
    public IReadOnlyList<RepositoryRecord> Added { get; init; } = [];

    /// <summary>Records of another computer with the same origin and no folder here that got this computer's folder.</summary>
    public IReadOnlyList<RepositoryRecord> Adopted { get; init; } = [];

    /// <summary>
    /// Repositories already in the list with this folder. One without a project folder (added by hand, or its project folder is gone) joins
    /// this one in a scan that writes: <see cref="RepositoryRecord.FolderId"/>, and the folder's group and profile where its own are empty.
    /// </summary>
    public IReadOnlyList<RepositoryRecord> Known { get; init; } = [];

    /// <summary>The folder's repositories whose folder here is gone – marked (<see cref="RepositoryRecord.IsMissingHere"/>), still in the list.</summary>
    public IReadOnlyList<RepositoryRecord> Missing { get; init; } = [];

    /// <summary>
    /// The same, with <see cref="RepositoryFolder.RemoveMissing"/>: this computer's folder went from the record (the record itself when no other
    /// computer had it). The records as they were before.
    /// </summary>
    public IReadOnlyList<RepositoryRecord> Removed { get; init; } = [];

    /// <summary>Repositories found but on the folder's <see cref="RepositoryFolder.Ignored"/> list (paths relative to the folder).</summary>
    public IReadOnlyList<string> Ignored { get; init; } = [];

    /// <summary>
    /// Repositories found but not added: a scan in the background with <see cref="RepositoryFolder.AutoAdd"/> off or under the policy
    /// LockConfiguration (full paths). <c>ScanAsync</c> adds them.
    /// </summary>
    public IReadOnlyList<string> NotAdded { get; init; } = [];

    /// <summary>Folders that could not be read and repositories that could not be added (with the reason, German).</summary>
    public IReadOnlyList<FolderScanError> Errors { get; init; } = [];

    /// <summary>Why the folder could not be scanned at all (German; null: it was scanned).</summary>
    public string? Problem { get; init; }

    /// <summary>Whether the scan changed the list or found something to offer ("2 neue Repositories in C:\Source").</summary>
    public bool HasNews => Added.Count > 0 || Adopted.Count > 0 || Removed.Count > 0 || NotAdded.Count > 0;
}

/// <summary>A folder that could not be read, or a repository that could not be added, and why (German).</summary>
public sealed record FolderScanError(string Path, string Message);

/// <summary>How far a scan is: the folder it is in, how many folders it has looked at and how many repositories it has found.</summary>
public sealed record FolderScanProgress(Guid FolderId, string CurrentFolder, int FoldersSeen, int RepositoriesFound);
