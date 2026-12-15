using System.Collections.Concurrent;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;

namespace ThixGit.Tests;

/// <summary>
/// The repository watcher against a real repository: which paths of the git dir count, one event per burst, work-tree files → Status, refs →
/// Refs, HEAD → Head, objects/locks → nothing, and a folder that is deleted and comes back.
/// </summary>
public sealed class WatcherTests : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly TestRepo _repo = new();
    private readonly BlockingCollection<RepositoryChangeKind> _events = [];
    private RepositoryWatcher? _watcher;

    public void Dispose()
    {
        _watcher?.Dispose();
        _events.Dispose();
        _repo.Dispose();
    }

    private RepositoryWatcher Watch()
    {
        _watcher = new RepositoryWatcher(_repo.Root, new RepositoryWatcherOptions(TimeSpan.FromMilliseconds(150)));
        _watcher.Changed += (_, kind) => _events.Add(kind);
        return _watcher;
    }

    private RepositoryChangeKind Next()
    {
        Assert.True(_events.TryTake(out var kind, Patience), "no change reported");
        return kind;
    }

    /// <summary>Everything reported until nothing came for a while.</summary>
    private List<RepositoryChangeKind> Drain()
    {
        var kinds = new List<RepositoryChangeKind>();
        while (_events.TryTake(out var kind, Quiet))
        {
            kinds.Add(kind);
        }

        return kinds;
    }

    [Theory]
    [InlineData("HEAD", RepositoryChangeKind.Head)]
    [InlineData("index", RepositoryChangeKind.Status)]
    [InlineData("refs/heads/feature/x", RepositoryChangeKind.Refs)]
    [InlineData("refs/remotes/origin/main", RepositoryChangeKind.Refs)]
    [InlineData("refs/stash", RepositoryChangeKind.Stashes)]
    [InlineData("packed-refs", RepositoryChangeKind.Refs)]
    [InlineData("FETCH_HEAD", RepositoryChangeKind.Refs)]
    [InlineData("MERGE_HEAD", RepositoryChangeKind.All)]
    [InlineData("CHERRY_PICK_HEAD", RepositoryChangeKind.All)]
    [InlineData("REVERT_HEAD", RepositoryChangeKind.All)]
    [InlineData("rebase-merge/done", RepositoryChangeKind.All)]
    [InlineData("rebase-apply", RepositoryChangeKind.All)]
    [InlineData("config", RepositoryChangeKind.Config)]
    [InlineData("objects/ab/cdef", null)]
    [InlineData("index.lock", null)]
    [InlineData("refs/heads/main.lock", null)]
    [InlineData("logs/HEAD", null)]
    [InlineData("hooks/pre-commit", null)]
    [InlineData("ORIG_HEAD", null)]
    [InlineData("HEAD/x", null)]
    public void Only_the_state_files_of_the_git_dir_count(string path, RepositoryChangeKind? expected)
    {
        Assert.Equal(expected, RepositoryWatcher.ClassifyGitPath(path));
        Assert.Equal(expected, RepositoryWatcher.ClassifyGitPath(path.Replace('/', '\\')));
    }

    [Fact]
    public void Kinds_of_one_burst_combine()
    {
        Assert.Equal(RepositoryChangeKind.Refs, RepositoryWatcher.Combine(null, RepositoryChangeKind.Refs));
        Assert.Equal(RepositoryChangeKind.Refs, RepositoryWatcher.Combine(RepositoryChangeKind.Refs, RepositoryChangeKind.Refs));
        Assert.Equal(RepositoryChangeKind.All, RepositoryWatcher.Combine(RepositoryChangeKind.Status, RepositoryChangeKind.Refs));
    }

    [Fact]
    public void Paths_git_ignores_report_nothing_but_a_tracked_file_among_them_does()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"), (".gitignore", "bin/\nobj/\n*.log\n"));
        _repo.Write("src/bin/keep.txt", "k\n");
        _repo.Git("add", "-f", "src/bin/keep.txt");
        _repo.Git("commit", "-q", "-m", "Behalten");
        var watcher = Watch();
        var stamps = new ConcurrentQueue<long>();
        watcher.Changed += (_, _) => stamps.Enqueue(watcher.LastEventTimestamp);

        // a build: bin/ and obj/ written, a log, obj/ cleaned away again – all ignored, nothing to report
        for (var index = 0; index < 50; index++)
        {
            _repo.Write($"src/bin/Debug/app{index}.dll", "x\n");
            _repo.Write($"src/obj/cache{index}.json", "x\n");
        }

        _repo.Write("build.log", "x\n");
        Directory.Delete(Path.Combine(_repo.Root, "src", "obj"), recursive: true);
        Assert.Empty(Drain());

        // a tracked file inside an ignored folder counts, so does a normal file among ignored ones
        _repo.Write("src/bin/keep.txt", "k2\n");
        Assert.Equal(RepositoryChangeKind.Status, Next());
        _repo.Write("src/bin/Debug/more.dll", "x\n");
        _repo.Write("src/app.cs", "class App;\n");
        Assert.Equal(RepositoryChangeKind.Status, Next());
        Assert.Empty(Drain());

        // the time of the burst's last file event comes with every report (a reader that started later saw it all)
        Assert.Equal(2, stamps.Count);
        Assert.All(stamps, stamp => Assert.InRange(stamp, 1, System.Diagnostics.Stopwatch.GetTimestamp()));
    }

    [Fact]
    public void Work_tree_changes_come_as_one_status_event_per_burst()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"));
        var watcher = Watch();
        Assert.True(watcher.IsWatching);

        for (var index = 0; index < 5; index++)
        {
            _repo.Write($"ordner/datei{index}.txt", "x\n");
        }

        Assert.Equal(RepositoryChangeKind.Status, Next());
        Assert.Empty(Drain());

        File.Delete(Path.Combine(_repo.Root, "a.txt"));
        Assert.Equal(RepositoryChangeKind.Status, Next());
    }

    [Fact]
    public void Refs_head_and_ignored_git_files()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"));
        Watch();

        _repo.Git("update-ref", "refs/heads/neu", "HEAD");
        Assert.Equal([RepositoryChangeKind.Refs], Drain());

        _repo.Git("symbolic-ref", "HEAD", "refs/heads/neu");
        Assert.Equal([RepositoryChangeKind.Head], Drain());

        _repo.GitIn(_repo.Root, "hash-object", "-w", "--stdin"); // only objects/
        File.WriteAllText(Path.Combine(_repo.Root, ".git", "index.lock"), "");
        File.Delete(Path.Combine(_repo.Root, ".git", "index.lock"));
        Assert.Empty(Drain());

        // index + ref + work tree: one burst says All. A slow machine may split the commit over several debounces (macOS' FSEvents: the
        // work-tree file first; a CI runner: the ref last) – what counts is that the reader is told about both the status and the refs.
        _repo.Commit("Zweiter", ("a.txt", "2\n"));
        var kinds = Drain();
        Assert.NotEmpty(kinds);
        Assert.All(kinds, kind => Assert.Contains(kind, new[] { RepositoryChangeKind.Status, RepositoryChangeKind.Refs, RepositoryChangeKind.Head, RepositoryChangeKind.All }));
        Assert.True(kinds.Contains(RepositoryChangeKind.All) || (kinds.Contains(RepositoryChangeKind.Status) && kinds.Contains(RepositoryChangeKind.Refs)),
            $"status and refs not both reported: {string.Join(", ", kinds)}");
    }

    [Fact]
    public void A_deleted_folder_is_waited_for_and_reported_when_it_is_back()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"));
        var watcher = Watch();

        TestRepo.DeleteFolder(_repo.Root);
        Assert.False(Directory.Exists(_repo.Root));
        var kinds = Drain();
        if (!kinds.Contains(RepositoryChangeKind.All))
        {
            kinds.Add(Next());
        }

        Assert.Contains(RepositoryChangeKind.All, kinds);
        var deadline = DateTime.UtcNow + Patience;
        while (watcher.IsWatching && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }

        Assert.False(watcher.IsWatching);
        Drain();

        Directory.CreateDirectory(_repo.Root);
        _repo.GitIn(_repo.Root, "init", "-q", "-b", "main");
        Assert.Equal(RepositoryChangeKind.All, Next());
        Assert.True(watcher.IsWatching);
        Drain();
        _repo.Write("b.txt", "b\n");
        Assert.Equal(RepositoryChangeKind.Status, Next());
    }
}
