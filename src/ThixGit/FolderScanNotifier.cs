using ThixGit.Core.Business;
using ThixGit.Core.Models;

namespace ThixGit;

/// <summary>
/// Turns the Projektordner's scans into notifications (App wires it to <see cref="RepositoryFolderService.Scanned"/>, on the UI thread): only a
/// scan in the background with news (<see cref="Texts.FolderScanNotice"/>). What a folder found but did not take in is told ONCE – the next scans
/// (every 15 minutes, the watcher, every start) find the same paths again, and only paths not told before count; a path that went and comes back
/// is new again. Under LockConfiguration nothing it found is offered (the person could not add it). Nothing while the window shows that folder
/// (<paramref name="isShowing"/>: its page or the tab Projektordner update themselves) – what it found counts as told then.
/// </summary>
internal sealed class FolderScanNotifier(Func<Guid, bool> isShowing, Action<FolderNotice> notify)
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Per folder the paths found but not taken in that were told already (in memory: one notification per path and run).</summary>
    private readonly Dictionary<Guid, HashSet<string>> _told = [];

    /// <summary>Handles a scan's result; the notification shown (null: none).</summary>
    public FolderNotice? Handle(FolderScanResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Problem is not null)
        {
            return null; // a folder that could not be scanned (a drive unplugged) says nothing about what it holds: what was told stays told
        }

        var before = _told.TryGetValue(result.FolderId, out var told) ? told : [];
        _told[result.FolderId] = result.NotAdded.ToHashSet(PathComparer);
        var fresh = AccessPolicy.IsConfigurationLocked ? [] : result.NotAdded.Where(path => !before.Contains(path)).ToList();
        if (Texts.FolderScanNotice(result with { NotAdded = fresh }) is not { } notice || isShowing(result.FolderId))
        {
            return null;
        }

        notify(notice);
        return notice;
    }
}
