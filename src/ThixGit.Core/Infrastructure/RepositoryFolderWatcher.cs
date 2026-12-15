namespace ThixGit.Core.Infrastructure;

/// <summary>
/// Watches a project folder for repositories that come or go and raises <see cref="Changed"/> once per burst (2 s of quiet by default). Two
/// FileSystemWatchers on the folder with its subfolders (macOS: FSEvents): folders created, deleted or renamed, and files named ".git" (a
/// worktree or submodule). Only what can change the list counts: a folder up to <see cref="Depth"/> levels below the root, a ".git" one level
/// deeper – never anything inside a repository (a folder on the way that has ".git"), inside a ".git" folder, below an excluded or hidden
/// name. A build in a repository reports nothing. When the watching fails (the folder went away, too many events) it reports once and tries
/// again every few seconds. Events come on a thread-pool thread.
/// </summary>
public sealed class RepositoryFolderWatcher : IDisposable
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly Func<string, bool> _isExcluded;
    private readonly TimeSpan _debounce;
    private readonly Timer _debounceTimer;
    private readonly Timer _retryTimer;
    private readonly List<FileSystemWatcher> _watchers = [];
    private bool _isDisposed;

    /// <param name="root">The project folder.</param>
    /// <param name="depth">How many levels below it a repository may lie.</param>
    /// <param name="isExcludedName">Folder names that do not count (the folder's excludes).</param>
    /// <param name="debounce">Quiet before <see cref="Changed"/> (default 2 s).</param>
    public RepositoryFolderWatcher(string root, int depth, Func<string, bool>? isExcludedName = null, TimeSpan? debounce = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Depth = Math.Max(1, depth);
        _isExcluded = isExcludedName ?? (_ => false);
        _debounce = debounce ?? TimeSpan.FromSeconds(2);
        _debounceTimer = new Timer(_ => Raise(), null, Timeout.Infinite, Timeout.Infinite);
        _retryTimer = new Timer(_ => TryWatch(), null, Timeout.Infinite, Timeout.Infinite);
        TryWatch();
    }

    public string Root { get; }

    public int Depth { get; }

    /// <summary>Whether the folder is watched right now (false while it is missing).</summary>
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

    /// <summary>A repository may have come or gone (on a thread-pool thread).</summary>
    public event EventHandler? Changed;

    /// <summary>Whether a changed path (full) can change the repositories of the folder.</summary>
    internal bool Counts(string fullPath)
    {
        var relative = Path.GetRelativePath(Root, fullPath);
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return false;
        }

        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        // the folders of the path – without a trailing ".git" (the repository is the folder that holds it)
        var isDotGit = segments[^1].Equals(".git", StringComparison.OrdinalIgnoreCase);
        var folders = isDotGit ? segments.Length - 1 : segments.Length;
        if (folders > Depth)
        {
            return false;
        }

        if (segments.Take(folders).Any(name => name.StartsWith('.') || _isExcluded(name)))
        {
            return false;
        }

        // inside a repository: a folder above the last one has ".git"
        var current = Root;
        for (var index = 0; index < folders - 1; index++)
        {
            current = Path.Combine(current, segments[index]);
            var dotGit = Path.Combine(current, ".git");
            if (Directory.Exists(dotGit) || File.Exists(dotGit))
            {
                return false;
            }
        }

        return true;
    }

    private void TryWatch()
    {
        lock (_gate)
        {
            if (_isDisposed || _watchers.Count > 0)
            {
                return;
            }

            if (!Directory.Exists(Root))
            {
                _retryTimer.Change(RetryInterval, Timeout.InfiniteTimeSpan);
                return;
            }

            try
            {
                _watchers.Add(Watch(NotifyFilters.DirectoryName, "*"));
                _watchers.Add(Watch(NotifyFilters.FileName, ".git"));
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                Log.Warning($"Cannot watch the project folder {Root}: {exception.Message}");
                DisposeWatchersLocked();
                _retryTimer.Change(RetryInterval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private FileSystemWatcher Watch(NotifyFilters filter, string pattern)
    {
        var watcher = new FileSystemWatcher(Root, pattern)
        {
            IncludeSubdirectories = true,
            NotifyFilter = filter,
            InternalBufferSize = 64 * 1024,
        };
        watcher.Created += (_, args) => OnEvent(args.FullPath);
        watcher.Deleted += (_, args) => OnEvent(args.FullPath);
        watcher.Renamed += (_, args) =>
        {
            OnEvent(args.OldFullPath);
            OnEvent(args.FullPath);
        };
        watcher.Error += (_, _) => OnError();
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void OnEvent(string fullPath)
    {
        bool counts;
        try
        {
            counts = Counts(fullPath);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            counts = true;
        }

        if (counts)
        {
            Schedule();
        }
    }

    /// <summary>Too many events, or the folder went away: one report, then watching again once it can.</summary>
    private void OnError()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }

            DisposeWatchersLocked();
            _retryTimer.Change(RetryInterval, Timeout.InfiniteTimeSpan);
        }

        Schedule();
    }

    private void Schedule()
    {
        lock (_gate)
        {
            if (!_isDisposed)
            {
                _debounceTimer.Change(_debounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void Raise()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }
        }

        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception)
        {
            Log.Error($"A handler of the watcher of {Root} failed", exception);
        }
    }

    private void DisposeWatchersLocked()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        _watchers.Clear();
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
            DisposeWatchersLocked();
        }

        _debounceTimer.Dispose();
        _retryTimer.Dispose();
    }
}
