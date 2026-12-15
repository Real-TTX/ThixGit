using System.Diagnostics;
using System.Text;
using ThixGit.Core.Git;

namespace ThixGit.Core.Infrastructure;

/// <summary>How a <see cref="RepositoryWatcher"/> waits: changes within <see cref="Debounce"/> of each other come as one event.</summary>
public sealed record RepositoryWatcherOptions(TimeSpan Debounce)
{
    public static RepositoryWatcherOptions Default { get; } = new(TimeSpan.FromMilliseconds(300));
}

/// <summary>
/// Watches one repository for changes made outside ThixGit (an editor, a terminal, another git client) and raises <see cref="Changed"/>
/// once per burst (debounce, 300 ms by default). A FileSystemWatcher on the working folder with its subfolders (macOS: FSEvents) – inside the
/// git dir only what tells the state: HEAD, index, refs/**, packed-refs, MERGE_HEAD, rebase-merge/**, rebase-apply/**, CHERRY_PICK_HEAD,
/// REVERT_HEAD, FETCH_HEAD, config; never objects/, logs/ or *.lock. A worktree's or submodule's ".git" file points to its git dir, which is
/// watched too. The kinds: work-tree files → Status, refs → Refs (refs/stash → Stashes), HEAD → Head, index → Status, config → Config, an
/// operation's files → All; several kinds in one burst → All. The folder may go away (deleted, a drive unplugged): a check every second lets
/// go of it (All), waits for it to come back and then reports All again. Events come on a thread-pool thread. Work-tree paths git ignores
/// (bin/, obj/, node_modules/ … – `git check-ignore` once per burst for its paths) do not count: a build in the folder reports nothing.
/// </summary>
public sealed class RepositoryWatcher : IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>More work-tree paths in one burst are not checked one by one: the burst counts as Status.</summary>
    internal const int MaxCheckedPaths = 5000;

    private static readonly GitRunOptions CheckIgnoreOptions = new() { IsRead = true, Check = false, Timeout = TimeSpan.FromSeconds(20) };

    private readonly object _gate = new();
    private readonly RepositoryWatcherOptions _options;
    private readonly Timer _debounce;
    private readonly Timer _check;
    private readonly List<FileSystemWatcher> _watchers = [];
    private string? _gitDir;
    private FileSystemWatcher? _gitDirWatcher;
    private readonly SemaphoreSlim _flushing = new(1, 1);
    private readonly HashSet<string> _workTreePaths = new(StringComparer.Ordinal);
    private RepositoryChangeKind? _pending;
    private bool _tooManyPaths;
    private long _lastEvent;
    private bool _isDisposed;

    public RepositoryWatcher(string root, RepositoryWatcherOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _options = options ?? RepositoryWatcherOptions.Default;
        _debounce = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        _check = new Timer(_ => Check(), null, CheckInterval, CheckInterval);
        TryWatch(); // a missing folder is watched once it is there (Check)
    }

    /// <summary>One burst of changes (on a thread-pool thread).</summary>
    public event EventHandler<RepositoryChangeKind>? Changed;

    /// <summary>
    /// When the last file event of the burst being reported came (<see cref="Stopwatch.GetTimestamp"/>): read it in a handler of
    /// <see cref="Changed"/> – a reader that started after it has seen the whole burst already. Bursts are reported one after the other.
    /// </summary>
    public long LastEventTimestamp { get; private set; }

    public string Root { get; }

    /// <summary>The folder is there and watched (false while it is missing).</summary>
    public bool IsWatching
    {
        get
        {
            lock (_gate)
            {
                return _watchers.Count > 0;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            StopWatchersLocked();
        }

        _debounce.Dispose();
        _check.Dispose();
    }

    // ---- classification --------------------------------------------------------------------------------------------

    /// <summary>
    /// The kind of change of a path relative to the git dir (forward slashes); null = not interesting (objects, logs, locks, hooks …).
    /// </summary>
    public static RepositoryChangeKind? ClassifyGitPath(string relative)
    {
        var path = relative.Replace('\\', '/').Trim('/');
        if (path.Length == 0 || path.EndsWith(".lock", StringComparison.Ordinal))
        {
            return null;
        }

        var first = path.Split('/')[0];
        switch (first)
        {
            case "HEAD":
                return path == "HEAD" ? RepositoryChangeKind.Head : null;
            case "index":
                return path == "index" ? RepositoryChangeKind.Status : null;
            case "packed-refs":
            case "FETCH_HEAD":
                return path == first ? RepositoryChangeKind.Refs : null;
            case "config":
                return path == "config" ? RepositoryChangeKind.Config : null;
            case "refs":
                return path == "refs/stash" ? RepositoryChangeKind.Stashes : RepositoryChangeKind.Refs;
            case "MERGE_HEAD":
            case "CHERRY_PICK_HEAD":
            case "REVERT_HEAD":
                return path == first ? RepositoryChangeKind.All : null;
            case "rebase-merge":
            case "rebase-apply":
                return RepositoryChangeKind.All;
            default:
                return null;
        }
    }

    /// <summary>Two kinds of one burst: the same stays, different ones become All.</summary>
    public static RepositoryChangeKind Combine(RepositoryChangeKind? first, RepositoryChangeKind second) =>
        first is null || first == second ? second : RepositoryChangeKind.All;

    /// <summary>
    /// The kind of a change, from its name relative to the watched folder (the event's Name – not FullPath, which FSEvents may report under
    /// another spelling of the folder, /private/var for /var); null when it does not matter. <paramref name="contentOnly"/>: a "changed"
    /// event (a folder's own time stamp), which never counts for the git dir itself.
    /// </summary>
    private RepositoryChangeKind? Classify(object sender, string? name, bool contentOnly = false) => Classify(sender, name, contentOnly, out _);

    /// <summary>As above; <paramref name="workTreePath"/> is the path of a work-tree change (checked against git's ignore rules later).</summary>
    private RepositoryChangeKind? Classify(object sender, string? name, bool contentOnly, out string? workTreePath)
    {
        workTreePath = null;
        var relative = (name ?? "").Replace('\\', '/').Trim('/');
        if (ReferenceEquals(sender, _gitDirWatcher))
        {
            return relative.Length == 0 ? (contentOnly ? null : RepositoryChangeKind.All) : ClassifyGitPath(relative);
        }

        if (relative.Length == 0)
        {
            return contentOnly ? null : RepositoryChangeKind.All;
        }

        if (relative.Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            return contentOnly ? null : RepositoryChangeKind.All; // the folder itself: only its creation, deletion or renaming counts
        }

        if (relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
        {
            return ClassifyGitPath(relative[5..]);
        }

        // a nested repository's own git dir (a submodule's, an embedded clone's) is not ours
        if (relative.Contains("/.git/", StringComparison.Ordinal))
        {
            return null;
        }

        workTreePath = relative;
        return RepositoryChangeKind.Status;
    }

    private static bool IsInside(string path, string folder, out string relative)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        relative = "";
        if (path.Equals(folder, comparison))
        {
            return true;
        }

        if (!path.StartsWith(folder + "/", comparison))
        {
            return false;
        }

        relative = path[(folder.Length + 1)..];
        return true;
    }

    // ---- watching --------------------------------------------------------------------------------------------------

    private bool TryWatch()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return true;
            }

            StopWatchersLocked();
            if (!Directory.Exists(Root))
            {
                return false;
            }

            try
            {
                _gitDir = ResolveGitDir(Root);
                _watchers.Add(CreateWatcher(Root));
                if (_gitDir is not null && !IsInside(_gitDir.Replace('\\', '/'), Root.Replace('\\', '/'), out _) && Directory.Exists(_gitDir))
                {
                    _gitDirWatcher = CreateWatcher(_gitDir);
                    _watchers.Add(_gitDirWatcher);
                }

                return true;
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                Log.Warning($"Watching {Root} failed ({exception.Message})");
                StopWatchersLocked();
                return false;
            }
        }
    }

    /// <summary>The git dir: "&lt;root&gt;/.git", or where a ".git" file ("gitdir: …") points.</summary>
    private static string? ResolveGitDir(string root)
    {
        var dotGit = Path.Combine(root, ".git");
        if (Directory.Exists(dotGit))
        {
            return dotGit;
        }

        if (!File.Exists(dotGit))
        {
            return null;
        }

        var line = File.ReadLines(dotGit).FirstOrDefault(entry => entry.StartsWith("gitdir:", StringComparison.Ordinal));
        if (line is null)
        {
            return null;
        }

        var target = line["gitdir:".Length..].Trim();
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Combine(root, target)));
    }

    private FileSystemWatcher CreateWatcher(string folder)
    {
        var watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        watcher.Changed += OnFileEvent;
        watcher.Created += OnFileEvent;
        watcher.Deleted += OnFileEvent;
        watcher.Renamed += OnRenamed;
        watcher.Error += OnError;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void StopWatchersLocked()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnFileEvent;
            watcher.Created -= OnFileEvent;
            watcher.Deleted -= OnFileEvent;
            watcher.Renamed -= OnRenamed;
            watcher.Error -= OnError;
            watcher.Dispose();
        }

        _watchers.Clear();
        _gitDirWatcher = null;
    }

    private void OnFileEvent(object sender, FileSystemEventArgs change)
    {
        if (change.ChangeType == WatcherChangeTypes.Deleted && !Directory.Exists(Root))
        {
            Lost();
            return;
        }

        // a folder's own "changed" (its time stamps – NTFS also writes them late when the folder is read, e.g. by git check-ignore) says
        // nothing: what happens inside it comes as events of its own
        if (change.ChangeType == WatcherChangeTypes.Changed && Directory.Exists(change.FullPath))
        {
            return;
        }

        var kind = Classify(sender, change.Name, change.ChangeType == WatcherChangeTypes.Changed, out var path);
        Note(kind, path);
    }

    private void OnRenamed(object sender, RenamedEventArgs change)
    {
        if (!Directory.Exists(Root))
        {
            Lost();
            return;
        }

        // git writes "index.lock" and renames it to "index": the new name counts (the old one too, for a ref renamed away)
        var kind = Classify(sender, change.Name, false, out var path);
        var old = Classify(sender, change.OldName, false, out var oldPath);
        if (path is not null && oldPath is not null)
        {
            Note(kind, path);
            Note(old, oldPath);
            return;
        }

        Note(kind is null ? old : old is null ? kind : Combine(kind, old.Value));
    }

    /// <summary>The buffer overflowed or the watcher broke: a full refresh and a new watcher (now, or by the periodic check).</summary>
    private void OnError(object sender, ErrorEventArgs error)
    {
        Log.Info($"Watcher of {Root}: {error.GetException().Message}");
        if (!Directory.Exists(Root))
        {
            Lost();
            return;
        }

        Note(RepositoryChangeKind.All);
        TryWatch();
    }

    /// <summary>The folder is gone: let go of it (Windows keeps a deleted folder "pending" while a handle is open) and report All.</summary>
    private void Lost()
    {
        lock (_gate)
        {
            if (_isDisposed || _watchers.Count == 0)
            {
                return;
            }

            StopWatchersLocked();
        }

        Note(RepositoryChangeKind.All);
    }

    /// <summary>
    /// Every <see cref="CheckInterval"/>: a watched folder that is gone is let go (no watcher reports its own folder reliably); a missing one
    /// that is back is watched again and reported (All).
    /// </summary>
    private void Check()
    {
        bool isWatching;
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            isWatching = _watchers.Count > 0;
        }

        if (isWatching)
        {
            if (!Directory.Exists(Root))
            {
                Lost();
            }

            return;
        }

        if (Directory.Exists(Root) && TryWatch() && IsWatching)
        {
            Note(RepositoryChangeKind.All);
        }
    }

    /// <summary>Notes a change of the burst; a work-tree change (<paramref name="workTreePath"/>) waits for the ignore check of the flush.</summary>
    private void Note(RepositoryChangeKind? kind, string? workTreePath = null)
    {
        if (kind is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            if (workTreePath is null || kind != RepositoryChangeKind.Status)
            {
                _pending = Combine(_pending, kind.Value);
            }
            else if (!_tooManyPaths && _workTreePaths.Add(workTreePath) && _workTreePaths.Count > MaxCheckedPaths)
            {
                _tooManyPaths = true; // the burst counts as Status without checking
                _workTreePaths.Clear();
            }

            _lastEvent = Stopwatch.GetTimestamp();
            _debounce.Change(_options.Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush() => _ = FlushAsync();

    /// <summary>
    /// Reports the burst: the git dir's kinds as they are, the work-tree paths only when git does not ignore all of them. One flush at a time
    /// (the ignore check takes a moment; a burst meanwhile waits for the next flush).
    /// </summary>
    private async Task FlushAsync()
    {
        await _flushing.WaitAsync();
        try
        {
            RepositoryChangeKind? kind;
            List<string> paths;
            bool tooMany;
            long lastEvent;
            lock (_gate)
            {
                if (_isDisposed)
                {
                    return;
                }

                kind = _pending;
                paths = [.. _workTreePaths];
                tooMany = _tooManyPaths;
                lastEvent = _lastEvent;
                _pending = null;
                _workTreePaths.Clear();
                _tooManyPaths = false;
            }

            if (tooMany || (paths.Count > 0 && !await AllIgnoredAsync(paths)))
            {
                kind = Combine(kind, RepositoryChangeKind.Status);
            }

            if (kind is not { } reported)
            {
                return;
            }

            lock (_gate)
            {
                if (_isDisposed)
                {
                    return;
                }
            }

            LastEventTimestamp = lastEvent;
            Changed?.Invoke(this, reported);
        }
        catch (Exception exception)
        {
            Log.Error($"A handler of the watcher of {Root} failed", exception);
        }
        finally
        {
            _flushing.Release();
        }
    }

    /// <summary>
    /// Whether git ignores every one of these work-tree paths (`git check-ignore --stdin -z`: tracked files never count as ignored). Any doubt –
    /// git missing, not a repository, a path in a submodule – is "no".
    /// </summary>
    private async Task<bool> AllIgnoredAsync(IReadOnlyCollection<string> paths)
    {
        try
        {
            // a path that is gone (obj/ cleaned) may have been a folder: git matches "obj/" patterns on it only with the trailing slash
            var input = new StringBuilder();
            var gone = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                input.Append(path).Append('\0');
                var full = Path.Combine(Root, path);
                if (!File.Exists(full) && !Directory.Exists(full))
                {
                    gone.Add(path);
                    input.Append(path).Append("/\0");
                }
            }

            var result = await GitCli.RunAsync(Root, ["check-ignore", "--stdin", "-z"], CheckIgnoreOptions with { Input = input.ToString() });
            if (result.ExitCode != 0)
            {
                return false; // 1: none ignored, 128: an error
            }

            var ignored = result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            return paths.All(path => ignored.Contains(path) || (gone.Contains(path) && ignored.Contains(path + "/")));
        }
        catch (Exception exception) when (exception is GitException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
