using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>
/// Fetches the open repositories in the background (docs/API.md §2): the repository views register themselves (<see cref="Watch"/>), the app
/// starts the timer (<see cref="Start"/>) with the interval of the settings (<see cref="AppSettings.AutoFetchMinutes"/>, default 10, 0 = off;
/// a change applies at once). Every round runs "git fetch --all" (with --prune when AppSettings.PruneOnFetch) per repository, one after the other, quietly: never while
/// <see cref="IsPaused"/> or the policy DisableNetwork is set, no dialog (credentials only from the hosting accounts,
/// <see cref="CredentialService.BeginBackground"/>), at most <see cref="FetchTimeout"/> per repository. When the upstream of the current
/// branch moved forward, <see cref="NewCommitsOnUpstream"/> tells how many commits came. A failure is logged once per repository until a
/// fetch works again – no spam.
/// </summary>
public static class AutoFetchService
{
    /// <summary>The longest one background fetch may take.</summary>
    public static TimeSpan FetchTimeout { get; set; } = TimeSpan.FromMinutes(5);

    private static readonly object Gate = new();
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly HashSet<string> Roots = new(PathComparer);
    private static readonly Dictionary<string, string> Failures = new(PathComparer);
    private static readonly GitRunOptions ReadOptions = new() { IsRead = true, Check = false };
    private static Timer? _timer;
    private static TimeSpan? _interval;
    private static int _isFetching;
    private static volatile bool _isPaused;

    /// <summary>The upstream of a repository's current branch got new commits: (root, upstream like "origin/main", how many).</summary>
    public static event EventHandler<(string Root, string Branch, int NewCommits)>? NewCommitsOnUpstream;

    /// <summary>Paused by the person (or while a long operation runs): rounds are skipped.</summary>
    public static bool IsPaused
    {
        get => _isPaused;
        set => _isPaused = value;
    }

    /// <summary>The timer runs (Start was called, Stop not yet).</summary>
    public static bool IsStarted
    {
        get
        {
            lock (Gate)
            {
                return _timer is not null;
            }
        }
    }

    /// <summary>The repositories fetched in each round.</summary>
    public static IReadOnlyList<string> WatchedRoots
    {
        get
        {
            lock (Gate)
            {
                return Roots.ToList();
            }
        }
    }

    public static void Watch(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        lock (Gate)
        {
            Roots.Add(GitParsers.NormalizePath(root));
        }
    }

    public static void Unwatch(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        var key = GitParsers.NormalizePath(root);
        lock (Gate)
        {
            Roots.Remove(key);
            Failures.Remove(key);
        }
    }

    public static void Start()
    {
        lock (Gate)
        {
            if (_timer is not null)
            {
                return;
            }

            _timer = new Timer(_ => _ = TickAsync(), null, Timeout.Infinite, Timeout.Infinite);
            SettingsService.Changed += OnSettingsChanged;
            ScheduleLocked(IntervalOf(SettingsService.Get()));
        }
    }

    public static void Stop()
    {
        lock (Gate)
        {
            if (_timer is null)
            {
                return;
            }

            SettingsService.Changed -= OnSettingsChanged;
            _timer.Dispose();
            _timer = null;
            _interval = null;
        }
    }

    /// <summary>
    /// One round now (the timer calls it; tests and "Jetzt abrufen" too): every watched repository, one after the other. Skipped while paused,
    /// with the network policy, or while a round still runs. Returns how many repositories were fetched.
    /// </summary>
    public static async Task<int> FetchNowAsync(CancellationToken cancellationToken = default)
    {
        if (IsPaused || AccessPolicy.IsNetworkDisabled)
        {
            return 0;
        }

        if (Interlocked.Exchange(ref _isFetching, 1) == 1)
        {
            return 0;
        }

        try
        {
            var fetched = 0;
            foreach (var root in WatchedRoots)
            {
                if (cancellationToken.IsCancellationRequested || IsPaused || AccessPolicy.IsNetworkDisabled)
                {
                    break;
                }

                if (await FetchRootAsync(root, cancellationToken))
                {
                    fetched++;
                }
            }

            return fetched;
        }
        finally
        {
            Volatile.Write(ref _isFetching, 0);
        }
    }

    // ---- one repository ----------------------------------------------------------------------------------------------

    private static async Task<bool> FetchRootAsync(string root, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(root))
        {
            return false;
        }

        try
        {
            var remotes = await GitCli.RunAsync(root, ["remote"], ReadOptions, cancellationToken);
            if (!remotes.Succeeded || remotes.Output.Trim().Length == 0)
            {
                return false;
            }

            var before = await UpstreamAsync(root, cancellationToken);
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (CredentialService.BeginBackground())
            {
                timeout.CancelAfter(FetchTimeout);
                try
                {
                    await GitService.FetchAsync(root, null, prune: SettingsService.Get().PruneOnFetch, progress: null, timeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new GitException($"Das Abrufen hat länger als {FetchTimeout.TotalMinutes:0} Minuten gedauert.", "", -1) { Failure = GitFailure.Timeout };
                }
            }

            Recovered(root);
            var after = await UpstreamAsync(root, cancellationToken);
            await ReportNewCommitsAsync(root, before, after, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is GitException or BusinessException)
        {
            Failed(root, exception is GitException git ? git.Failure + ": " + GitCli.StripCredentials(git.Message) : exception.Message);
            return false;
        }
    }

    private static async Task ReportNewCommitsAsync(string root, (string Name, string Sha)? before, (string Name, string Sha)? after, CancellationToken cancellationToken)
    {
        if (before is not { } old || after is not { } now || old.Name != now.Name || old.Sha == now.Sha)
        {
            return;
        }

        var forward = await GitCli.RunAsync(root, ["merge-base", "--is-ancestor", old.Sha, now.Sha], ReadOptions, cancellationToken);
        if (!forward.Succeeded)
        {
            return; // rewritten (force push): no "new commits"
        }

        var count = await GitCli.RunAsync(root, ["rev-list", "--count", $"{old.Sha}..{now.Sha}"], ReadOptions, cancellationToken);
        if (!count.Succeeded || !int.TryParse(count.Output.Trim(), out var newCommits) || newCommits <= 0)
        {
            return;
        }

        Log.Info($"Auto fetch: {newCommits} new commit(s) on {now.Name} in {root}");
        NewCommitsOnUpstream?.Invoke(null, (root, now.Name, newCommits));
    }

    /// <summary>The upstream of the current branch ("origin/main") and its commit; null when detached or without upstream.</summary>
    private static async Task<(string Name, string Sha)?> UpstreamAsync(string root, CancellationToken cancellationToken)
    {
        var name = await GitCli.RunAsync(root, ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{upstream}"], ReadOptions, cancellationToken);
        if (!name.Succeeded || name.Output.Trim().Length == 0)
        {
            return null;
        }

        var sha = await GitCli.RunAsync(root, ["rev-parse", "--verify", "-q", "@{upstream}"], ReadOptions, cancellationToken);
        return sha.Succeeded ? (name.Output.Trim(), sha.Output.Trim()) : null;
    }

    private static void Failed(string root, string reason)
    {
        lock (Gate)
        {
            if (Failures.TryGetValue(root, out var known) && known == reason)
            {
                return;
            }

            Failures[root] = reason;
        }

        Log.Warning($"Auto fetch of {root} failed ({reason}); further failures of the same kind are not logged");
    }

    private static void Recovered(string root)
    {
        bool hadFailed;
        lock (Gate)
        {
            hadFailed = Failures.Remove(root);
        }

        if (hadFailed)
        {
            Log.Info($"Auto fetch of {root} works again");
        }
    }

    // ---- timer -------------------------------------------------------------------------------------------------------

    private static async Task TickAsync()
    {
        try
        {
            await FetchNowAsync();
        }
        catch (Exception exception)
        {
            Log.Error("Auto fetch round failed", exception);
        }
    }

    private static void OnSettingsChanged(object? sender, AppSettings settings)
    {
        lock (Gate)
        {
            if (_timer is not null)
            {
                ScheduleLocked(IntervalOf(settings));
            }
        }
    }

    private static void ScheduleLocked(TimeSpan? interval)
    {
        if (_timer is null || interval == _interval)
        {
            return;
        }

        _interval = interval;
        if (interval is { } every)
        {
            _timer.Change(every, every);
        }
        else
        {
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private static TimeSpan? IntervalOf(AppSettings settings) =>
        settings.AutoFetchMinutes <= 0 ? null : TimeSpan.FromMinutes(Math.Min(settings.AutoFetchMinutes, 24 * 60));
}
