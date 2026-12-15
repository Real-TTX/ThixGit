using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The writing side of the git engine against real git: staging files and single lines/hunks (also CRLF and new files), discarding, commits
/// and amend, branches (validation, checkout of local/remote/tag, delete, rename, upstream), merge/rebase/cherry-pick/revert with conflicts
/// as results, continue/abort/skip, reset, tags, solving conflicts, protected branches.
/// </summary>
public sealed class GitEngineWriteTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    private Task<FileDiff> WorkingDiff(string path) => GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.WorkingTree, path));

    private Task<FileDiff> IndexDiff(string path) => GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.Index, path));

    private string Staged(string path) => _repo.Git("show", ":" + path);

    [Fact]
    public async Task Stage_unstage_all_and_discard_including_a_new_repository()
    {
        _repo.Write("a.txt", "a\n");
        _repo.Write("b.txt", "b\n");
        await GitService.StageAsync(_repo.Root, ["a.txt"]); // no commit yet
        Assert.Equal(["a.txt"], _repo.Status().Staged.Select(change => change.Path));
        await GitService.UnstageAsync(_repo.Root, ["a.txt"]);
        Assert.Empty(_repo.Status().Staged);
        await GitService.StageAllAsync(_repo.Root);
        Assert.Equal(2, _repo.Status().Staged.Count);
        await GitService.UnstageAllAsync(_repo.Root);
        Assert.Empty(_repo.Status().Staged);
        await GitService.StageAllAsync(_repo.Root);
        await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Erster"));

        _repo.Write("a.txt", "geändert\n");
        _repo.Write("datei [1].txt", "neu\n");
        File.Delete(Path.Combine(_repo.Root, "b.txt"));
        await GitService.StageAsync(_repo.Root, ["b.txt", "datei [1].txt"]); // a deletion and a name with glob characters
        Assert.Equal([("b.txt", FileChangeKind.Deleted), ("datei [1].txt", FileChangeKind.Added)], _repo.Status().Staged.OrderBy(change => change.Path).Select(change => (change.Path, change.Kind)));
        await GitService.UnstageAsync(_repo.Root, ["b.txt", "datei [1].txt"]);

        await GitService.DiscardAsync(_repo.Root, ["a.txt", "b.txt", "datei [1].txt"]);
        Assert.True(_repo.Status().IsClean);
        Assert.Equal("a\n", _repo.Read("a.txt"));
        Assert.False(_repo.Exists("datei [1].txt"));
        Assert.Equal("paths", (await Assert.ThrowsAsync<BusinessException>(() => GitService.StageAsync(_repo.Root, []))).Field);
    }

    [Fact]
    public async Task One_line_from_the_middle_of_a_hunk_is_staged_alone()
    {
        _repo.Commit("Erster", ("a.txt", Lines("1", "2", "3", "4", "5")));
        _repo.Write("a.txt", Lines("1", "zwei", "3", "vier", "5"));
        var diff = await WorkingDiff("a.txt");
        var hunk = Assert.Single(diff.Hunks);
        var addedVier = hunk.Lines.ToList().FindIndex(line => line is { Kind: DiffLineKind.Added, Text: "vier" });
        var removedFour = hunk.Lines.ToList().FindIndex(line => line is { Kind: DiffLineKind.Removed, Text: "4" });

        await GitService.StagePatchAsync(_repo.Root, diff, new PatchSelection([], [(0, removedFour), (0, addedVier)]));

        Assert.Equal(Lines("1", "2", "3", "vier", "5"), Staged("a.txt"));
        Assert.Equal(Lines("1", "zwei", "3", "vier", "5"), _repo.Read("a.txt"));

        // only the removal of a line: the new line stays out
        _repo.Commit("Zweiter", ("b.txt", Lines("x", "y")));
        _repo.Write("b.txt", Lines("X"));
        var replace = await WorkingDiff("b.txt");
        await GitService.StagePatchAsync(_repo.Root, replace, new PatchSelection([], [(0, 1)])); // "-y"
        Assert.Equal(Lines("x"), Staged("b.txt"));
    }

    [Fact]
    public async Task Several_hunks_unstage_a_line_and_discard_a_hunk()
    {
        var lines = Enumerable.Range(1, 30).Select(number => number.ToString()).ToArray();
        _repo.Commit("Erster", ("a.txt", Lines(lines)));
        var changed = (string[])lines.Clone();
        changed[1] = "ZWEI";
        changed[14] = "FÜNFZEHN";
        changed[27] = "ACHTUNDZWANZIG";
        _repo.Write("a.txt", Lines(changed));
        var diff = await WorkingDiff("a.txt");
        Assert.Equal(3, diff.Hunks.Count);

        await GitService.StagePatchAsync(_repo.Root, diff, new PatchSelection([0, 2], []));
        var staged = Staged("a.txt");
        Assert.Contains("ZWEI\n", staged);
        Assert.Contains("ACHTUNDZWANZIG\n", staged);
        Assert.DoesNotContain("FÜNFZEHN", staged);

        var index = await IndexDiff("a.txt");
        Assert.Equal(2, index.Hunks.Count);
        var added = index.Hunks[1].Lines.ToList().FindIndex(line => line.Kind == DiffLineKind.Added);
        var removed = index.Hunks[1].Lines.ToList().FindIndex(line => line.Kind == DiffLineKind.Removed);
        await GitService.UnstagePatchAsync(_repo.Root, index, new PatchSelection([], [(1, added), (1, removed)]));
        Assert.DoesNotContain("ACHTUNDZWANZIG", Staged("a.txt"));
        Assert.Contains("ZWEI\n", Staged("a.txt"));

        var working = await WorkingDiff("a.txt"); // index → work tree: FÜNFZEHN and ACHTUNDZWANZIG
        Assert.Equal(2, working.Hunks.Count);
        await GitService.DiscardPatchAsync(_repo.Root, working, new PatchSelection([0], []));
        var file = _repo.Read("a.txt");
        Assert.DoesNotContain("FÜNFZEHN", file);
        Assert.Contains("ACHTUNDZWANZIG", file);
        Assert.Contains("ZWEI", file);
    }

    [Fact]
    public async Task Crlf_files_keep_their_line_endings_when_lines_are_staged()
    {
        _repo.Commit("Erster", ("win.txt", "eins\r\nzwei\r\ndrei\r\n"));
        _repo.Write("win.txt", "eins\r\nZWEI\r\ndrei\r\nvier\r\n");
        var diff = await WorkingDiff("win.txt");
        Assert.All(diff.Hunks.Single().Lines, line => Assert.True(line.HasCarriageReturn));
        Assert.DoesNotContain(diff.Hunks.Single().Lines, line => line.Text.Contains('\r'));
        var vier = diff.Hunks.Single().Lines.ToList().FindIndex(line => line.Text == "vier");

        await GitService.StagePatchAsync(_repo.Root, diff, new PatchSelection([], [(0, vier)]));

        Assert.Equal("eins\r\nzwei\r\ndrei\r\nvier\r\n", Staged("win.txt"));
    }

    [Fact]
    public async Task Lines_of_a_new_file_are_staged_partly_or_whole_and_unstaged_again()
    {
        _repo.Commit("Erster", ("a.txt", "a\n"));
        _repo.Write("neu.txt", Lines("eins", "zwei", "drei"));
        var diff = await WorkingDiff("neu.txt");
        Assert.Equal(FileChangeKind.Untracked, diff.Kind);

        await GitService.StagePatchAsync(_repo.Root, diff, new PatchSelection([], [(0, 0), (0, 2)]));
        Assert.Equal(Lines("eins", "drei"), Staged("neu.txt"));
        Assert.Equal([("neu.txt", FileChangeKind.Added)], _repo.Status().Staged.Select(change => (change.Path, change.Kind)));

        var index = await IndexDiff("neu.txt");
        await GitService.UnstagePatchAsync(_repo.Root, index, new PatchSelection([], [(0, 0)]));
        Assert.Equal(Lines("drei"), Staged("neu.txt"));
        index = await IndexDiff("neu.txt");
        await GitService.UnstagePatchAsync(_repo.Root, index, new PatchSelection([0], []));
        Assert.Empty(_repo.Status().Staged);

        _repo.Write("ganz.txt", Lines("x", "y"));
        await GitService.StagePatchAsync(_repo.Root, await WorkingDiff("ganz.txt"), new PatchSelection([0], []));
        Assert.Equal(Lines("x", "y"), Staged("ganz.txt"));

        _repo.Write("verwerfen.txt", Lines("a", "b"));
        await GitService.DiscardPatchAsync(_repo.Root, await WorkingDiff("verwerfen.txt"), new PatchSelection([], [(0, 1)]));
        Assert.Equal(Lines("a"), _repo.Read("verwerfen.txt"));
    }

    [Fact]
    public async Task A_selection_that_no_longer_fits_is_a_business_error()
    {
        _repo.Commit("Erster", ("a.txt", Lines("1", "2")));
        _repo.Write("a.txt", Lines("1", "ZWEI"));
        var diff = await WorkingDiff("a.txt");
        _repo.Write("a.txt", Lines("ganz", "anders"));
        await GitService.StageAsync(_repo.Root, ["a.txt"]);
        await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Anders"));

        var refused = await Assert.ThrowsAsync<BusinessException>(() => GitService.StagePatchAsync(_repo.Root, diff, new PatchSelection([0], [])));
        Assert.Equal("selection", refused.Field);
    }

    [Fact]
    public async Task Commits_need_a_message_and_staged_changes_amend_and_the_last_message()
    {
        Assert.Equal("", await GitService.LastCommitMessageAsync(_repo.Root));
        _repo.Write("a.txt", "a\n");
        await GitService.StageAllAsync(_repo.Root);
        var empty = await Assert.ThrowsAsync<BusinessException>(() => GitService.CreateCommitAsync(_repo.Root, new CommitRequest("  \n")));
        Assert.Equal(("Bitte gib eine Commit-Nachricht ein.", "message"), (empty.Message, empty.Field));

        var events = new List<RepositoryChangeKind>();
        void OnChanged(object? sender, (string Root, RepositoryChangeKind Kind) change) => events.Add(change.Kind);
        GitService.RepositoryChanged += OnChanged;
        try
        {
            var first = await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Erster Commit\n\nMit Text # und Raute\nund Ümlauten"));
            Assert.Equal(_repo.Head(), first);
            Assert.Contains(RepositoryChangeKind.All, events);
        }
        finally
        {
            GitService.RepositoryChanged -= OnChanged;
        }

        Assert.Equal("Erster Commit\n\nMit Text # und Raute\nund Ümlauten", await GitService.LastCommitMessageAsync(_repo.Root));
        Assert.Equal("message", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Nichts")))).Field);

        _repo.Tick();
        var amended = await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Erster Commit, besser", Amend: true));
        Assert.Single(await GitService.LogAsync(_repo.Root, new LogQuery()));
        Assert.Equal("Erster Commit, besser", (await GitService.CommitDetailsAsync(_repo.Root, amended)).Commit.Subject);

        var signed = await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Leer", AllowEmpty: true, SignOff: true));
        Assert.Contains("Signed-off-by: Anna Berger <anna@example.com>", (await GitService.CommitDetailsAsync(_repo.Root, signed)).Commit.Body);
    }

    [Fact]
    public async Task Branch_names_are_checked_and_branches_created_renamed_and_deleted()
    {
        var first = _repo.Commit("Erster", ("a.txt", "a\n"));
        foreach (var invalid in new[] { "", "mit leerzeichen", "a..b", "-x", "ende/", "x.lock", "HEAD", "a~1", "@{-1}" })
        {
            var refused = await Assert.ThrowsAsync<BusinessException>(() => GitService.CreateBranchAsync(_repo.Root, invalid, "HEAD", false));
            Assert.Equal("name", refused.Field);
        }

        Assert.True(await GitService.IsValidBranchNameAsync(_repo.Root, "feature/äöü-1"));
        await GitService.CreateBranchAsync(_repo.Root, "feature/äöü-1", first, checkout: true);
        Assert.Equal("feature/äöü-1", _repo.Status().Branch);
        Assert.Contains("gibt es schon", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CreateBranchAsync(_repo.Root, "main", "HEAD", false))).Message);
        Assert.Equal("startPoint", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CreateBranchAsync(_repo.Root, "x", "gibtsnicht", false))).Field);

        await GitService.RenameBranchAsync(_repo.Root, "feature/äöü-1", "feature/neu");
        Assert.Equal("feature/neu", _repo.Status().Branch);
        Assert.Equal("name", (await Assert.ThrowsAsync<BusinessException>(() => GitService.DeleteBranchAsync(_repo.Root, "feature/neu", false))).Field); // current
        _repo.Commit("Nur auf feature", ("f.txt", "f\n"));
        await GitService.CheckoutAsync(_repo.Root, "main");
        Assert.Contains("nicht vollständig", (await Assert.ThrowsAsync<BusinessException>(() => GitService.DeleteBranchAsync(_repo.Root, "feature/neu", false))).Message);
        await GitService.DeleteBranchAsync(_repo.Root, "feature/neu", force: true);
        Assert.DoesNotContain(await GitService.RefsAsync(_repo.Root), entry => entry.Name == "feature/neu");
        Assert.Equal("name", (await Assert.ThrowsAsync<BusinessException>(() => GitService.DeleteBranchAsync(_repo.Root, "feature/neu", false))).Field);
    }

    [Fact]
    public async Task Protected_branches_cannot_be_deleted_renamed_or_reset_behind_their_upstream()
    {
        AccessPolicy.UsePolicyReaderForTests(_ => false, name => name == "ProtectedBranches" ? ["main", "release/*"] : []);
        _repo.AddOrigin();
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        _repo.Commit("Zweiter", ("a.txt", "2\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", SetUpstream: true), null);
        await GitService.CreateBranchAsync(_repo.Root, "release/1.0", "HEAD", false);

        Assert.Contains("geschützt", (await Assert.ThrowsAsync<BusinessException>(() => GitService.DeleteBranchAsync(_repo.Root, "release/1.0", true))).Message);
        Assert.Contains("geschützt", (await Assert.ThrowsAsync<BusinessException>(() => GitService.RenameBranchAsync(_repo.Root, "main", "haupt"))).Message);
        Assert.Contains("geschützt", (await Assert.ThrowsAsync<BusinessException>(() => GitService.ResetAsync(_repo.Root, first, ResetMode.Hard))).Message);
        Assert.Contains("geschützt", (await Assert.ThrowsAsync<BusinessException>(() => GitService.DeleteRemoteBranchAsync(_repo.Root, "origin", "main"))).Message);

        var local = _repo.Commit("Noch nicht gepusht", ("a.txt", "3\n"));
        await GitService.ResetAsync(_repo.Root, "HEAD~1", ResetMode.Hard); // the upstream stays: allowed
        Assert.NotEqual(local, _repo.Head());
    }

    [Fact]
    public async Task Checkout_of_a_branch_a_remote_branch_a_tag_and_refused_local_changes()
    {
        _repo.AddOrigin();
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.CreateBranchAsync(_repo.Root, "entwurf", "HEAD", false);
        await GitService.CheckoutAsync(_repo.Root, "entwurf");
        _repo.Commit("Entwurf", ("a.txt", "entwurf\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "entwurf"), null);
        await GitService.CheckoutAsync(_repo.Root, "main");
        await GitService.DeleteBranchAsync(_repo.Root, "entwurf", force: true);

        await GitService.CheckoutAsync(_repo.Root, "origin/entwurf");
        Assert.Equal(("entwurf", "origin/entwurf"), (_repo.Status().Branch, _repo.Status().Upstream));
        await GitService.CheckoutAsync(_repo.Root, "main");
        await GitService.CheckoutAsync(_repo.Root, "origin/entwurf"); // the tracking branch exists now
        Assert.Equal("entwurf", _repo.Status().Branch);

        await GitService.CreateTagAsync(_repo.Root, "v1", first, null);
        await GitService.CheckoutAsync(_repo.Root, "v1");
        Assert.Equal(((string?)null, first), (_repo.Status().Branch, _repo.Head()));
        await GitService.CheckoutAsync(_repo.Root, first[..8]);
        Assert.Null(_repo.Status().Branch);

        await GitService.CheckoutAsync(_repo.Root, "entwurf");
        _repo.Write("a.txt", "lokal geändert\n");
        var refused = await Assert.ThrowsAsync<BusinessException>(() => GitService.CheckoutAsync(_repo.Root, "main"));
        Assert.Equal("target", refused.Field);
        Assert.Contains("überschrieben", refused.Message);
        Assert.Equal("target", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CheckoutAsync(_repo.Root, "gibt-es-nicht"))).Field);
    }

    [Fact]
    public async Task Upstream_is_set_and_removed()
    {
        _repo.AddOrigin();
        _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main"), null);
        await GitService.SetUpstreamAsync(_repo.Root, "main", "origin/main");
        Assert.Equal("origin/main", _repo.Status().Upstream);
        await GitService.SetUpstreamAsync(_repo.Root, "main", null);
        Assert.Null(_repo.Status().Upstream);
        Assert.Equal("upstream", (await Assert.ThrowsAsync<BusinessException>(() => GitService.SetUpstreamAsync(_repo.Root, "main", "origin/fehlt"))).Field);
    }

    private (string Base, string Feature, string Main) Diverged(bool conflicting)
    {
        var start = _repo.Commit("Basis", ("a.txt", "basis\n"), ("b.txt", "b\n"));
        _repo.Git("switch", "-c", "feature");
        var feature = _repo.Commit("Feature", conflicting ? ("a.txt", "feature\n") : ("f.txt", "f\n"));
        _repo.Git("switch", "main");
        var main = _repo.Commit("Main", ("a.txt", "main\n"));
        return (start, feature, main);
    }

    [Fact]
    public async Task Merge_fast_forward_no_ff_squash_and_a_conflict_that_is_continued()
    {
        _repo.Commit("Basis", ("a.txt", "a\n"));
        _repo.Git("switch", "-c", "schnell");
        var fast = _repo.Commit("Schnell", ("s.txt", "s\n"));
        _repo.Git("switch", "main");
        var forward = await GitService.MergeAsync(_repo.Root, new MergeRequest("schnell"));
        Assert.Equal((true, false, fast), (forward.Success, forward.HasConflicts, forward.NewHeadSha));

        _repo.Git("switch", "-c", "zweig");
        _repo.Commit("Zweig", ("z.txt", "z\n"));
        _repo.Git("switch", "main");
        var noFastForward = await GitService.MergeAsync(_repo.Root, new MergeRequest("zweig", FastForwardMode.Never, Message: "Zweig zusammenführen"));
        var merge = (await GitService.CommitDetailsAsync(_repo.Root, noFastForward.NewHeadSha!)).Commit;
        Assert.Equal((true, 2, "Zweig zusammenführen"), (merge.IsMerge, merge.Parents.Count, merge.Subject));

        _repo.Git("switch", "-c", "quetsch");
        _repo.Commit("Q1", ("q.txt", "1\n"));
        _repo.Commit("Q2", ("q.txt", "2\n"));
        _repo.Git("switch", "main");
        var head = _repo.Head();
        var squash = await GitService.MergeAsync(_repo.Root, new MergeRequest("quetsch", Squash: true));
        Assert.Equal((true, head), (squash.Success, squash.NewHeadSha));
        Assert.Equal([("q.txt", FileChangeKind.Added)], _repo.Status().Staged.Select(change => (change.Path, change.Kind)));
        await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Gequetscht"));

        _repo.Git("switch", "-c", "konflikt");
        _repo.Commit("K", ("a.txt", "konflikt\n"));
        _repo.Git("switch", "main");
        _repo.Commit("M", ("a.txt", "main\n"));
        var conflict = await GitService.MergeAsync(_repo.Root, new MergeRequest("konflikt"));
        Assert.Equal((false, true), (conflict.Success, conflict.HasConflicts));
        Assert.Contains("|||||||", _repo.Read("a.txt")); // diff3: the base is there
        await Assert.ThrowsAsync<BusinessException>(() => GitService.ContinueAsync(_repo.Root));
        await Assert.ThrowsAsync<BusinessException>(() => GitService.MergeAsync(_repo.Root, new MergeRequest("zweig")));
        _repo.Write("a.txt", "gelöst\n");
        await GitService.MarkResolvedAsync(_repo.Root, "a.txt");
        var continued = await GitService.ContinueAsync(_repo.Root);
        Assert.True(continued.Success);
        Assert.Equal(RepositoryOperation.None, _repo.Status().Operation);
        Assert.Equal("Merge branch 'konflikt'", (await GitService.CommitDetailsAsync(_repo.Root, "HEAD")).Commit.Subject);

        Assert.Equal("source", (await Assert.ThrowsAsync<BusinessException>(() => GitService.MergeAsync(_repo.Root, new MergeRequest("gibts-nicht")))).Field);
        await Assert.ThrowsAsync<BusinessException>(() => GitService.AbortAsync(_repo.Root));
    }

    [Fact]
    public async Task Rebase_onto_a_branch_with_a_conflict_skip_and_continue()
    {
        var (_, feature, main) = Diverged(conflicting: false);
        _repo.Git("switch", "feature");
        var rebased = await GitService.RebaseAsync(_repo.Root, "main");
        Assert.True(rebased.Success);
        var log = await GitService.LogAsync(_repo.Root, new LogQuery { AllRefs = false, Count = 2 });
        Assert.Equal(("Feature", main), (log[0].Subject, log[1].Sha));
        Assert.NotEqual(feature, log[0].Sha);

        _repo.Commit("Feature 2", ("a.txt", "feature zwei\n"));
        _repo.Commit("Feature 3", ("g.txt", "g\n"));
        _repo.Git("switch", "main");
        _repo.Commit("Main 2", ("a.txt", "main zwei\n"));
        _repo.Git("switch", "feature");
        var conflict = await GitService.RebaseAsync(_repo.Root, "main");
        Assert.True(conflict.HasConflicts);
        var skipped = await GitService.SkipAsync(_repo.Root);
        Assert.True(skipped.Success);
        Assert.Equal("main zwei\n", _repo.Read("a.txt"));
        Assert.True(_repo.Exists("g.txt"));

        _repo.Commit("Feature 4", ("a.txt", "feature vier\n"));
        _repo.Git("switch", "main");
        _repo.Commit("Main 3", ("a.txt", "main drei\n"));
        _repo.Git("switch", "feature");
        Assert.True((await GitService.RebaseAsync(_repo.Root, "main")).HasConflicts);
        await GitService.ResolveWithAsync(_repo.Root, "a.txt", ConflictSide.Theirs); // while rebasing: theirs = the commit being applied
        var continued = await GitService.ContinueAsync(_repo.Root);
        Assert.True(continued.Success);
        Assert.Equal("feature vier\n", _repo.Read("a.txt"));
        Assert.Equal(RepositoryOperation.None, _repo.Status().Operation);
        Assert.Equal("onto", (await Assert.ThrowsAsync<BusinessException>(() => GitService.RebaseAsync(_repo.Root, ""))).Field);
    }

    [Fact]
    public async Task Cherry_pick_and_revert_with_and_without_conflicts()
    {
        var (_, feature, _) = Diverged(conflicting: false);
        var picked = await GitService.CherryPickAsync(_repo.Root, feature);
        Assert.True(picked.Success);
        Assert.True(_repo.Exists("f.txt"));
        Assert.Equal("Feature", (await GitService.CommitDetailsAsync(_repo.Root, "HEAD")).Commit.Subject);

        var reverted = await GitService.RevertAsync(_repo.Root, "HEAD");
        Assert.True(reverted.Success);
        Assert.False(_repo.Exists("f.txt"));
        Assert.StartsWith("Revert \"Feature\"", (await GitService.CommitDetailsAsync(_repo.Root, "HEAD")).Commit.Subject);

        _repo.Git("switch", "feature");
        var other = _repo.Commit("Feature a", ("a.txt", "anders\n"));
        _repo.Git("switch", "main");
        var conflict = await GitService.CherryPickAsync(_repo.Root, other);
        Assert.Equal((false, true), (conflict.Success, conflict.HasConflicts));
        await GitService.ResolveWithAsync(_repo.Root, "a.txt", ConflictSide.Ours);
        Assert.Equal("main\n", _repo.Read("a.txt"));
        var empty = await GitService.ContinueAsync(_repo.Root); // the pick is empty now: git stops, no exception
        Assert.False(empty.HasConflicts);
        if (_repo.Status().Operation == RepositoryOperation.CherryPick)
        {
            Assert.False(empty.Success);
            Assert.True((await GitService.SkipAsync(_repo.Root)).Success);
        }

        Assert.Equal(RepositoryOperation.None, _repo.Status().Operation);
        Assert.Equal("sha", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CherryPickAsync(_repo.Root, "0123456789"))).Field);
    }

    [Fact]
    public async Task Conflicts_with_deleted_files_are_solved_by_either_side()
    {
        _repo.Commit("Basis", ("a.txt", "basis\n"), ("b.txt", "b\n"));
        _repo.Git("switch", "-c", "weg");
        _repo.Git("rm", "-q", "a.txt");
        _repo.Commit("Gelöscht");
        _repo.Git("switch", "main");
        _repo.Commit("Geändert", ("a.txt", "geändert\n"));

        Assert.True((await GitService.MergeAsync(_repo.Root, new MergeRequest("weg"))).HasConflicts);
        Assert.Equal(ConflictKind.DeletedByThem, _repo.Status().Conflicted.Single().Conflict);
        await GitService.ResolveWithAsync(_repo.Root, "a.txt", ConflictSide.Theirs);
        Assert.False(_repo.Exists("a.txt"));
        Assert.Empty(_repo.Status().Conflicted);
        await GitService.AbortAsync(_repo.Root);

        Assert.True((await GitService.MergeAsync(_repo.Root, new MergeRequest("weg"))).HasConflicts);
        await GitService.ResolveWithAsync(_repo.Root, "a.txt", ConflictSide.Ours);
        Assert.Equal("geändert\n", _repo.Read("a.txt"));
        Assert.True((await GitService.ContinueAsync(_repo.Root)).Success);
        Assert.Equal("path", (await Assert.ThrowsAsync<BusinessException>(() => GitService.ResolveWithAsync(_repo.Root, "b.txt", ConflictSide.Ours))).Field);
    }

    [Fact]
    public async Task Reset_in_every_mode()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        _repo.Commit("Zweiter", ("a.txt", "2\n"));
        await GitService.ResetAsync(_repo.Root, first, ResetMode.Soft);
        Assert.Equal((first, FileChangeKind.Modified), (_repo.Head(), _repo.Status().Staged.Single().Kind));
        await GitService.ResetAsync(_repo.Root, first, ResetMode.Mixed);
        Assert.Equal(("a.txt", 0), (_repo.Status().Unstaged.Single().Path, _repo.Status().Staged.Count));
        await GitService.ResetAsync(_repo.Root, first, ResetMode.Hard);
        Assert.True(_repo.Status().IsClean);
        Assert.Equal("1\n", _repo.Read("a.txt"));

        var second = _repo.Commit("Wieder", ("b.txt", "b\n"));
        _repo.Write("b.txt", "lokal\n");
        Assert.Equal("mode", (await Assert.ThrowsAsync<BusinessException>(() => GitService.ResetAsync(_repo.Root, first, ResetMode.Keep))).Field);
        Assert.Equal(second, _repo.Head());
        Assert.Equal("sha", (await Assert.ThrowsAsync<BusinessException>(() => GitService.ResetAsync(_repo.Root, "nichts", ResetMode.Hard))).Field);
    }

    [Fact]
    public async Task Tags_are_created_annotated_or_light_validated_and_deleted()
    {
        var first = _repo.Commit("Erster", ("a.txt", "1\n"));
        await GitService.CreateTagAsync(_repo.Root, "v1.0", first, "Erste Version\n\nmit Notizen");
        await GitService.CreateTagAsync(_repo.Root, "leicht", "", null);
        var refs = await GitService.RefsAsync(_repo.Root);
        Assert.Equal("Erste Version\n\nmit Notizen", refs.Single(entry => entry.Name == "v1.0").TagMessage);
        Assert.Equal(first, refs.Single(entry => entry.Name == "leicht").TargetSha);

        foreach (var invalid in new[] { "", "mit leer", "a..b", "-v", "x:y" })
        {
            Assert.Equal("name", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CreateTagAsync(_repo.Root, invalid, first, null))).Field);
        }

        Assert.Contains("gibt es schon", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CreateTagAsync(_repo.Root, "v1.0", first, null))).Message);
        await GitService.DeleteTagAsync(_repo.Root, "v1.0");
        Assert.DoesNotContain(await GitService.RefsAsync(_repo.Root), entry => entry.Name == "v1.0");
        Assert.Equal("name", (await Assert.ThrowsAsync<BusinessException>(() => GitService.DeleteTagAsync(_repo.Root, "v1.0"))).Field);
    }
}
