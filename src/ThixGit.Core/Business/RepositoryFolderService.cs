using System.IO.Enumeration;
using System.Security;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// The project folders ("Projektordner"): folders in which repositories lie, so they need not be added one by one. Synced like the repositories
/// (collection "folders"), each computer with its own folder in <see cref="RepositoryFolder.Paths"/>. A scan walks this computer's folder up to
/// <see cref="RepositoryFolder.ScanDepth"/> levels and adds what it finds through RepositoryService (the same checks, origin without
/// credentials, a known folder is not added twice, a record of another computer with the same origin gets this folder). Nothing here ever
/// touches a file or folder. Writes check <see cref="AccessPolicy.EnsureConfigurationEditable"/>; the scans in the background
/// (<see cref="Start"/>: a watcher per folder and every 15 minutes) only report under LockConfiguration.
/// </summary>
public static class RepositoryFolderService
{
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 2000;
    public const int MaxGroupLength = 100;
    public const int MaxExcludes = 100;
    public const int MaxPatternLength = 100;

    /// <summary>How often <see cref="Start"/> scans every folder again (and once at start).</summary>
    public static readonly TimeSpan RescanInterval = TimeSpan.FromMinutes(15);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>One scan at a time (the person's, the watcher's, the timer's): they write the same records.</summary>
    private static readonly SemaphoreSlim ScanGate = new(1, 1);

    /// <summary>The last scan of each folder in this run of ThixGit (the list shows it; not stored, not synced).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, FolderScanResult> LastScans = new();

    private static readonly object RunGate = new();
    private static readonly Dictionary<Guid, (RepositoryFolderWatcher Watcher, string Key)> Watchers = [];
    private static Timer? _timer;
    private static CancellationTokenSource? _running;

    /// <summary>Folders a write is saving whose caller scans them right after (Create/Update with scanFollows): no background scan for that change.</summary>
    private static readonly HashSet<Guid> ScanFollows = [];

    /// <summary>Cancelled by <see cref="Stop"/> (the app ends): the person's scans stop too, before the store closes.</summary>
    private static CancellationTokenSource _exit = new();

    /// <summary>After every scan (also in the background), on the thread that scanned: the UI posts to its thread.</summary>
    public static event EventHandler<FolderScanResult>? Scanned;

    /// <summary>How long the watcher waits for quiet before it scans (tests make it shorter).</summary>
    internal static TimeSpan WatchDebounce { get; set; } = TimeSpan.FromSeconds(2);

    // ---- reading ---------------------------------------------------------------------------------------------------

    /// <summary>All project folders, by name.</summary>
    public static IReadOnlyList<RepositoryFolder> List() => ThixGitStore.Load<RepositoryFolder>();

    public static RepositoryFolder? Get(Guid id) => ThixGitStore.Find<RepositoryFolder>(id);

    /// <summary>This computer's folder of the project folder (null: not set on this computer).</summary>
    public static string? LocalPath(RepositoryFolder folder) => folder.PathOn(SettingsService.ComputerId);

    /// <summary>The repositories the folder brought (<see cref="RepositoryRecord.FolderId"/>), by name.</summary>
    public static IReadOnlyList<RepositoryRecord> Repositories(Guid folderId) =>
        RepositoryService.List().Where(record => record.FolderId == folderId).ToList();

    /// <summary>The project folder whose folder on this computer is <paramref name="path"/> or contains it (null: none).</summary>
    public static RepositoryFolder? FolderOf(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var normalized = RepositoryService.NormalizePath(path);
        var computer = SettingsService.ComputerId;
        return List().FirstOrDefault(folder => folder.PathOn(computer) is { } root && IsSameOrInside(normalized, RepositoryService.NormalizePath(root)));
    }

    /// <summary>The last scan of the folder since ThixGit started (also one in the background; null: none yet).</summary>
    public static FolderScanResult? LastScan(Guid folderId) => LastScans.TryGetValue(folderId, out var result) ? result : null;

    /// <summary>
    /// The project folder the repository lies in (its own one first; on this computer or – compared as written – on another): removing the
    /// repository from the list is then "Nicht mehr aufnehmen" (<see cref="IgnoreRepository"/>). Null: it lies in none.
    /// </summary>
    public static RepositoryFolder? FolderContaining(RepositoryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return List().OrderBy(folder => folder.Id == record.FolderId ? 0 : 1).FirstOrDefault(folder => RelativeIn(folder, record) is not null);
    }

    /// <summary>The repository's folder relative to the project folder ("team/web", '/'; null: it does not lie in it).</summary>
    public static string? RelativePath(RepositoryFolder folder, RepositoryRecord record)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(record);
        return RelativeIn(folder, record);
    }

    /// <summary>The form of a folder (with this computer's folder).</summary>
    public static RepositoryFolderInput ToInput(RepositoryFolder folder) => new()
    {
        Name = folder.Name,
        Description = folder.Description,
        LocalPath = LocalPath(folder) ?? "",
        ScanDepth = folder.ScanDepth,
        Excludes = folder.Excludes.ToList(),
        AutoAdd = folder.AutoAdd,
        Group = folder.Group,
        ProfileId = folder.ProfileId,
        RemoveMissing = folder.RemoveMissing,
        Ignored = null, // kept by Update: "Nicht mehr aufnehmen" has its own calls
    };

    // ---- writing ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Creates a project folder (this computer's folder is required). Scan it afterwards with <see cref="ScanAsync"/>. While <see cref="Start"/>
    /// runs, a new folder is scanned in the background at once – unless <paramref name="scanFollows"/> says the caller scans it itself (the
    /// form: else two scans race and the person's one finds nothing new).
    /// </summary>
    public static RepositoryFolder Create(RepositoryFolderInput input, bool scanFollows = false)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var valid = Validate(input, null, requirePath: true);
        var folder = Apply(new RepositoryFolder(), valid);
        Log.Info($"Project folder {folder.Id} created");
        return SaveFolder(folder, scanFollows);
    }

    /// <summary>
    /// Changes a project folder; an empty <see cref="RepositoryFolderInput.LocalPath"/> removes only this computer's folder, a null
    /// <see cref="RepositoryFolderInput.Ignored"/> keeps the stored list. A changed folder, depth or exclude list is scanned in the background
    /// (while <see cref="Start"/> runs) unless <paramref name="scanFollows"/>.
    /// </summary>
    public static RepositoryFolder Update(Guid id, RepositoryFolderInput input, bool scanFollows = false)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var current = Get(id) ?? throw NotFound();
        var valid = Validate(input, id, requirePath: false);
        return SaveFolder(Apply(current, valid), scanFollows);
    }

    private static RepositoryFolder SaveFolder(RepositoryFolder folder, bool scanFollows)
    {
        if (!scanFollows)
        {
            return DataWrites.Save(folder);
        }

        // DataEvents are raised inside Save, on this thread: OnDataChanged sees the mark while it syncs the watchers
        lock (RunGate)
        {
            ScanFollows.Add(folder.Id);
        }

        try
        {
            return DataWrites.Save(folder);
        }
        finally
        {
            lock (RunGate)
            {
                ScanFollows.Remove(folder.Id);
            }
        }
    }

    /// <summary>
    /// Removes the project folder (on every computer of the account). Its repositories stay in the list as ordinary ones
    /// (<paramref name="removeRepositories"/> false) or leave the list with it (true). Never a file or folder.
    /// </summary>
    public static void Delete(Guid id, bool removeRepositories)
    {
        AccessPolicy.EnsureConfigurationEditable();
        if (Get(id) is not { } folder)
        {
            return;
        }

        foreach (var record in ThixGitStore.Load<RepositoryRecord>().Where(record => record.FolderId == id))
        {
            if (removeRepositories)
            {
                RepositoryService.DeleteRecord(record);
            }
            else
            {
                DataWrites.Save(record with { FolderId = null });
            }
        }

        DataWrites.Delete(folder);
        LastScans.TryRemove(id, out _);
        Log.Info($"Project folder {id} removed ({(removeRepositories ? "with" : "without")} its repositories)");
    }

    /// <summary>
    /// "Nicht mehr aufnehmen": removes the repository from the list and puts it on its project folder's <see cref="RepositoryFolder.Ignored"/>
    /// list, so no scan (on no computer) adds it again. Works for a repository the folder brought and for one added by hand inside a folder.
    /// </summary>
    public static void IgnoreRepository(Guid repositoryId)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var record = RepositoryService.Get(repositoryId) ?? throw new BusinessException("Das Repository gibt es nicht mehr.");
        var folders = List().OrderBy(folder => folder.Id == record.FolderId ? 0 : 1); // its own folder first
        foreach (var folder in folders)
        {
            if (RelativeIn(folder, record) is { } relative)
            {
                RepositoryService.DeleteRecord(record);
                AddIgnored(folder, relative);
                Log.Info($"Repository {repositoryId} removed and no longer taken by project folder {folder.Id}");
                return;
            }
        }

        throw new BusinessException("Das Repository liegt in keinem Projektordner.");
    }

    /// <summary>
    /// "Wieder aufnehmen": the path (relative to the folder, '/' or '\') leaves the folder's <see cref="RepositoryFolder.Ignored"/> list – only
    /// this entry, whatever other computers added meanwhile stays. The next scan takes the repository in again (scan it right after).
    /// </summary>
    public static RepositoryFolder UnignoreRepository(Guid folderId, string relative)
    {
        AccessPolicy.EnsureConfigurationEditable();
        ArgumentNullException.ThrowIfNull(relative);
        var folder = Get(folderId) ?? throw NotFound();
        var entry = relative.Trim().Replace('\\', '/').Trim('/');
        if (!folder.Ignored.Contains(entry, PathComparer))
        {
            return folder;
        }

        Log.Info($"Project folder {folderId} takes a repository in again");
        return DataWrites.Save(folder with { Ignored = folder.Ignored.Where(each => !string.Equals(each, entry, PathComparison)).ToList() });
    }

    /// <summary>RepositoryService.Delete of a repository a folder brought: the folder remembers it (the policy was checked there).</summary>
    internal static void RememberRemoved(RepositoryRecord record)
    {
        if (record.FolderId is { } folderId && Get(folderId) is { } folder && RelativeIn(folder, record) is { } relative)
        {
            AddIgnored(folder, relative);
        }
    }

    private static void AddIgnored(RepositoryFolder folder, string relative)
    {
        if (!folder.Ignored.Contains(relative, PathComparer))
        {
            DataWrites.Save(folder with { Ignored = [.. folder.Ignored, relative] });
        }
    }

    // ---- scanning --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Scans this computer's folder of the project folder and adds the repositories it finds (whatever <see cref="RepositoryFolder.AutoAdd"/>
    /// says – the person asked). See <see cref="FolderScanResult"/>. Throws when the folder does not exist (any more) as a record or the
    /// configuration is locked; a folder not set or gone on this computer is a result with <see cref="FolderScanResult.Problem"/>.
    /// </summary>
    public static async Task<FolderScanResult> ScanAsync(Guid folderId, IProgress<FolderScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        var folder = Get(folderId) ?? throw NotFound();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ExitToken());
        return await ScanLockedAsync(folder.Id, write: true, addNew: true, background: false, progress, linked.Token);
    }

    /// <summary>Scans every project folder set on this computer (<see cref="ScanAsync"/> one after the other).</summary>
    public static async Task<IReadOnlyList<FolderScanResult>> ScanAllAsync(IProgress<FolderScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureConfigurationEditable();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ExitToken());
        var results = new List<FolderScanResult>();
        var computer = SettingsService.ComputerId;
        foreach (var folder in List().Where(folder => folder.PathOn(computer) is not null))
        {
            results.Add(await ScanLockedAsync(folder.Id, write: true, addNew: true, background: false, progress, linked.Token));
        }

        return results;
    }

    private static CancellationToken ExitToken()
    {
        lock (RunGate)
        {
            return _exit.Token;
        }
    }

    /// <summary>Holds the scans back until disposed (tests: a scan that waits while the page moves on).</summary>
    internal static async Task<IDisposable> HoldScansForTestsAsync()
    {
        await ScanGate.WaitAsync();
        return new GateRelease();
    }

    private sealed class GateRelease : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                ScanGate.Release();
            }
        }
    }

    /// <summary>A scan in the background: adds only with AutoAdd, writes nothing under LockConfiguration; never throws.</summary>
    internal static async Task<FolderScanResult?> ScanInBackgroundAsync(Guid folderId, CancellationToken cancellationToken)
    {
        try
        {
            var locked = AccessPolicy.IsConfigurationLocked;
            if (Get(folderId) is not { } folder || folder.PathOn(SettingsService.ComputerId) is null)
            {
                return null;
            }

            return await ScanLockedAsync(folderId, write: !locked, addNew: !locked && folder.AutoAdd, background: true, null, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception exception)
        {
            Log.Error($"Scanning project folder {folderId} in the background failed", exception);
            return null;
        }
    }

    private static async Task<FolderScanResult> ScanLockedAsync(Guid folderId, bool write, bool addNew, bool background,
        IProgress<FolderScanProgress>? progress, CancellationToken cancellationToken)
    {
        await ScanGate.WaitAsync(cancellationToken);
        FolderScanResult result;
        try
        {
            // read again inside the gate: the scan before may have changed it
            var folder = Get(folderId) ?? throw NotFound();
            result = await ScanCoreAsync(folder, write, addNew, background, progress, cancellationToken);
        }
        finally
        {
            ScanGate.Release();
        }

        result = result with { ScannedAt = AppClock.Stamp() };
        if (Get(folderId) is not null)
        {
            LastScans[folderId] = result;
        }

        Scanned?.Invoke(null, result);
        return result;
    }

    private static async Task<FolderScanResult> ScanCoreAsync(RepositoryFolder folder, bool write, bool addNew, bool background,
        IProgress<FolderScanProgress>? progress, CancellationToken cancellationToken)
    {
        var computer = SettingsService.ComputerId;
        var result = new FolderScanResult { FolderId = folder.Id, FolderName = folder.Name, IsBackground = background };
        if (folder.PathOn(computer) is not { } configured)
        {
            return result with { Problem = "Der Projektordner ist auf diesem Computer nicht eingerichtet." };
        }

        var root = RepositoryService.NormalizePath(configured);
        result = result with { Root = root };
        if (!Directory.Exists(root))
        {
            // a drive unplugged, a folder renamed: nothing is marked or removed – that would empty the list
            return result with { Problem = $"Den Ordner „{root}“ gibt es auf diesem Computer nicht (mehr)." };
        }

        var walk = await Task.Run(() => FolderWalker.Walk(folder.Id, root, folder.ScanDepth, folder.Excludes, progress, cancellationToken), cancellationToken);
        var errors = new List<FolderScanError>(walk.Errors);
        var added = new List<RepositoryRecord>();
        var adopted = new List<RepositoryRecord>();
        var known = new List<RepositoryRecord>();
        var ignored = new List<string>();
        var notAdded = new List<string>();

        var byPath = new Dictionary<string, RepositoryRecord>(PathComparer);
        foreach (var record in RepositoryService.List())
        {
            if (record.PathOn(computer) is { } path)
            {
                byPath.TryAdd(RepositoryService.NormalizePath(path), record);
            }
        }

        var profileId = folder.ProfileId is { } id && ProfileService.Get(id) is not null ? folder.ProfileId : null;
        var folderIds = List().Select(each => each.Id).ToHashSet();
        foreach (var candidate in walk.Repositories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isIgnored = folder.Ignored.Contains(candidate.Relative, PathComparer);
            if (byPath.TryGetValue(RepositoryService.NormalizePath(candidate.Path), out var already))
            {
                // already in the list (added by hand before the folder was, or its folder is gone): it joins this folder – the folder's page,
                // the filter and the picker count it; its own group and profile stay, empty ones take the folder's
                if (write && !isIgnored && (already.FolderId is not { } owner || (owner != folder.Id && !folderIds.Contains(owner))))
                {
                    already = DataWrites.Save(already with
                    {
                        FolderId = folder.Id,
                        Group = already.Group.Trim().Length == 0 ? folder.Group : already.Group,
                        ProfileId = already.ProfileId ?? profileId,
                    });
                    Log.Info($"Repository {already.Id} joined project folder {folder.Id}");
                }

                known.Add(already);
                continue;
            }

            if (isIgnored)
            {
                ignored.Add(candidate.Relative);
                continue;
            }

            if (!addNew)
            {
                notAdded.Add(candidate.Path);
                continue;
            }

            if (Get(folder.Id) is null)
            {
                // removed while this scan ran: add nothing more with its id and group
                Log.Info($"Project folder {folder.Id} was removed during its scan");
                return result with { Problem = NotFound().Message, Added = added, Adopted = adopted, Known = known, Errors = errors };
            }

            try
            {
                var (record, outcome) = await RepositoryService.AddFolderAsync(candidate.Path,
                    created => created with { FolderId = folder.Id, Group = folder.Group, ProfileId = profileId }, cancellationToken);
                (outcome switch
                {
                    RepositoryAddOutcome.Added => added,
                    RepositoryAddOutcome.Adopted => adopted,
                    _ => known,
                }).Add(record);
            }
            catch (Exception exception) when (exception is BusinessException or GitException)
            {
                errors.Add(new FolderScanError(candidate.Path, exception.Message));
            }
        }

        var (missing, removed) = HandleMissing(folder, root, computer, write);
        result = result with
        {
            Added = added,
            Adopted = adopted,
            Known = known,
            Missing = missing,
            Removed = removed,
            Ignored = ignored,
            NotAdded = notAdded,
            Errors = errors,
        };
        Log.Info($"Project folder {folder.Id} scanned{(background ? " in the background" : "")}: {walk.FoldersSeen} folders, {added.Count} added, " +
                 $"{adopted.Count} adopted, {known.Count} known, {missing.Count} missing, {removed.Count} removed, {ignored.Count} ignored, " +
                 $"{notAdded.Count} not added, {errors.Count} errors");
        return result;
    }

    /// <summary>
    /// The folder's repositories whose folder here (inside the project folder) is gone: marked, or – RemoveMissing – this computer's folder
    /// goes from the record (the record when no other computer has it). A repository moved out of the project folder is not its business.
    /// </summary>
    private static (List<RepositoryRecord> Missing, List<RepositoryRecord> Removed) HandleMissing(RepositoryFolder folder, string root, Guid computer, bool write)
    {
        var missing = new List<RepositoryRecord>();
        var removed = new List<RepositoryRecord>();
        foreach (var record in ThixGitStore.Load<RepositoryRecord>().Where(record => record.FolderId == folder.Id))
        {
            if (record.PathOn(computer) is not { } path || !IsSameOrInside(RepositoryService.NormalizePath(path), root) ||
                !RepositoryService.IsMissingOn(record, computer))
            {
                continue;
            }

            if (!folder.RemoveMissing || !write)
            {
                missing.Add(record with { IsMissingHere = true });
                continue;
            }

            var paths = RepositoryService.WithPath(record.Paths, computer, null);
            if (paths.Count == 0)
            {
                RepositoryService.DeleteRecord(record);
            }
            else
            {
                DataWrites.Save(record with { Paths = paths });
                RepositoryService.ForgetCollapsedNavGroups(path);
            }

            removed.Add(record with { IsMissingHere = true });
            Log.Info($"Repository {record.Id} is gone from project folder {folder.Id}: {(paths.Count == 0 ? "removed" : "this computer's folder removed")}");
        }

        return (missing, removed);
    }

    // ---- watching --------------------------------------------------------------------------------------------------

    /// <summary>Whether <see cref="Start"/> runs.</summary>
    public static bool IsRunning
    {
        get
        {
            lock (RunGate)
            {
                return _timer is not null;
            }
        }
    }

    /// <summary>
    /// Watches every project folder of this computer (a new or moved repository → a scan of that folder after 2 s of quiet), scans all of them
    /// now and then every <see cref="RescanInterval"/>. The app calls it at start-up; tests only when they test it.
    /// </summary>
    public static void Start()
    {
        lock (RunGate)
        {
            if (_timer is not null)
            {
                return;
            }

            _running = new CancellationTokenSource();
            DataEvents.Changed += OnDataChanged;
            SyncWatchersLocked(scanNew: false);
            _timer = new Timer(_ => _ = ScanAllInBackgroundAsync(), null, TimeSpan.Zero, RescanInterval);
        }
    }

    /// <summary>Stops the watchers and the timer; a scan that runs is cancelled – also one the person started (the app ends).</summary>
    public static void Stop()
    {
        lock (RunGate)
        {
            _exit.Cancel(); // not disposed: a scan that ends meanwhile may still look at its token
            _exit = new CancellationTokenSource();
            if (_timer is null)
            {
                return;
            }

            DataEvents.Changed -= OnDataChanged;
            _timer.Dispose();
            _timer = null;
            _running?.Cancel(); // not disposed: a scan that ends meanwhile may still look at its token
            _running = null;
            foreach (var (watcher, _) in Watchers.Values)
            {
                watcher.Dispose();
            }

            Watchers.Clear();
        }
    }

    private static async Task ScanAllInBackgroundAsync()
    {
        var token = CurrentToken();
        if (token is null)
        {
            return;
        }

        try
        {
            var computer = SettingsService.ComputerId;
            foreach (var folder in List().Where(folder => folder.PathOn(computer) is not null))
            {
                if (token.Value.IsCancellationRequested)
                {
                    return;
                }

                await ScanInBackgroundAsync(folder.Id, token.Value);
            }
        }
        catch (Exception exception)
        {
            Log.Error("Scanning the project folders in the background failed", exception);
        }
    }

    private static CancellationToken? CurrentToken()
    {
        lock (RunGate)
        {
            return _running?.Token;
        }
    }

    private static void OnDataChanged(object? sender, DataChange change)
    {
        if (change.Kind == EntityKind.Folder)
        {
            lock (RunGate)
            {
                if (_timer is not null)
                {
                    SyncWatchersLocked(scanNew: true);
                }
            }
        }
    }

    /// <summary>One watcher per folder set here (root, depth and excludes as the record says); a new or changed one scans its folder once.</summary>
    private static void SyncWatchersLocked(bool scanNew)
    {
        var computer = SettingsService.ComputerId;
        var wanted = List().Where(folder => folder.PathOn(computer) is not null).ToDictionary(folder => folder.Id);
        foreach (var id in Watchers.Keys.Where(id => !wanted.ContainsKey(id)).ToList())
        {
            Watchers[id].Watcher.Dispose();
            Watchers.Remove(id);
        }

        foreach (var folder in wanted.Values)
        {
            var root = RepositoryService.NormalizePath(folder.PathOn(computer)!);
            var key = $"{root}|{folder.ScanDepth}|{string.Join('|', folder.Excludes)}";
            if (Watchers.TryGetValue(folder.Id, out var existing))
            {
                if (existing.Key == key)
                {
                    continue;
                }

                existing.Watcher.Dispose();
            }

            var folderId = folder.Id;
            var excludes = folder.Excludes.ToList();
            var watcher = new RepositoryFolderWatcher(root, folder.ScanDepth, name => FolderWalker.IsExcluded(name, excludes), WatchDebounce);
            watcher.Changed += (_, _) =>
            {
                if (CurrentToken() is { } token)
                {
                    _ = ScanInBackgroundAsync(folderId, token);
                }
            };
            Watchers[folder.Id] = (watcher, key);
            if (scanNew && !ScanFollows.Contains(folderId) && CurrentToken() is { } running)
            {
                _ = Task.Run(() => ScanInBackgroundAsync(folderId, running));
            }
        }
    }

    // ---- validation ------------------------------------------------------------------------------------------------

    private sealed record ValidFolder(RepositoryFolderInput Input, string? Root, List<string> Excludes, List<string>? Ignored, string Group);

    private static ValidFolder Validate(RepositoryFolderInput input, Guid? id, bool requirePath)
    {
        ArgumentNullException.ThrowIfNull(input);
        string? root = null;
        if (!string.IsNullOrWhiteSpace(input.LocalPath))
        {
            root = GitService.FullFolderPath(input.LocalPath, nameof(RepositoryFolderInput.LocalPath));
            if (!Directory.Exists(root))
            {
                throw new BusinessException("Den Ordner gibt es nicht.", nameof(RepositoryFolderInput.LocalPath));
            }

            EnsureNotNested(root, id);
        }
        else if (requirePath)
        {
            throw new BusinessException("Bitte wähle einen Ordner.", nameof(RepositoryFolderInput.LocalPath));
        }

        var name = input.Name.Trim();
        if (name.Length == 0 && root is not null)
        {
            name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
            name = name.Length > 0 ? name : root;
            name = name.Length > MaxNameLength ? name[..MaxNameLength] : name;
        }

        if (name.Length == 0)
        {
            throw new BusinessException("Bitte gib einen Namen ein.", nameof(RepositoryFolderInput.Name));
        }

        if (name.Length > MaxNameLength)
        {
            throw new BusinessException($"Der Name ist zu lang (höchstens {MaxNameLength} Zeichen).", nameof(RepositoryFolderInput.Name));
        }

        // the name is what the filter, the picker's sections and the notifications show: two alike could not be told apart
        if (List().FirstOrDefault(other => other.Id != id && string.Equals(other.Name.Trim(), name, StringComparison.CurrentCultureIgnoreCase)) is { } twin)
        {
            throw new BusinessException($"Es gibt schon einen Projektordner „{twin.Name}“ – bitte wähle einen anderen Namen.", nameof(RepositoryFolderInput.Name));
        }

        if (input.Description.Length > MaxDescriptionLength)
        {
            throw new BusinessException($"Die Beschreibung ist zu lang (höchstens {MaxDescriptionLength} Zeichen).", nameof(RepositoryFolderInput.Description));
        }

        var group = input.Group is null ? name : input.Group.Trim();
        if (group.Length > MaxGroupLength)
        {
            throw new BusinessException($"Die Gruppe ist zu lang (höchstens {MaxGroupLength} Zeichen).", nameof(RepositoryFolderInput.Group));
        }

        if (input.ScanDepth is < RepositoryFolder.MinScanDepth or > RepositoryFolder.MaxScanDepth)
        {
            throw new BusinessException($"Die Suchtiefe muss zwischen {RepositoryFolder.MinScanDepth} und {RepositoryFolder.MaxScanDepth} Ebenen liegen.",
                nameof(RepositoryFolderInput.ScanDepth));
        }

        if (input.ProfileId is { } profileId && ProfileService.Get(profileId) is null)
        {
            throw new BusinessException("Das Profil gibt es nicht mehr.", nameof(RepositoryFolderInput.ProfileId));
        }

        return new ValidFolder(input with { Name = name }, root, ValidateExcludes(input.Excludes),
            input.Ignored is null ? null : ValidateIgnored(input.Ignored), group);
    }

    /// <summary>A project folder may neither lie in another one of this computer nor contain one (a repository would belong to two).</summary>
    private static void EnsureNotNested(string root, Guid? id)
    {
        var computer = SettingsService.ComputerId;
        foreach (var other in List().Where(folder => folder.Id != id))
        {
            if (other.PathOn(computer) is not { } path)
            {
                continue;
            }

            var otherRoot = RepositoryService.NormalizePath(path);
            if (string.Equals(otherRoot, root, PathComparison))
            {
                throw new BusinessException($"Dieser Ordner ist schon ein Projektordner („{other.Name}“).", nameof(RepositoryFolderInput.LocalPath));
            }

            if (IsSameOrInside(root, otherRoot))
            {
                throw new BusinessException($"Der Ordner liegt in einem anderen Projektordner („{other.Name}“).", nameof(RepositoryFolderInput.LocalPath));
            }

            if (IsSameOrInside(otherRoot, root))
            {
                throw new BusinessException($"Der Ordner enthält schon einen Projektordner („{other.Name}“).", nameof(RepositoryFolderInput.LocalPath));
            }
        }
    }

    /// <summary>Folder names with '*' and '?': trimmed, distinct (case ignored), no path separators or control characters.</summary>
    private static List<string> ValidateExcludes(IReadOnlyList<string>? excludes)
    {
        var valid = new List<string>();
        foreach (var raw in excludes ?? [])
        {
            var pattern = (raw ?? "").Trim();
            if (pattern.Length == 0)
            {
                continue;
            }

            if (pattern.Length > MaxPatternLength)
            {
                throw new BusinessException($"Ein Ausschluss ist zu lang (höchstens {MaxPatternLength} Zeichen).", nameof(RepositoryFolderInput.Excludes));
            }

            if (pattern is "." or ".." || pattern.Any(character => character is '/' or '\\' || char.IsControl(character)))
            {
                throw new BusinessException($"„{pattern}“ ist kein gültiger Ordnername (ohne / und \\, * und ? als Platzhalter).", nameof(RepositoryFolderInput.Excludes));
            }

            if (!valid.Contains(pattern, StringComparer.OrdinalIgnoreCase))
            {
                valid.Add(pattern);
            }
        }

        if (valid.Count > MaxExcludes)
        {
            throw new BusinessException($"Zu viele Ausschlüsse (höchstens {MaxExcludes}).", nameof(RepositoryFolderInput.Excludes));
        }

        return valid;
    }

    /// <summary>Paths relative to the folder, '/' as separator, never leaving it.</summary>
    private static List<string> ValidateIgnored(IReadOnlyList<string> ignored)
    {
        var valid = new List<string>();
        foreach (var raw in ignored)
        {
            var relative = (raw ?? "").Trim().Replace('\\', '/').Trim('/');
            if (relative.Length == 0)
            {
                continue;
            }

            var segments = relative.Split('/');
            if (Path.IsPathRooted(relative) || relative.Contains(':') || segments.Any(segment => segment is "" or "." or "..") || relative.Any(char.IsControl))
            {
                throw new BusinessException($"„{raw}“ ist kein Pfad innerhalb des Projektordners.", nameof(RepositoryFolderInput.Ignored));
            }

            if (!valid.Contains(relative, PathComparer))
            {
                valid.Add(relative);
            }
        }

        return valid;
    }

    private static RepositoryFolder Apply(RepositoryFolder folder, ValidFolder valid)
    {
        var input = valid.Input;
        return folder with
        {
            Name = input.Name,
            Description = input.Description,
            Paths = RepositoryService.WithPath(folder.Paths, SettingsService.ComputerId, valid.Root),
            ScanDepth = input.ScanDepth,
            Excludes = valid.Excludes,
            AutoAdd = input.AutoAdd,
            Group = valid.Group,
            ProfileId = input.ProfileId,
            RemoveMissing = input.RemoveMissing,
            Ignored = valid.Ignored ?? folder.Ignored,
        };
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The repository's path relative to the project folder ('/' as separator) on a computer where both have a folder and the repository lies
    /// inside (this computer first); null when it lies in the folder on no computer.
    /// </summary>
    private static string? RelativeIn(RepositoryFolder folder, RepositoryRecord record)
    {
        var here = SettingsService.ComputerId;
        foreach (var computer in record.Paths.Keys.OrderBy(computer => computer == here ? 0 : 1))
        {
            if (folder.PathOn(computer) is not { } root || record.PathOn(computer) is not { } path)
            {
                continue;
            }

            // another computer's folders are compared as written (they may be of another platform)
            var (folderRoot, repositoryPath) = computer == here
                ? (RepositoryService.NormalizePath(root), RepositoryService.NormalizePath(path))
                : (TrimSeparators(root), TrimSeparators(path));
            if (!string.Equals(folderRoot, repositoryPath, PathComparison) && IsSameOrInside(repositoryPath, folderRoot))
            {
                return repositoryPath[folderRoot.Length..].Replace('\\', '/').Trim('/');
            }
        }

        return null;
    }

    private static string TrimSeparators(string path) => path.Length > 1 ? path.TrimEnd('/', '\\') : path;

    /// <summary>Whether <paramref name="path"/> is <paramref name="parent"/> or lies below it (both normalized).</summary>
    internal static bool IsSameOrInside(string path, string parent)
    {
        if (string.Equals(path, parent, PathComparison))
        {
            return true;
        }

        if (!path.StartsWith(parent, PathComparison) || path.Length <= parent.Length)
        {
            return false;
        }

        return parent.EndsWith('/') || parent.EndsWith('\\') || path[parent.Length] is '/' or '\\';
    }

    private static BusinessException NotFound() => new("Den Projektordner gibt es nicht mehr.");
}

/// <summary>
/// The walk through a project folder: a folder with ".git" (a folder, or a file – a worktree or submodule) is a repository and is not gone into
/// (submodules inside it are not added on their own); a bare repository is skipped. Excluded names, hidden folders and folders below the depth
/// are left out. Links (symbolic links, junctions) are followed after everything else, each real folder only once – a loop ends, and a folder
/// seen directly keeps its direct path. Folders that cannot be read become errors.
/// </summary>
internal static class FolderWalker
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal sealed record Candidate(string Path, string Relative);

    internal sealed record WalkResult(List<Candidate> Repositories, List<FolderScanError> Errors, int FoldersSeen);

    public static WalkResult Walk(Guid folderId, string root, int depth, IReadOnlyList<string> excludes, IProgress<FolderScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var repositories = new List<Candidate>();
        var errors = new List<FolderScanError>();
        var visited = new HashSet<string>(PathComparer);
        var links = new Queue<(string Path, string Real, int Level)>();
        var seen = 0;

        Enter(root, RealOf(root) ?? root, 0);
        while (links.TryDequeue(out var link))
        {
            Enter(link.Path, link.Real, link.Level);
        }

        return new WalkResult(repositories, errors, seen);

        void Enter(string path, string real, int level)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(real))
            {
                return; // seen already (a link back into the walk, or two links to one folder)
            }

            seen++;
            if (IsRepository(path))
            {
                repositories.Add(new Candidate(path, Relative(root, path)));
                progress?.Report(new FolderScanProgress(folderId, path, seen, repositories.Count));
                return;
            }

            if (IsBareRepository(path) || level >= depth)
            {
                return;
            }

            if (seen % 50 == 1)
            {
                progress?.Report(new FolderScanProgress(folderId, path, seen, repositories.Count));
            }

            List<DirectoryInfo> children;
            try
            {
                children = new DirectoryInfo(path).EnumerateDirectories().ToList();
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or SecurityException)
            {
                errors.Add(new FolderScanError(path, "Der Ordner kann nicht gelesen werden."));
                return;
            }

            foreach (var child in children.OrderBy(child => child.Name, StringComparer.Ordinal))
            {
                if (IsHidden(child) || IsExcluded(child.Name, excludes))
                {
                    continue;
                }

                if (IsLink(child))
                {
                    if (RealOf(child.FullName) is { } target)
                    {
                        links.Enqueue((child.FullName, target, level + 1)); // after the direct folders
                    }

                    continue;
                }

                Enter(child.FullName, Path.Combine(real, child.Name), level + 1);
            }
        }
    }

    /// <summary>Whether a folder name matches one of the patterns ('*' and '?', case ignored).</summary>
    public static bool IsExcluded(string name, IReadOnlyList<string> excludes) =>
        excludes.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true));

    public static bool IsRepository(string path)
    {
        var dotGit = Path.Combine(path, ".git");
        return Directory.Exists(dotGit) || File.Exists(dotGit);
    }

    private static bool IsBareRepository(string path) =>
        File.Exists(Path.Combine(path, "HEAD")) && Directory.Exists(Path.Combine(path, "objects")) && Directory.Exists(Path.Combine(path, "refs"));

    private static bool IsHidden(DirectoryInfo directory)
    {
        if (directory.Name.StartsWith('.'))
        {
            return true;
        }

        try
        {
            return OperatingSystem.IsWindows() && directory.Attributes.HasFlag(FileAttributes.Hidden);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool IsLink(DirectoryInfo directory)
    {
        try
        {
            // a symbolic link or a junction (a cloud placeholder is a reparse point too, but no link); the attribute comes with the listing
            return directory.Attributes.HasFlag(FileAttributes.ReparsePoint) && directory.LinkTarget is not null;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>The real folder behind a path (links resolved to the end); null when a link points nowhere.</summary>
    private static string? RealOf(string path)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            if (directory.LinkTarget is null)
            {
                return RepositoryService.NormalizePath(path);
            }

            var target = directory.ResolveLinkTarget(returnFinalTarget: true);
            return target is { Exists: true } ? RepositoryService.NormalizePath(target.FullName) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string Relative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/').Trim('/');
        return relative == "." ? "" : relative;
    }
}
