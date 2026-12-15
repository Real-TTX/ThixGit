using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// Undo and redo against real git, one test per kind of action (commit – also the first –, amend, checkout – also of a remote branch –,
/// branches, tags, reset, merge, rebase, cherry-pick, revert, stash), and the rules: nothing moves when HEAD moved or local changes would be
/// lost (the German reason), undo/redo record nothing, a new action clears redo, at most 20 entries, the Changed event, protected branches.
/// </summary>
public sealed class UndoTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose()
    {
        UndoService.Clear(_repo.Root);
        _repo.Dispose();
    }

    private string Root => _repo.Root;

    private string? Branch() => GitService.CurrentBranchAsync(Root, default).GetAwaiter().GetResult();

    private bool BranchExists(string name) => _repo.Git("branch", "--list", name).Trim().Length > 0;

    private string Rev(string revision) => _repo.Git("rev-parse", revision).Trim();

    [Fact]
    public async Task A_commit_is_undone_with_its_changes_staged_and_redone()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        var second = _repo.Commit("Zweiter", ("a.txt", "2\n"));
        Assert.Equal("Commit „Zweiter“", UndoService.NextUndo(Root)?.Description);
        Assert.Equal(UndoKind.Commit, UndoService.NextUndo(Root)?.Kind);
        Assert.Null(await UndoService.WhyNotUndoAsync(Root));

        await UndoService.UndoAsync(Root);
        Assert.Equal(first, _repo.Head());
        Assert.Equal("2\n", _repo.Git("show", ":a.txt"));
        Assert.Equal(["a.txt"], _repo.Status().Staged.Select(change => change.Path));
        Assert.Equal("Commit „Zweiter“", UndoService.NextRedo(Root)?.Description);
        Assert.Equal("Commit „Erster“", UndoService.NextUndo(Root)?.Description);

        await UndoService.RedoAsync(Root);
        Assert.Equal(second, _repo.Head());
        Assert.True(_repo.Status().IsClean);
        Assert.Null(UndoService.NextRedo(Root));
    }

    [Fact]
    public async Task The_very_first_commit_goes_back_to_an_empty_branch()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        await UndoService.UndoAsync(Root);
        Assert.Null(_repo.Status().HeadSha);
        Assert.Equal("main", Branch());
        Assert.Equal(["a.txt"], _repo.Status().Staged.Select(change => change.Path));
        Assert.Equal("Es gibt nichts rückgängig zu machen.", await UndoService.WhyNotUndoAsync(Root));

        await UndoService.RedoAsync(Root);
        Assert.Equal(first, _repo.Head());
    }

    [Fact]
    public async Task An_amend_is_undone_and_its_changes_stay_staged()
    {
        var original = _repo.Commit("Erster", ("a.txt", "1\n"));
        _repo.Write("b.txt", "neu\n");
        await GitService.StageAllAsync(Root);
        var amended = await GitService.CreateCommitAsync(Root, new CommitRequest("Erster, geändert", Amend: true));

        await UndoService.UndoAsync(Root);
        Assert.Equal(original, _repo.Head());
        Assert.Equal(["b.txt"], _repo.Status().Staged.Select(change => change.Path));
        await UndoService.RedoAsync(Root);
        Assert.Equal(amended, _repo.Head());
    }

    [Fact]
    public async Task A_checkout_goes_back_and_a_created_tracking_branch_goes_too()
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.PushAsync(Root, new PushRequest("origin", "main", SetUpstream: true), null);
        await GitService.CreateBranchAsync(Root, "neu", "", checkout: true);
        var feature = _repo.Commit("Neu", ("b.txt", "b\n"));
        await GitService.PushAsync(Root, new PushRequest("origin", "neu"), null);
        await GitService.CheckoutAsync(Root, "main");
        await GitService.DeleteBranchAsync(Root, "neu", force: true);
        _ = bare;

        await GitService.CheckoutAsync(Root, "origin/neu"); // creates the local "neu" tracking origin/neu
        Assert.Equal("neu", Branch());
        await UndoService.UndoAsync(Root);
        Assert.Equal("main", Branch());
        Assert.False(BranchExists("neu"));

        await UndoService.RedoAsync(Root);
        Assert.Equal("neu", Branch());
        Assert.Equal(feature, _repo.Head());
        Assert.Equal("origin/neu", _repo.Git("rev-parse", "--abbrev-ref", "neu@{upstream}").Trim());

        // a detached checkout goes back to the branch as well
        await GitService.CheckoutAsync(Root, "main");
        await GitService.CheckoutAsync(Root, feature);
        Assert.Null(Branch());
        await UndoService.UndoAsync(Root);
        Assert.Equal("main", Branch());
    }

    [Fact]
    public async Task Created_deleted_and_renamed_branches_come_back()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.CreateBranchAsync(Root, "eins", "", checkout: false);
        await UndoService.UndoAsync(Root);
        Assert.False(BranchExists("eins"));
        await UndoService.RedoAsync(Root);
        Assert.Equal(first, Rev("eins"));

        await GitService.CreateBranchAsync(Root, "zwei", "", checkout: true);
        await UndoService.UndoAsync(Root); // it was checked out: back to main, then deleted
        Assert.Equal("main", Branch());
        Assert.False(BranchExists("zwei"));
        await UndoService.RedoAsync(Root);
        Assert.Equal("zwei", Branch());
        await GitService.CheckoutAsync(Root, "main");

        _repo.Git("branch", "--set-upstream-to=main", "eins");
        await GitService.DeleteBranchAsync(Root, "eins", force: false);
        await UndoService.UndoAsync(Root);
        Assert.Equal(first, Rev("eins"));
        Assert.Equal("main", _repo.Git("rev-parse", "--abbrev-ref", "eins@{upstream}").Trim());
        await UndoService.RedoAsync(Root);
        Assert.False(BranchExists("eins"));

        await GitService.RenameBranchAsync(Root, "zwei", "drei");
        await UndoService.UndoAsync(Root);
        Assert.True(BranchExists("zwei"));
        Assert.False(BranchExists("drei"));
        await UndoService.RedoAsync(Root);
        Assert.True(BranchExists("drei"));
    }

    [Fact]
    public async Task Annotated_tags_come_back_as_they_were()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.CreateTagAsync(Root, "v1", "", "Version eins");
        var tagObject = Rev("refs/tags/v1");
        await UndoService.UndoAsync(Root);
        Assert.Equal("", _repo.Git("tag", "--list", "v1").Trim());
        await UndoService.RedoAsync(Root);
        Assert.Equal(tagObject, Rev("refs/tags/v1"));

        await GitService.DeleteTagAsync(Root, "v1");
        await UndoService.UndoAsync(Root);
        Assert.Equal(tagObject, Rev("refs/tags/v1"));
        Assert.Equal(first, Rev("v1^{commit}"));
        Assert.Equal("Version eins", _repo.Git("tag", "-l", "--format=%(contents:subject)", "v1").Trim());
        await UndoService.RedoAsync(Root);
        Assert.Equal("", _repo.Git("tag", "--list", "v1").Trim());

        await GitService.CreateTagAsync(Root, "leicht", first, null);
        await UndoService.UndoAsync(Root);
        await UndoService.RedoAsync(Root);
        Assert.Equal(first, Rev("refs/tags/leicht"));
    }

    [Fact]
    public async Task Resets_go_back_in_their_own_mode()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        var second = _repo.Commit("Zweiter", ("a.txt", "2\n"));

        await GitService.ResetAsync(Root, first, ResetMode.Hard);
        Assert.Equal("1\n", _repo.Read("a.txt"));
        await UndoService.UndoAsync(Root);
        Assert.Equal(second, _repo.Head());
        Assert.Equal("2\n", _repo.Read("a.txt"));
        Assert.True(_repo.Status().IsClean);
        await UndoService.RedoAsync(Root);
        Assert.Equal(first, _repo.Head());
        await UndoService.UndoAsync(Root);

        await GitService.ResetAsync(Root, first, ResetMode.Mixed); // a.txt "2" stays as an unstaged change
        await UndoService.UndoAsync(Root);
        Assert.Equal(second, _repo.Head());
        Assert.True(_repo.Status().IsClean);
    }

    [Fact]
    public async Task Merge_rebase_cherry_pick_and_revert_are_taken_back()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.CreateBranchAsync(Root, "zweig", "", checkout: true);
        var branchCommit = _repo.Commit("Zweig", ("b.txt", "b\n"));
        await GitService.CheckoutAsync(Root, "main");
        var mainCommit = _repo.Commit("Haupt", ("c.txt", "c\n"));

        var merge = await GitService.MergeAsync(Root, new MergeRequest("zweig"));
        Assert.True(merge.Success);
        await UndoService.UndoAsync(Root);
        Assert.Equal(mainCommit, _repo.Head());
        Assert.False(_repo.Exists("b.txt"));
        await UndoService.RedoAsync(Root);
        Assert.Equal(merge.NewHeadSha, _repo.Head());
        await UndoService.UndoAsync(Root);

        await GitService.CheckoutAsync(Root, "zweig");
        var rebase = await GitService.RebaseAsync(Root, "main");
        Assert.True(rebase.Success);
        Assert.NotEqual(branchCommit, _repo.Head());
        await UndoService.UndoAsync(Root);
        Assert.Equal(branchCommit, _repo.Head());
        await GitService.CheckoutAsync(Root, "main");

        var pick = await GitService.CherryPickAsync(Root, branchCommit);
        Assert.True(pick.Success);
        await UndoService.UndoAsync(Root);
        Assert.Equal(mainCommit, _repo.Head());

        var revert = await GitService.RevertAsync(Root, mainCommit);
        Assert.True(revert.Success);
        Assert.False(_repo.Exists("c.txt"));
        await UndoService.UndoAsync(Root);
        Assert.Equal(mainCommit, _repo.Head());
        Assert.True(_repo.Exists("c.txt"));
        _ = first;
    }

    [Fact]
    public async Task A_stash_is_popped_and_stashed_again()
    {
        _repo.Commit("Erster", ("a.txt", "1\n"));
        _repo.Write("a.txt", "geändert\n");
        _repo.Write("neu.txt", "neu\n");
        await GitService.StageAsync(Root, ["a.txt"]);
        await GitService.StashAsync(Root, "Zwischenstand", includeUntracked: true);
        Assert.True(_repo.Status().IsClean);

        await UndoService.UndoAsync(Root);
        Assert.Empty(await GitService.StashesAsync(Root));
        Assert.Equal("geändert\n", _repo.Read("a.txt"));
        Assert.True(_repo.Exists("neu.txt"));
        Assert.Equal(["a.txt"], _repo.Status().Staged.Select(change => change.Path)); // the index came back too

        await UndoService.RedoAsync(Root);
        var stash = Assert.Single(await GitService.StashesAsync(Root));
        Assert.Contains("Zwischenstand", stash.Message);
        Assert.False(_repo.Exists("neu.txt"));
        await UndoService.UndoAsync(Root); // the new stash sha was remembered
        Assert.True(_repo.Exists("neu.txt"));
    }

    [Fact]
    public async Task Nothing_moves_when_head_moved_or_local_changes_would_be_lost()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        _repo.Commit("Zweiter", ("a.txt", "2\n"));
        _repo.Write("b.txt", "b\n");
        _repo.Git("add", "b.txt");
        _repo.Git("commit", "-q", "-m", "Am Terminal"); // not through GitService: nothing recorded

        var reason = await UndoService.WhyNotUndoAsync(Root);
        Assert.Contains("HEAD hat sich seitdem bewegt", reason);
        Assert.Equal(reason, UndoService.WhyNotUndo(Root));
        Assert.Equal(reason, (await Assert.ThrowsAsync<BusinessException>(() => UndoService.UndoAsync(Root))).Message);

        // a reset whose undo would overwrite a local change
        var top = _repo.Head();
        await GitService.ResetAsync(Root, first, ResetMode.Keep);
        _repo.Write("a.txt", "lokal\n");
        Assert.Contains("„a.txt“", await UndoService.WhyNotUndoAsync(Root));
        await Assert.ThrowsAsync<BusinessException>(() => UndoService.UndoAsync(Root));
        Assert.Equal("lokal\n", _repo.Read("a.txt"));
        File.WriteAllText(Path.Combine(Root, "a.txt"), "1\n");
        await UndoService.UndoAsync(Root);
        Assert.Equal(top, _repo.Head());
    }

    [Fact]
    public async Task Undo_records_nothing_a_new_action_clears_redo_and_twenty_are_kept()
    {
        var changes = new List<string>();
        void OnChanged(object? sender, string root) => changes.Add(root);
        UndoService.Changed += OnChanged;
        try
        {
            for (var index = 0; index < 22; index++)
            {
                _repo.Commit($"Commit {index}", ("a.txt", $"{index}\n"));
            }

            Assert.True(changes.Count >= 22);
            for (var index = 0; index < 20; index++)
            {
                await UndoService.UndoAsync(Root);
            }

            Assert.Null(UndoService.NextUndo(Root)); // the first two fell out
            Assert.Equal("Commit „Commit 2“", UndoService.NextRedo(Root)?.Description);
            Assert.Equal("Es gibt nichts rückgängig zu machen.", await UndoService.WhyNotUndoAsync(Root));
            await UndoService.RedoAsync(Root);
            Assert.Equal("Commit „Commit 2“", UndoService.NextUndo(Root)?.Description);

            await GitService.CreateCommitAsync(Root, new CommitRequest("Etwas Neues")); // the 19 redos are gone
            Assert.Null(UndoService.NextRedo(Root));
            Assert.Equal("Es gibt nichts wiederherzustellen.", await UndoService.WhyNotRedoAsync(Root));
            Assert.Equal("Commit „Etwas Neues“", UndoService.NextUndo(Root)?.Description);
        }
        finally
        {
            UndoService.Changed -= OnChanged;
        }
    }

    [Fact]
    public async Task A_protected_branch_keeps_its_pushed_commits()
    {
        _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.PushAsync(Root, new PushRequest("origin", "main", SetUpstream: true), null);
        _repo.Commit("Zweiter", ("a.txt", "2\n"));
        await GitService.PushAsync(Root, new PushRequest("origin", "main"), null);
        AccessPolicy.UsePolicyReaderForTests(_ => false, name => name == "ProtectedBranches" ? ["main"] : []);

        Assert.Contains("geschützt", await UndoService.WhyNotUndoAsync(Root));
        await Assert.ThrowsAsync<BusinessException>(() => UndoService.UndoAsync(Root));

        _repo.Commit("Dritter", ("a.txt", "3\n")); // not pushed: undo is fine
        await UndoService.UndoAsync(Root);
        Assert.Equal("Zweiter", (await GitService.CommitDetailsAsync(Root, "HEAD")).Commit.Subject);
    }
}
