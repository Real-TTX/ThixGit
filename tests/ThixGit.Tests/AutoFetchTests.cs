using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The auto fetch against a bare origin that another clone moved forward (file:// – never the network): new commits on the upstream are
/// reported once with their count, paused and DisableNetwork skip the round, a failing remote is logged once, the timer follows the settings.
/// </summary>
public sealed class AutoFetchTests : IDisposable
{
    private readonly TestRepo _repo = new();
    private readonly List<(string Root, string Branch, int NewCommits)> _reports = [];

    public AutoFetchTests()
    {
        AutoFetchService.NewCommitsOnUpstream += OnNewCommits;
    }

    public void Dispose()
    {
        AutoFetchService.NewCommitsOnUpstream -= OnNewCommits;
        AutoFetchService.Stop();
        AutoFetchService.IsPaused = false;
        foreach (var root in AutoFetchService.WatchedRoots)
        {
            AutoFetchService.Unwatch(root);
        }

        _repo.Dispose();
    }

    private void OnNewCommits(object? sender, (string Root, string Branch, int NewCommits) report)
    {
        lock (_reports)
        {
            _reports.Add(report);
        }
    }

    /// <summary>The main repository tracking origin/main, and a second clone that pushes <paramref name="commits"/> commits to origin.</summary>
    private string PrepareOriginMovedForward(int commits)
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", SetUpstream: true), null).GetAwaiter().GetResult();

        var other = GitService.CloneAsync(TestRepo.FileUrl(bare), Path.Combine(_repo.Base, "andere"), null).GetAwaiter().GetResult();
        for (var index = 0; index < commits; index++)
        {
            _repo.Commit(other, $"Von anderswo {index}", ("b.txt", $"{index}\n"));
        }

        GitService.PushAsync(other, new PushRequest("origin", "main"), null).GetAwaiter().GetResult();
        return other;
    }

    [Fact]
    public async Task New_commits_on_the_upstream_are_reported_once_with_their_count()
    {
        PrepareOriginMovedForward(2);
        AutoFetchService.Watch(_repo.Root);
        AutoFetchService.Watch(_repo.Root + Path.DirectorySeparatorChar); // the same repository once
        Assert.Single(AutoFetchService.WatchedRoots);

        Assert.Equal(1, await AutoFetchService.FetchNowAsync());
        var report = Assert.Single(_reports);
        Assert.Equal((GitParsers.NormalizePath(_repo.Root), "origin/main", 2), report);
        Assert.Equal(2, _repo.Status().Behind);

        Assert.Equal(1, await AutoFetchService.FetchNowAsync()); // nothing new
        Assert.Single(_reports);

        AutoFetchService.Unwatch(_repo.Root);
        Assert.Equal(0, await AutoFetchService.FetchNowAsync());
    }

    [Fact]
    public async Task Paused_and_the_network_policy_skip_the_round()
    {
        PrepareOriginMovedForward(1);
        AutoFetchService.Watch(_repo.Root);

        AutoFetchService.IsPaused = true;
        Assert.Equal(0, await AutoFetchService.FetchNowAsync());
        AutoFetchService.IsPaused = false;

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableNetwork");
        Assert.Equal(0, await AutoFetchService.FetchNowAsync());
        Assert.Empty(_reports);
        Assert.Equal(0, _repo.Status().Behind);

        AccessPolicy.UsePolicyReaderForTests(_ => false);
        Assert.Equal(1, await AutoFetchService.FetchNowAsync());
        Assert.Single(_reports);
    }

    [Fact]
    public async Task A_failing_remote_is_logged_once_and_a_repository_without_remote_is_skipped()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"));
        var lonely = _repo.Init("ohne-remote");
        AutoFetchService.Watch(lonely);
        AutoFetchService.Watch(_repo.Root);
        _repo.Git("remote", "add", "origin", TestRepo.FileUrl(Path.Combine(_repo.Base, "gibts-nicht.git")));

        Assert.Equal(0, await AutoFetchService.FetchNowAsync());
        Assert.Equal(0, await AutoFetchService.FetchNowAsync());
        var log = string.Concat(Directory.GetFiles(AppPaths.LogDirectory).Select(File.ReadAllText));
        Assert.Equal(1, CountOf(log, "Auto fetch of " + GitParsers.NormalizePath(_repo.Root) + " failed"));
        Assert.Equal(0, CountOf(log, "Auto fetch of " + GitParsers.NormalizePath(lonely)));
    }

    [Fact]
    public async Task A_repository_whose_view_writes_is_skipped_and_its_write_waits_for_a_running_fetch()
    {
        PrepareOriginMovedForward(1);
        AutoFetchService.Watch(_repo.Root);

        // the view runs a write: the round leaves the repository alone (no lock fight over refs/remotes or FETCH_HEAD)
        using (await AutoFetchService.EnterBusyAsync(_repo.Root))
        {
            Assert.True(AutoFetchService.IsBusy(_repo.Root + Path.DirectorySeparatorChar));
            var round = await AutoFetchService.FetchAllAsync();
            Assert.Equal((1, 0, 0, 1), (round.Repositories, round.Fetched, round.Failed, round.Skipped));
            Assert.Equal(0, _repo.Status().Behind);
        }

        Assert.False(AutoFetchService.IsBusy(_repo.Root));

        // a write that begins while a background fetch of the repository runs waits until that fetch is done
        var fetching = Task.Run(() => AutoFetchService.FetchNowAsync());
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!AutoFetchService.IsFetchingRoot(_repo.Root) && !fetching.IsCompleted && DateTime.UtcNow < deadline)
        {
            await Task.Delay(1);
        }

        using (await AutoFetchService.EnterBusyAsync(_repo.Root))
        {
            Assert.False(AutoFetchService.IsFetchingRoot(_repo.Root));
        }

        Assert.Equal(1, await fetching);
        Assert.Equal(1, _repo.Status().Behind);
    }

    [Fact]
    public async Task A_repository_in_the_middle_of_a_merge_is_not_fetched()
    {
        PrepareOriginMovedForward(1);
        _repo.Git("checkout", "-q", "-b", "seite");
        _repo.Commit("Seite", ("a.txt", "seite\n"));
        _repo.Git("checkout", "-q", "main");
        _repo.Commit("Haupt", ("a.txt", "haupt\n"));
        Assert.True((await GitService.MergeAsync(_repo.Root, new MergeRequest("seite"))).HasConflicts);
        AutoFetchService.Watch(_repo.Root);

        var round = await AutoFetchService.FetchAllAsync();
        Assert.Equal((0, 1), (round.Fetched, round.Skipped));
        Assert.Empty(_reports);

        await GitService.AbortAsync(_repo.Root);
        Assert.Equal(1, (await AutoFetchService.FetchAllAsync()).Fetched);
    }

    [Fact]
    public async Task Alle_abrufen_runs_while_paused_without_touching_the_pause_and_says_why_nothing_ran()
    {
        PrepareOriginMovedForward(1);
        Assert.Equal(new AutoFetchRound(0, 0, 0, 0), await AutoFetchService.FetchAllAsync());

        AutoFetchService.Watch(_repo.Root);
        AutoFetchService.IsPaused = true;
        Assert.True((await AutoFetchService.FetchNowAsync()) == 0 && (await AutoFetchService.FetchAllAsync()).Fetched == 1);
        Assert.True(AutoFetchService.IsPaused);
        Assert.Single(_reports);

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableNetwork");
        try
        {
            Assert.True((await AutoFetchService.FetchAllAsync()).NetworkDisabled);
        }
        finally
        {
            AccessPolicy.UsePolicyReaderForTests(_ => false);
        }
    }

    [Fact]
    public void The_timer_follows_the_settings()
    {
        Assert.Equal(10, new AppSettings().AutoFetchMinutes);
        AutoFetchService.Start();
        Assert.True(AutoFetchService.IsStarted);
        SettingsService.Update(settings => settings with { AutoFetchMinutes = 0 });
        SettingsService.Update(settings => settings with { AutoFetchMinutes = 3 });
        Assert.Equal(3, SettingsService.Get().AutoFetchMinutes);
        AutoFetchService.Start(); // twice is once
        AutoFetchService.Stop();
        Assert.False(AutoFetchService.IsStarted);
    }

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var index = text.IndexOf(part, StringComparison.Ordinal); index >= 0; index = text.IndexOf(part, index + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
