using System.Text;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// Edge cases of the git engine found in review, each against real git: partial patches at a missing newline and of a staged rename,
/// unstaging and discarding staged renames and new files, a merge commit undone as a merge, stashes picked by sha and a stash that saved
/// nothing, undo of a mixed reset with partial staging, longer conflict markers, Latin-1 content under a UTF-8 name, a skipped reword,
/// force push only over integrated commits, folders that must be full paths, the network switches of git, the PATH of macOS, killed
/// writes that leave no lock file, a pull that cannot be cancelled once it merges, and the undo stacks under a concurrent record.
/// </summary>
public sealed class GitEngineEdgeCaseTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose()
    {
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        _repo.Dispose();
    }

    private Task<FileDiff> WorkingDiff(string path) => GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.WorkingTree, path));

    private string Staged(string path) => _repo.Git("show", ":" + path);

    private static (int Hunk, int Line) Find(FileDiff diff, DiffLineKind kind, string text)
    {
        for (var hunk = 0; hunk < diff.Hunks.Count; hunk++)
        {
            for (var line = 0; line < diff.Hunks[hunk].Lines.Count; line++)
            {
                if (diff.Hunks[hunk].Lines[line] is var candidate && candidate.Kind == kind && candidate.Text == text)
                {
                    return (hunk, line);
                }
            }
        }

        throw new InvalidOperationException($"{kind} {text} is not in the diff");
    }

    // ---- partial patches ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Staging_a_line_after_a_last_line_without_newline_keeps_the_lines_apart()
    {
        _repo.Commit("Ohne Zeilenende", ("x.txt", "a\nb"));
        _repo.Write("x.txt", "a\nb\nc\n");
        var diff = await WorkingDiff("x.txt");

        await GitService.StagePatchAsync(_repo.Root, diff, new PatchSelection([], [Find(diff, DiffLineKind.Added, "c")]));

        Assert.Equal("a\nb\nc\n", Staged("x.txt"));
        Assert.Equal("a\nb\nc\n", _repo.Read("x.txt"));
    }

    [Fact]
    public async Task Staging_both_new_lines_after_a_last_line_without_newline_gives_the_new_file()
    {
        _repo.Commit("Ohne Zeilenende", ("x.txt", "a\nb"));
        _repo.Write("x.txt", "a\nb\nc\n");
        var diff = await WorkingDiff("x.txt");

        await GitService.StagePatchAsync(_repo.Root, diff, new PatchSelection([], [Find(diff, DiffLineKind.Added, "b"), Find(diff, DiffLineKind.Added, "c")]));

        Assert.Equal("a\nb\nc\n", Staged("x.txt"));
    }

    [Fact]
    public async Task Discarding_the_removal_of_a_last_line_without_newline_does_not_glue_it_to_the_next_line()
    {
        _repo.Commit("Ohne Zeilenende", ("x.txt", "a\nb"));
        _repo.Write("x.txt", "a\nB\nc\n");
        var diff = await WorkingDiff("x.txt");

        await GitService.DiscardPatchAsync(_repo.Root, diff, new PatchSelection([], [Find(diff, DiffLineKind.Removed, "b")]));

        Assert.Equal("a\nb\nB\nc\n", _repo.Read("x.txt"));
    }

    [Fact]
    public async Task Discarding_an_added_line_after_a_last_line_without_newline_keeps_the_rest()
    {
        _repo.Commit("Ohne Zeilenende", ("x.txt", "a\nb"));
        _repo.Write("x.txt", "a\nb\nc\n");
        var diff = await WorkingDiff("x.txt");

        await GitService.DiscardPatchAsync(_repo.Root, diff, new PatchSelection([], [Find(diff, DiffLineKind.Added, "c")]));
        Assert.Equal("a\nb\n", _repo.Read("x.txt"));

        _repo.Write("x.txt", "a\nb\nc\n");
        diff = await WorkingDiff("x.txt");
        await GitService.DiscardPatchAsync(_repo.Root, diff, new PatchSelection([], [Find(diff, DiffLineKind.Removed, "b")])); // b's missing newline cannot come back before c
        Assert.Equal("a\nb\nc\n", _repo.Read("x.txt"));
    }

    [Fact]
    public async Task A_selection_of_a_diff_the_index_has_moved_past_is_refused()
    {
        _repo.Commit("Basis", ("x.txt", "a\nb\nc\n"));
        _repo.Write("x.txt", "a\nB\nc\n");
        var stale = await WorkingDiff("x.txt");
        _repo.Git("add", "x.txt"); // "Alle stagen" beside the open diff: the working tree is unchanged, the index is not

        // the stale reverse patch would still apply to the file and silently take back what was just staged
        var discard = await Assert.ThrowsAsync<BusinessException>(() =>
            GitService.DiscardPatchAsync(_repo.Root, stale, new PatchSelection([0], [])));
        Assert.Equal("selection", discard.Field);
        Assert.Equal("a\nB\nc\n", _repo.Read("x.txt"));
        await Assert.ThrowsAsync<BusinessException>(() => GitService.StagePatchAsync(_repo.Root, stale, new PatchSelection([0], [])));

        var staleIndex = await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.Index, "x.txt"));
        _repo.Git("reset", "-q", "--", "x.txt");
        await Assert.ThrowsAsync<BusinessException>(() => GitService.UnstagePatchAsync(_repo.Root, staleIndex, new PatchSelection([0], [])));

        // a fresh diff still works
        var fresh = await WorkingDiff("x.txt");
        await GitService.DiscardPatchAsync(_repo.Root, fresh, new PatchSelection([0], []));
        Assert.Equal("a\nb\nc\n", _repo.Read("x.txt"));
    }

    // ---- unstage / discard -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Unstaging_a_staged_rename_takes_the_old_path_out_too()
    {
        _repo.Commit("Alt", ("a.txt", "Inhalt\n"));
        _repo.Git("mv", "a.txt", "b.txt");
        var renamed = Assert.Single(_repo.Status().Staged);
        Assert.Equal((FileChangeKind.Renamed, "a.txt"), (renamed.Kind, renamed.OldPath));

        await GitService.UnstageAsync(_repo.Root, ["b.txt"]);

        var status = _repo.Status();
        Assert.Empty(status.Staged);
        Assert.Contains(status.Unstaged, change => change is { Path: "a.txt", Kind: FileChangeKind.Deleted });
        Assert.Contains(status.Unstaged, change => change is { Path: "b.txt", Kind: FileChangeKind.Untracked });
    }

    [Fact]
    public async Task Discarding_all_changes_includes_staged_changes_new_files_and_renames()
    {
        _repo.Commit("Basis", ("a.txt", "a\n"), ("d.txt", "d\n"));
        _repo.Write("a.txt", "A\n");
        _repo.Write("b.txt", "neu\n");
        await GitService.StageAllAsync(_repo.Root);
        _repo.Git("mv", "d.txt", "e.txt");
        _repo.Write("a.txt", "AA\n"); // staged and unstaged
        _repo.Write("c.txt", "untracked\n");
        var status = _repo.Status();
        var files = status.Unstaged.Concat(status.Staged).Select(change => change.Path).Distinct().ToList();
        Assert.Equal(["a.txt", "b.txt", "c.txt", "e.txt"], files.Order());

        await GitService.DiscardAsync(_repo.Root, files);

        Assert.True(_repo.Status().IsClean);
        Assert.Equal("a\n", _repo.Read("a.txt"));
        Assert.Equal("d\n", _repo.Read("d.txt"));
        Assert.False(_repo.Exists("b.txt") || _repo.Exists("c.txt") || _repo.Exists("e.txt"));
    }

    [Fact]
    public async Task Discarding_the_working_tree_alone_keeps_what_is_staged()
    {
        _repo.Commit("Basis", ("a.txt", "a\n"));
        _repo.Write("a.txt", "A\n");
        await GitService.StageAllAsync(_repo.Root);
        _repo.Write("a.txt", "AA\n");

        await GitService.DiscardWorkingTreeAsync(_repo.Root, ["a.txt"]);

        Assert.Equal(("A\n", "A\n"), (_repo.Read("a.txt"), Staged("a.txt")));
    }

    [Fact]
    public async Task Discarding_a_staged_file_before_the_first_commit_removes_it()
    {
        _repo.Write("a.txt", "a\n");
        await GitService.StageAllAsync(_repo.Root);

        await GitService.DiscardAsync(_repo.Root, ["a.txt"]);

        Assert.True(_repo.Status().IsClean);
        Assert.False(_repo.Exists("a.txt"));
    }

    // ---- commits, stashes, undo ------------------------------------------------------------------------------------

    [Fact]
    public async Task The_commit_that_finishes_a_merge_is_undone_as_a_merge()
    {
        var start = _repo.Commit("Basis", ("a.txt", "0\n"));
        _repo.Git("branch", "seite");
        var mine = _repo.Commit("Hier", ("a.txt", "hier\n"));
        await GitService.CheckoutAsync(_repo.Root, "seite");
        _repo.Commit("Dort", ("a.txt", "dort\n"));
        await GitService.CheckoutAsync(_repo.Root, "main");
        Assert.True((await GitService.MergeAsync(_repo.Root, new MergeRequest("seite"))).HasConflicts);
        _repo.Write("a.txt", "beides\n");
        await GitService.MarkResolvedAsync(_repo.Root, "a.txt");
        _repo.Tick();
        var merge = await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Merge seite"));
        Assert.Equal(UndoKind.Merge, UndoService.NextUndo(_repo.Root)?.Kind);

        await UndoService.UndoAsync(_repo.Root);

        Assert.Equal(mine, _repo.Head());
        Assert.True(_repo.Status().IsClean);
        Assert.Equal(RepositoryOperation.None, _repo.Status().Operation);
        await UndoService.RedoAsync(_repo.Root);
        Assert.Equal(merge, _repo.Head());
        Assert.Equal(2, _repo.Git("rev-list", "--parents", "-n", "1", "HEAD").Trim().Split(' ').Length - 1);
        Assert.NotEqual(start, mine);
    }

    [Fact]
    public async Task A_stash_picked_from_a_stale_list_is_refused()
    {
        _repo.Commit("Basis", ("a.txt", "0\n"));
        _repo.Write("a.txt", "eins\n");
        await GitService.StashAsync(_repo.Root, "Eins", false);
        _repo.Write("a.txt", "zwei\n");
        await GitService.StashAsync(_repo.Root, "Zwei", false);
        var shown = await GitService.StashesAsync(_repo.Root); // Zwei = 0, Eins = 1
        _repo.Write("a.txt", "drei\n");
        await GitService.StashAsync(_repo.Root, "Drei", false); // now Eins is stash@{2}, Zwei stash@{1}

        var stale = shown.Single(stash => stash.Message.EndsWith("Eins", StringComparison.Ordinal));
        Assert.Equal("index", (await Assert.ThrowsAsync<BusinessException>(() => GitService.StashDropAsync(_repo.Root, stale))).Field);
        Assert.Equal("index", (await Assert.ThrowsAsync<BusinessException>(() => GitService.StashApplyAsync(_repo.Root, stale, pop: true))).Field);
        Assert.Equal(3, (await GitService.StashesAsync(_repo.Root)).Count);

        var fresh = (await GitService.StashesAsync(_repo.Root)).Single(stash => stash.Message.EndsWith("Eins", StringComparison.Ordinal));
        await GitService.StashDropAsync(_repo.Root, fresh);
        Assert.Equal(["Drei", "Zwei"], (await GitService.StashesAsync(_repo.Root)).Select(stash => stash.Message[^4..]));
    }

    [Fact]
    public async Task A_stash_that_saved_nothing_is_no_undo_entry()
    {
        var bare = _repo.Bare("sub.git");
        var other = _repo.Init("sub-arbeit");
        _repo.Commit(other, "Sub", ("s.txt", "s\n"));
        _repo.GitIn(other, "push", TestRepo.FileUrl(bare), "main");
        _repo.Commit("Basis", ("a.txt", "0\n"));
        _repo.Git("submodule", "add", TestRepo.FileUrl(bare), "sub");
        _repo.Commit("Submodul");
        _repo.Write("a.txt", "alt\n");
        await GitService.StashAsync(_repo.Root, "Letzte Woche", false);
        var older = _repo.Git("rev-parse", "refs/stash").Trim();
        TestRepo.Write(Path.Combine(_repo.Root, "sub"), "s.txt", "schmutzig\n"); // only the submodule is dirty
        Assert.NotEmpty(_repo.Status().Unstaged);

        var refused = await Assert.ThrowsAsync<BusinessException>(() => GitService.StashAsync(_repo.Root, null, false));

        Assert.Contains("keine Änderungen", refused.Message);
        Assert.Equal(older, _repo.Git("rev-parse", "refs/stash").Trim());
        Assert.Equal("Stash „Letzte Woche“", UndoService.NextUndo(_repo.Root)?.Description);
    }

    [Fact]
    public async Task Undo_of_a_mixed_reset_does_not_drop_staging_that_exists_nowhere_else()
    {
        var first = _repo.Commit("Eins", ("a.txt", "1\n"));
        var second = _repo.Commit("Zwei", ("a.txt", "2\n"));
        await GitService.ResetAsync(_repo.Root, first, ResetMode.Mixed);
        _repo.Write("a.txt", "vorgemerkt\n");
        await GitService.StageAllAsync(_repo.Root);
        _repo.Write("a.txt", "weiter geändert\n");

        Assert.Contains("Vorgemerkte Änderungen in „a.txt“", await UndoService.WhyNotUndoAsync(_repo.Root));
        await Assert.ThrowsAsync<BusinessException>(() => UndoService.UndoAsync(_repo.Root));
        Assert.Equal(("vorgemerkt\n", first), (Staged("a.txt"), _repo.Head()));

        _repo.Write("a.txt", "vorgemerkt\n"); // the staged content is in the file again: nothing is lost
        await UndoService.UndoAsync(_repo.Root);
        Assert.Equal((second, "vorgemerkt\n"), (_repo.Head(), _repo.Read("a.txt")));
    }

    [Fact]
    public async Task An_action_recorded_while_an_undo_runs_keeps_redo_empty()
    {
        _repo.Commit("Basis", ("a.txt", "0\n"));
        await GitService.CreateTagAsync(_repo.Root, "v1", "HEAD", null);
        var original = GitCli.EnvironmentForTests!;
        var armed = 1;
        GitCli.EnvironmentForTests = () =>
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
            {
                // another flow (a write from the sidebar) records while the undo runs
                using (ExecutionContext.SuppressFlow())
                {
                    Task.Run(() => UndoService.Record(_repo.Root, new UndoAction(UndoKind.CreateBranch, "Branch „x“ anlegen", null, null))).Wait();
                }
            }

            return original();
        };

        await UndoService.UndoAsync(_repo.Root);

        Assert.Equal(0, armed);
        Assert.Null(UndoService.NextRedo(_repo.Root));
        Assert.Equal("Branch „x“ anlegen", UndoService.NextUndo(_repo.Root)?.Description);
        Assert.Equal("", _repo.Git("tag", "--list").Trim());
    }

    [Fact]
    public async Task A_reword_whose_pick_is_skipped_does_not_amend_the_commit_before()
    {
        var start = _repo.Commit("Basis", ("f.txt", "1\n"));
        var a = _repo.Commit("A", ("f.txt", "2\n"));
        var b = _repo.Commit("B", ("f.txt", "3\n"));
        var c = _repo.Commit("C", ("g.txt", "g\n"));
        var steps = new[]
        {
            new RebaseStep(RebaseAction.Drop, a, "A"),
            new RebaseStep(RebaseAction.Pick, c, "C"),
            new RebaseStep(RebaseAction.Reword, b, "B", "B mit neuer Nachricht"), // B needs A: it conflicts
        };

        Assert.True((await GitService.InteractiveRebaseAsync(_repo.Root, start, steps)).HasConflicts);
        var skipped = await GitService.SkipAsync(_repo.Root);

        Assert.True(skipped.Success);
        Assert.Equal(RepositoryOperation.None, _repo.Status().Operation);
        var history = await GitService.LogAsync(_repo.Root, new LogQuery { AllRefs = false, Count = 3 });
        Assert.Equal(["C", "Basis"], history.Select(commit => commit.Subject));
    }

    // ---- folders, network, PATH ------------------------------------------------------------------------------------

    [Fact]
    public async Task Clone_init_and_worktree_want_a_full_folder_and_know_the_home_folder()
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Basis", ("a.txt", "0\n"));
        Assert.Equal("targetFolder", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CloneAsync(TestRepo.FileUrl(bare), "Projekte/klon", null))).Field);
        Assert.Equal("folder", (await Assert.ThrowsAsync<BusinessException>(() => GitService.InitAsync("neu"))).Field);
        Assert.Equal("folder", (await Assert.ThrowsAsync<BusinessException>(() => GitService.AddWorktreeAsync(_repo.Root, "zweite", "zweig", createBranch: true))).Field);
        Assert.False(Directory.Exists(Path.Combine(System.Environment.CurrentDirectory, "Projekte")));

        var home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, "Projekte", "atlas"), GitService.FullFolderPath("~/Projekte/atlas", "folder"));
        Assert.Equal(GitParsers.NormalizePath(home), GitService.FullFolderPath("~", "folder"));
    }

    [Fact]
    public async Task Under_DisableNetwork_git_fetches_no_missing_objects_and_uses_no_transport()
    {
        var bare = _repo.AddOrigin();
        _repo.Git("-C", bare, "config", "uploadpack.allowFilter", "true");
        _repo.Commit("Basis", ("a.txt", "Inhalt\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", SetUpstream: true), null);
        var partial = Path.Combine(_repo.Base, "teilweise");
        _repo.Git("clone", "--filter=blob:none", "--no-checkout", TestRepo.FileUrl(bare), partial);

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableNetwork");
        var environment = GitCli.Environment(new GitRunOptions());
        Assert.Equal(("1", "1"), (environment["GIT_NO_LAZY_FETCH"], environment["GIT_LFS_SKIP_SMUDGE"]));
        Assert.Contains("protocol.allow=never", GitCli.FullArguments(["status"], new GitRunOptions()));
        var missing = await GitCli.RunAsync(partial, ["cat-file", "-p", "HEAD:a.txt"], new GitRunOptions { IsRead = true, Check = false });
        Assert.False(missing.Succeeded); // the blob is not here and is not fetched
        var https = await GitCli.RunAsync(_repo.Root, ["ls-remote", "https://example.invalid/x.git"], new GitRunOptions { Check = false });
        Assert.Contains("not allowed", https.Error); // refused by git before any connection

        AccessPolicy.UsePolicyReaderForTests(_ => false);
        Assert.DoesNotContain("protocol.allow=never", GitCli.FullArguments(["status"], new GitRunOptions()));
        Assert.Equal("Inhalt\n", (await GitCli.RunAsync(partial, ["cat-file", "-p", "HEAD:a.txt"], new GitRunOptions { IsRead = true })).Output);
    }

    [Fact]
    public void On_macOS_git_children_find_homebrew_and_the_folder_of_git()
    {
        Assert.Equal("/opt/homebrew/bin:/opt/homebrew/sbin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin",
            GitCli.MacChildPath("/opt/homebrew/bin/git", "/usr/bin:/bin:/usr/sbin:/sbin"));
        Assert.Equal("/Applications/Xcode.app/Contents/Developer/usr/bin:/opt/homebrew/bin:/opt/homebrew/sbin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin",
            GitCli.MacChildPath("/Applications/Xcode.app/Contents/Developer/usr/bin/git", null));
    }

    [Fact]
    public async Task A_fetch_reports_a_change_only_when_a_ref_moved()
    {
        _repo.Commit("Basis", ("a.txt", "eins\n"));
        var bare = _repo.AddOrigin();
        _repo.Git("push", "-q", "origin", "main");
        await GitService.FetchAsync(_repo.Root, null, prune: true, progress: null); // the first fetch sets origin/HEAD
        var events = new List<RepositoryChangeKind>();
        void OnChanged(object? sender, (string Root, RepositoryChangeKind Kind) change)
        {
            if (GitParsers.SamePath(change.Root, _repo.Root))
            {
                lock (events)
                {
                    events.Add(change.Kind);
                }
            }
        }

        GitService.RepositoryChanged += OnChanged;
        try
        {
            await GitService.FetchAsync(_repo.Root, null, prune: true, progress: null);
            Assert.Empty(events); // nothing new: the open views read nothing again (the auto fetch does this every few minutes)

            var other = Path.Combine(_repo.Base, "other");
            _repo.GitIn(_repo.Base, "clone", "-q", TestRepo.FileUrl(bare), other);
            _repo.Commit(other, "Von woanders", ("b.txt", "zwei\n"));
            _repo.GitIn(other, "push", "-q", "origin", "main");
            await GitService.FetchAsync(_repo.Root, null, prune: true, progress: null);
            Assert.Equal([RepositoryChangeKind.Refs], events);

            events.Clear();
            _repo.Git("remote", "set-url", "origin", TestRepo.FileUrl(Path.Combine(_repo.Base, "weg.git")));
            await Assert.ThrowsAsync<GitException>(() => GitService.FetchAsync(_repo.Root, null, prune: true, progress: null));
            Assert.Empty(events); // a failed fetch moved nothing
        }
        finally
        {
            GitService.RepositoryChanged -= OnChanged;
        }
    }

    // ---- cancelling ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_cancelled_write_leaves_no_index_lock_behind()
    {
        _repo.Commit("Basis", ("a.txt", "0\n"));
        _repo.Write("a.txt", "1\n");
        await GitService.StageAllAsync(_repo.Root);
        var indexLock = Path.Combine(_repo.Root, ".git", "index.lock");
        using var cancel = new CancellationTokenSource();

        // git commit -a holds index.lock (its temporary index) while the editor runs
        var commit = GitCli.RunAsync(_repo.Root, ["commit", "-a"], new GitRunOptions { Environment = new Dictionary<string, string> { ["GIT_EDITOR"] = "sleep 20; :" } }, cancel.Token);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!File.Exists(indexLock) && DateTime.UtcNow < deadline && !commit.IsCompleted)
        {
            await Task.Delay(50);
        }

        Assert.True(File.Exists(indexLock));
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commit);

        Assert.False(File.Exists(indexLock));
        _repo.Write("a.txt", "2\n");
        await GitService.StageAllAsync(_repo.Root); // the next write works
        Assert.Equal("2\n", Staged("a.txt"));
    }

    [Fact]
    public async Task A_pull_cannot_be_cancelled_once_it_merges()
    {
        var bare = _repo.AddOrigin();
        _repo.Commit("Basis", ("a.txt", "0\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", SetUpstream: true), null);
        var clone = await GitService.CloneAsync(TestRepo.FileUrl(bare), Path.Combine(_repo.Base, "klon"), null);
        _repo.Commit(clone, "Fremd", ("b.txt", "b\n"));
        await GitService.PushAsync(clone, new PushRequest("origin", "main"), null);
        using var cancel = new CancellationTokenSource();
        var progress = new CancelWhenFixed(cancel);

        var pulled = await GitService.PullAsync(_repo.Root, PullMode.Merge, progress, cancel.Token);

        Assert.True(cancel.IsCancellationRequested); // the person clicked "Abbrechen" when the merge began …
        Assert.True(pulled.Success); // … and the merge still finished
        Assert.True(_repo.Exists("b.txt"));
        Assert.Equal(_repo.GitIn(clone, "rev-parse", "HEAD").Trim(), _repo.Head());
        Assert.Contains(progress.Items, item => item.CanCancel); // the fetch could be cancelled
    }

    private sealed class CancelWhenFixed(CancellationTokenSource cancel) : IProgress<GitProgress>
    {
        public List<GitProgress> Items { get; } = [];

        public void Report(GitProgress value)
        {
            lock (Items)
            {
                Items.Add(value);
            }

            if (!value.CanCancel)
            {
                cancel.Cancel();
            }
        }
    }

    // ---- conflicts, diffs ------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_larger_conflict_marker_size_is_read_from_the_attributes()
    {
        _repo.Commit("Basis", (".gitattributes", "*.md conflict-marker-size=32\n"), ("README.md", "Titel\n"));
        _repo.Git("branch", "seite");
        _repo.Commit("Hier", ("README.md", "Hier\n"));
        await GitService.CheckoutAsync(_repo.Root, "seite");
        _repo.Commit("Dort", ("README.md", "Dort\n"));
        await GitService.CheckoutAsync(_repo.Root, "main");
        Assert.True((await GitService.MergeAsync(_repo.Root, new MergeRequest("seite"))).HasConflicts);
        var text = _repo.Read("README.md");
        Assert.StartsWith(new string('<', 32) + " ", text);

        Assert.Equal(32, await ConflictService.MarkerSizeAsync(_repo.Root, "README.md"));
        var file = await ConflictService.LoadAsync(_repo.Root, "README.md");
        var region = Assert.Single(file.Regions);
        Assert.Equal("Hier|Titel|Dort", string.Join("|", region.Ours.Concat(region.Base ?? []).Concat(region.Theirs)));
        Assert.True(ConflictService.HasConflictMarkers(text));
        Assert.Equal(text.Replace("\r\n", "\n"), ConflictService.Compose(file, [ConflictChoice.Unresolved]).Replace("\r\n", "\n"));
        Assert.Equal("Dort\n", ConflictService.Compose(file, [ConflictChoice.Theirs]));
        Assert.Empty(ConflictService.Parse(text).Regions); // seven-character markers only: the default does not see them
        Assert.Equal(7, await ConflictService.MarkerSizeAsync(_repo.Root, "a.txt"));
    }

    [Fact]
    public async Task A_latin1_file_with_a_utf8_name_keeps_its_name_in_the_diff_and_its_bytes_in_a_patch()
    {
        var file = Path.Combine(_repo.Root, "Übersicht.txt");
        File.WriteAllBytes(file, Encoding.Latin1.GetBytes("Grüße\nzwei\n"));
        _repo.Commit("Latin-1");
        File.WriteAllBytes(file, Encoding.Latin1.GetBytes("Grüße\nzwei\ndrei ä\n"));

        var diff = await WorkingDiff("Übersicht.txt");

        Assert.Equal(("latin1", "Übersicht.txt"), (diff.TextEncoding, diff.Path));
        Assert.Equal("drei ä", diff.Hunks[0].Lines[^1].Text);
        await GitService.StagePatchAsync(_repo.Root, diff, new PatchSelection([0], []));
        Assert.Empty(_repo.Status().Unstaged);
        Assert.Equal(File.ReadAllBytes(file), (await GitCli.RunAsync(_repo.Root, ["show", ":Übersicht.txt"])).OutputBytes);
    }

    [Fact]
    public async Task Unstaging_one_hunk_of_a_staged_rename_keeps_the_rename()
    {
        var numbers = string.Join("", Enumerable.Range(1, 12).Select(number => $"Zeile {number}\n"));
        _repo.Commit("Zahlen", ("a.txt", numbers));
        _repo.Git("mv", "a.txt", "b.txt");
        _repo.Write("b.txt", numbers.Replace("Zeile 2\n", "Zeile zwei\n").Replace("Zeile 11\n", "Zeile elf\n"));
        await GitService.StageAllAsync(_repo.Root);
        var diff = await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.Index, "b.txt", "a.txt"));
        Assert.Equal((FileChangeKind.Renamed, 2), (diff.Kind, diff.Hunks.Count));

        await GitService.UnstagePatchAsync(_repo.Root, diff, new PatchSelection([0], []));

        var status = _repo.Status();
        var staged = Assert.Single(status.Staged);
        Assert.Equal((FileChangeKind.Renamed, "b.txt", "a.txt"), (staged.Kind, staged.Path, staged.OldPath));
        Assert.Equal(numbers.Replace("Zeile 11\n", "Zeile elf\n"), Staged("b.txt"));
        Assert.Contains(status.Unstaged, change => change.Path == "b.txt");
        Assert.DoesNotContain(status.Unstaged, change => change.Kind == FileChangeKind.Untracked);
    }
}
