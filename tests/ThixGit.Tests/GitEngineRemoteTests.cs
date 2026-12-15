using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// Remotes against a bare "origin" in a temporary folder (file:// – never the network): fetch, pull, push (upstream, rejected, force with
/// lease), tags, remote branches, clone with progress, add/edit/remove remotes, stashes (apply with conflict), cancelling, and the policies
/// that refuse (network, force push, protected branches).
/// </summary>
public sealed class GitEngineRemoteTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private sealed class Collect : IProgress<GitProgress>
    {
        public List<GitProgress> Items { get; } = [];

        public void Report(GitProgress value)
        {
            lock (Items)
            {
                Items.Add(value);
            }
        }
    }

    [Fact]
    public async Task Push_clone_fetch_and_pull_through_a_bare_origin()
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", SetUpstream: true), null);
        Assert.Equal(_repo.Head(), _repo.GitIn(bare, "rev-parse", "main").Trim());

        var progress = new Collect();
        var clone = await GitService.CloneAsync(TestRepo.FileUrl(bare), Path.Combine(_repo.Base, "klon"), progress);
        Assert.Equal("1\n", File.ReadAllText(Path.Combine(clone, "a.txt")));
        Assert.Contains(progress.Items, item => item.Line.StartsWith("Cloning into", StringComparison.Ordinal));
        Assert.Equal("main", (await GitService.StatusAsync(clone)).Branch);

        _repo.Commit(clone, "Aus dem Klon", ("b.txt", "b\n"));
        await GitService.PushAsync(clone, new PushRequest("origin", "main"), null);

        await GitService.FetchAsync(_repo.Root, "origin", prune: true, null);
        Assert.Equal((0, 1), (_repo.Status().Ahead, _repo.Status().Behind));
        var pulled = await GitService.PullAsync(_repo.Root, PullMode.FastForwardOnly, null);
        Assert.True(pulled.Success);
        Assert.True(_repo.Exists("b.txt"));

        _repo.Commit(clone, "Klon zwei", ("c.txt", "c\n"));
        await GitService.PushAsync(clone, new PushRequest("origin", "main"), null);
        _repo.Commit("Lokal", ("d.txt", "d\n"));
        await GitService.FetchAsync(_repo.Root, null, prune: false, null);
        Assert.True((await GitService.PullAsync(_repo.Root, PullMode.Rebase, null)).Success);
        Assert.Equal(["Lokal", "Klon zwei"], (await GitService.LogAsync(_repo.Root, new LogQuery { AllRefs = false, Count = 2 })).Select(commit => commit.Subject));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main"), null);

        Assert.True((await GitService.PullAsync(clone, PullMode.FastForwardOnly, null)).Success);
        _repo.Commit(clone, "Klon drei", ("a.txt", "klon\n"));
        var pushProgress = new Collect();
        await GitService.PushAsync(clone, new PushRequest("origin", "main"), pushProgress);
        _repo.Commit("Lokal zwei", ("a.txt", "lokal\n"));
        await GitService.FetchAsync(_repo.Root, "origin", false, null);
        var conflict = await GitService.PullAsync(_repo.Root, PullMode.Merge, null);
        Assert.Equal((false, true), (conflict.Success, conflict.HasConflicts));
        Assert.Equal(RepositoryOperation.Merge, _repo.Status().Operation);
        await GitService.AbortAsync(_repo.Root);
    }

    [Fact]
    public async Task A_push_behind_the_remote_is_rejected_and_force_with_lease_follows_the_policies()
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", SetUpstream: true), null);
        var clone = await GitService.CloneAsync(TestRepo.FileUrl(bare), Path.Combine(_repo.Base, "klon"), null);
        _repo.Commit(clone, "Fremd", ("x.txt", "x\n"));
        await GitService.PushAsync(clone, new PushRequest("origin", "main"), null);

        _repo.Commit("Eigener", ("y.txt", "y\n"));
        var rejected = await Assert.ThrowsAsync<GitException>(() => GitService.PushAsync(_repo.Root, new PushRequest("origin", "main"), null));
        Assert.True(rejected.IsRejected);
        Assert.Contains("abgelehnt", rejected.Message);

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableForcePush");
        Assert.Contains("DisableForcePush", (await Assert.ThrowsAsync<BusinessException>(() => GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", ForceWithLease: true), null))).Message);
        AccessPolicy.UsePolicyReaderForTests(_ => false, name => name == "ProtectedBranches" ? ["main"] : []);
        Assert.Contains("geschützt", (await Assert.ThrowsAsync<BusinessException>(() => GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", ForceWithLease: true), null))).Message);

        AccessPolicy.UsePolicyReaderForTests(_ => false);
        await GitService.FetchAsync(_repo.Root, "origin", false, null); // like the auto fetch: "Fremd" is fetched, but never integrated here
        var overwrite = await Assert.ThrowsAsync<GitException>(() => GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", ForceWithLease: true), null));
        Assert.True(overwrite.IsRejected);
        Assert.Contains("noch nicht übernommen", overwrite.Message);
        Assert.Equal(_repo.GitIn(clone, "rev-parse", "HEAD").Trim(), _repo.GitIn(bare, "rev-parse", "main").Trim());

        Assert.True((await GitService.RebaseAsync(_repo.Root, "origin/main")).Success);
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main"), null);
        _repo.Tick();
        await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Eigener (geändert)", Amend: true));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", ForceWithLease: true), null); // integrated: the force push goes through
        Assert.Equal(_repo.Head(), _repo.GitIn(bare, "rev-parse", "main").Trim());
    }

    [Fact]
    public async Task The_network_policy_refuses_every_remote_operation()
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableNetwork");

        var calls = new Func<Task>[]
        {
            () => GitService.FetchAsync(_repo.Root, null, false, null),
            () => GitService.PullAsync(_repo.Root, PullMode.Merge, null),
            () => GitService.PushAsync(_repo.Root, new PushRequest("origin", "main"), null),
            () => GitService.PushTagAsync(_repo.Root, "origin", "v1", null),
            () => GitService.DeleteRemoteTagAsync(_repo.Root, "origin", "v1"),
            () => GitService.DeleteRemoteBranchAsync(_repo.Root, "origin", "x"),
            () => GitService.AddRemoteAsync(_repo.Root, "zwei", TestRepo.FileUrl(bare)),
            () => GitService.EditRemoteAsync(_repo.Root, "origin", "origin", TestRepo.FileUrl(bare)),
            () => GitService.RemoveRemoteAsync(_repo.Root, "origin"),
            () => GitService.CloneAsync(TestRepo.FileUrl(bare), Path.Combine(_repo.Base, "klon"), null),
            () => GitService.UpdateSubmodulesAsync(_repo.Root, null),
            () => GitService.InstallGitAsync(null),
        };
        foreach (var call in calls)
        {
            Assert.Contains("DisableNetwork", (await Assert.ThrowsAsync<BusinessException>(call)).Message);
        }

        Assert.False(Directory.Exists(Path.Combine(_repo.Base, "klon")));
    }

    [Fact]
    public async Task Tags_and_branches_on_the_remote_are_pushed_and_deleted()
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main"), null);
        await GitService.CreateTagAsync(_repo.Root, "v1", "HEAD", "Version 1");
        await GitService.PushTagAsync(_repo.Root, "origin", "v1", null);
        Assert.Contains("refs/tags/v1", _repo.GitIn(bare, "show-ref"));
        await GitService.DeleteRemoteTagAsync(_repo.Root, "origin", "v1");
        Assert.DoesNotContain("refs/tags/v1", _repo.GitIn(bare, "show-ref"));
        Assert.Equal("tag", (await Assert.ThrowsAsync<BusinessException>(() => GitService.PushTagAsync(_repo.Root, "origin", "fehlt", null))).Field);

        await GitService.CreateBranchAsync(_repo.Root, "thema", "HEAD", false);
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "thema", RemoteBranch: "thema-remote"), null);
        Assert.Contains("refs/heads/thema-remote", _repo.GitIn(bare, "show-ref"));
        await GitService.DeleteRemoteBranchAsync(_repo.Root, "origin", "origin/thema-remote");
        Assert.DoesNotContain("thema-remote", _repo.GitIn(bare, "show-ref"));
        Assert.DoesNotContain(await GitService.RefsAsync(_repo.Root), entry => entry.Name == "origin/thema-remote");
        Assert.Equal("remote", (await Assert.ThrowsAsync<BusinessException>(() => GitService.PushAsync(_repo.Root, new PushRequest("fehlt", "main"), null))).Field);
        Assert.Equal("branch", (await Assert.ThrowsAsync<BusinessException>(() => GitService.PushAsync(_repo.Root, new PushRequest("origin", "fehlt"), null))).Field);
    }

    [Fact]
    public async Task Remotes_are_added_edited_and_removed_with_checks()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.AddRemoteAsync(_repo.Root, "origin", "https://user:geheim@example.com/team/r.git");
        Assert.Contains("gibt es schon", (await Assert.ThrowsAsync<BusinessException>(() => GitService.AddRemoteAsync(_repo.Root, "origin", "https://example.com/x.git"))).Message);
        Assert.Equal("name", (await Assert.ThrowsAsync<BusinessException>(() => GitService.AddRemoteAsync(_repo.Root, "mit leer", "https://example.com/x.git"))).Field);
        Assert.Equal("url", (await Assert.ThrowsAsync<BusinessException>(() => GitService.AddRemoteAsync(_repo.Root, "zwei", "kein url"))).Field);

        await GitService.EditRemoteAsync(_repo.Root, "origin", "upstream", "git@example.com:team/r.git");
        Assert.Equal([new RemoteInfo("upstream", "git@example.com:team/r.git", "git@example.com:team/r.git")], await GitService.RemotesAsync(_repo.Root));
        await GitService.RemoveRemoteAsync(_repo.Root, "upstream");
        Assert.Empty(await GitService.RemotesAsync(_repo.Root));
        Assert.Equal("name", (await Assert.ThrowsAsync<BusinessException>(() => GitService.RemoveRemoteAsync(_repo.Root, "upstream"))).Field);

        var log = File.ReadAllText(Directory.GetFiles(Path.Combine(_repo.Data.Folder, "logs")).Single());
        Assert.Contains("git remote add origin https://***@example.com/team/r.git", log);
        Assert.DoesNotContain("geheim", log);
    }

    [Fact]
    public async Task Clone_refuses_a_folder_that_is_not_empty_and_cleans_up_after_a_failure()
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main"), null);
        var full = Path.Combine(_repo.Base, "voll");
        Directory.CreateDirectory(full);
        File.WriteAllText(Path.Combine(full, "x.txt"), "x");
        Assert.Equal("targetFolder", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CloneAsync(TestRepo.FileUrl(bare), full, null))).Field);

        var missing = TestRepo.FileUrl(Path.Combine(_repo.Base, "gibt-es-nicht.git"));
        var target = Path.Combine(_repo.Base, "fehlschlag");
        var failure = await Assert.ThrowsAsync<GitException>(() => GitService.CloneAsync(missing, target, null));
        Assert.False(string.IsNullOrWhiteSpace(failure.Details));
        Assert.False(Directory.Exists(target));

        var empty = Path.Combine(_repo.Base, "leer");
        Directory.CreateDirectory(empty);
        var clone = await GitService.CloneAsync(TestRepo.FileUrl(bare), empty, null);
        Assert.True(File.Exists(Path.Combine(clone, "a.txt")));
    }

    [Fact]
    public async Task A_cancelled_git_call_ends_at_once()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GitService.StatusAsync(_repo.Root, cancel.Token));
    }

    [Fact]
    public async Task Stash_push_apply_pop_drop_and_a_conflicting_apply()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await Assert.ThrowsAsync<BusinessException>(() => GitService.StashAsync(_repo.Root, null, false));
        _repo.Write("a.txt", "gestasht\n");
        _repo.Write("neu.txt", "neu\n");
        await GitService.StashAsync(_repo.Root, "Mit neuer Datei", includeUntracked: true);
        Assert.True(_repo.Status().IsClean);
        Assert.Single(await GitService.StashesAsync(_repo.Root));

        var applied = await GitService.StashApplyAsync(_repo.Root, 0, pop: false);
        Assert.True(applied.Success);
        Assert.Equal(("gestasht\n", true), (_repo.Read("a.txt"), _repo.Exists("neu.txt")));
        Assert.Single(await GitService.StashesAsync(_repo.Root));
        await GitService.DiscardAsync(_repo.Root, ["a.txt", "neu.txt"]);

        _repo.Commit("Dazwischen", ("a.txt", "anders\n"));
        var conflict = await GitService.StashApplyAsync(_repo.Root, 0, pop: true);
        Assert.Equal((false, true), (conflict.Success, conflict.HasConflicts));
        Assert.Single(await GitService.StashesAsync(_repo.Root)); // git keeps a stash whose pop conflicted
        await GitService.ResolveWithAsync(_repo.Root, "a.txt", ConflictSide.Ours);
        await GitService.UnstageAllAsync(_repo.Root);
        await GitService.DiscardAsync(_repo.Root, ["a.txt", "neu.txt"]);

        await GitService.StashDropAsync(_repo.Root, 0);
        Assert.Empty(await GitService.StashesAsync(_repo.Root));
        Assert.Equal("index", (await Assert.ThrowsAsync<BusinessException>(() => GitService.StashDropAsync(_repo.Root, 0))).Field);
    }

    [Fact]
    public async Task Init_makes_a_repository_with_the_chosen_branch()
    {
        var root = await GitService.InitAsync(Path.Combine(_repo.Base, "neu", "projekt"), "trunk");
        var info = await GitService.OpenAsync(root);
        Assert.Equal(("trunk", true), (info.HeadBranch, info.IsEmpty));
        Assert.Equal("initialBranch", (await Assert.ThrowsAsync<BusinessException>(() => GitService.InitAsync(Path.Combine(_repo.Base, "x"), "a b"))).Field);
    }
}
