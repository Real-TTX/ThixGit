using System.Text;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The reading side of the git engine against real git in temporary repositories (<see cref="TestRepo"/>): opening, status in every operation
/// state, log paging and search, refs with ahead/behind/gone, stashes, remotes, submodules, worktrees, commit details, diffs, blame, files.
/// </summary>
public sealed class GitEngineReadTests : IDisposable
{
    private readonly TestRepo _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Git_is_found_and_new_enough()
    {
        var installation = GitService.Installation;
        Assert.NotNull(installation);
        Assert.True(installation.Version >= GitLocator.MinimumVersion);
        Assert.True(File.Exists(installation.Path));
        Assert.NotNull(await GitService.LocateAsync());
    }

    [Fact]
    public async Task Open_finds_the_root_from_a_subfolder_and_refuses_what_is_no_repository()
    {
        _repo.Commit("Erster Commit", ("src/a.txt", "a\n"));

        var info = await GitService.OpenAsync(Path.Combine(_repo.Root, "src"));
        Assert.True(GitParsers.SamePath(_repo.Root, info.Root));
        Assert.Equal(("main", false, false), (info.HeadBranch, info.IsBare, info.IsEmpty));
        Assert.True(GitParsers.SamePath(Path.Combine(_repo.Root, ".git"), info.GitDir));

        var plain = Path.Combine(_repo.Data.Folder, "kein-repo");
        Directory.CreateDirectory(plain);
        var refused = await Assert.ThrowsAsync<BusinessException>(() => GitService.OpenAsync(plain));
        Assert.Equal(("Das ist kein Git-Repository.", "path"), (refused.Message, refused.Field));
        Assert.Equal("path", (await Assert.ThrowsAsync<BusinessException>(() => GitService.OpenAsync(Path.Combine(plain, "fehlt")))).Field);

        var empty = await GitService.OpenAsync(_repo.Init("leer"));
        Assert.True(empty.IsEmpty);
        var bare = await GitService.OpenAsync(_repo.Bare());
        Assert.True(bare.IsBare);
    }

    [Fact]
    public async Task A_folder_named_through_a_symbolic_link_is_the_folder_git_prints()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows keeps the path as named (no links resolved); macOS: /var → /private/var, /tmp, links to other volumes
        }

        _repo.Commit("Eins", ("a.txt", "1\n"));
        var link = Path.Combine(_repo.Data.Folder, "verknuepft");
        Directory.CreateSymbolicLink(link, _repo.Root);

        // git prints the real folder; both spellings are one folder, also for a tail that does not exist yet
        var info = await GitService.OpenAsync(link);
        Assert.True(GitParsers.SamePath(link, info.Root));
        Assert.Equal(GitParsers.NormalizePath(_repo.Root), GitParsers.NormalizePath(link));
        Assert.Equal(Path.Combine(GitParsers.NormalizePath(_repo.Root), "neu", "tiefer"), GitParsers.NormalizePath(Path.Combine(link, "neu", "tiefer")));
        Assert.True((await GitService.WorktreesAsync(link))[0].IsCurrent);

        // the list knows the folder however it is spelt: adding it again through the link returns the same record
        var added = await RepositoryService.AddExistingAsync(_repo.Root);
        Assert.Equal(added.Id, RepositoryService.FindByPath(link)?.Id);
        Assert.Equal(added.Id, (await RepositoryService.AddExistingAsync(link)).Id);
        Assert.Single(RepositoryService.List());
    }

    [Fact]
    public async Task Status_lists_staged_unstaged_untracked_renames_with_counts()
    {
        _repo.Commit("Erster Commit", ("a.txt", "eins\nzwei\n"), ("alt name.txt", "bleibt gleich\nlang genug\nfür die Erkennung\n"), ("weg.txt", "x\n"));
        _repo.Write("a.txt", "eins\nZWEI\ndrei\n");
        await GitService.StageAsync(_repo.Root, ["a.txt"]);
        _repo.Write("a.txt", "eins\nZWEI\ndrei\nvier\n");
        _repo.Git("mv", "alt name.txt", "neuer name.txt");
        File.Delete(Path.Combine(_repo.Root, "weg.txt"));
        _repo.Write("ordner/neue Datei ü.txt", "neu\n");

        var status = await GitService.StatusAsync(_repo.Root);

        Assert.Equal(("main", RepositoryOperation.None), (status.Branch, status.Operation));
        Assert.Equal([("a.txt", FileChangeKind.Modified, 2, 1), ("neuer name.txt", FileChangeKind.Renamed, 0, 0)], status.Staged.Select(change => (change.Path, change.Kind, change.Additions, change.Deletions)));
        Assert.Equal("alt name.txt", status.Staged[1].OldPath);
        Assert.Equal([("a.txt", FileChangeKind.Modified, 1), ("weg.txt", FileChangeKind.Deleted, 0), ("ordner/neue Datei ü.txt", FileChangeKind.Untracked, -1)],
            status.Unstaged.Select(change => (change.Path, change.Kind, change.Additions)));
        Assert.False(status.IsClean);
    }

    [Fact]
    public async Task Status_shows_every_operation_with_its_detail()
    {
        var root = _repo.Commit("Basis", ("a.txt", "basis\n"));
        _repo.Git("switch", "-c", "feature");
        _repo.Commit("Feature", ("a.txt", "feature\n"));
        _repo.Git("switch", "main");
        _repo.Commit("Main", ("a.txt", "main\n"));

        var merge = await GitService.MergeAsync(_repo.Root, new MergeRequest("feature"));
        Assert.True(merge.HasConflicts);
        var merging = await GitService.StatusAsync(_repo.Root);
        Assert.Equal((RepositoryOperation.Merge, "feature"), (merging.Operation, merging.OperationDetail));
        Assert.Equal([("a.txt", ConflictKind.BothModified)], merging.Conflicted.Select(change => (change.Path, change.Conflict)));
        await GitService.AbortAsync(_repo.Root);

        var rebase = await GitService.RebaseAsync(_repo.Root, "feature");
        Assert.True(rebase.HasConflicts);
        var rebasing = await GitService.StatusAsync(_repo.Root);
        Assert.Equal((RepositoryOperation.Rebase, "1/1"), (rebasing.Operation, rebasing.OperationDetail));
        await GitService.AbortAsync(_repo.Root);

        var feature = _repo.GitIn(_repo.Root, "rev-parse", "feature").Trim();
        Assert.True((await GitService.CherryPickAsync(_repo.Root, feature)).HasConflicts);
        var picking = await GitService.StatusAsync(_repo.Root);
        Assert.Equal((RepositoryOperation.CherryPick, feature[..7]), (picking.Operation, picking.OperationDetail));
        await GitService.AbortAsync(_repo.Root);

        _repo.Commit("Noch einer", ("a.txt", "noch einer\n"));
        var main = _repo.GitIn(_repo.Root, "rev-parse", "HEAD~1").Trim();
        Assert.True((await GitService.RevertAsync(_repo.Root, main)).HasConflicts);
        Assert.Equal(RepositoryOperation.Revert, (await GitService.StatusAsync(_repo.Root)).Operation);
        await GitService.AbortAsync(_repo.Root);

        _repo.Commit("Zwei", ("b.txt", "b\n"));
        var steps = await GitService.RebasePlanAsync(_repo.Root, root);
        var edit = steps.Select(step => step with { Action = RebaseAction.Edit }).ToList();
        var stopped = await GitService.InteractiveRebaseAsync(_repo.Root, root, edit);
        Assert.True(stopped.Success);
        var editing = await GitService.StatusAsync(_repo.Root);
        Assert.Equal((RepositoryOperation.RebaseInteractive, $"1/{steps.Count}"), (editing.Operation, editing.OperationDetail));
        await GitService.AbortAsync(_repo.Root);

        _repo.Git("bisect", "start");
        Assert.Equal(RepositoryOperation.Bisect, (await GitService.StatusAsync(_repo.Root)).Operation);
        await GitService.AbortAsync(_repo.Root);
        Assert.Equal(RepositoryOperation.None, (await GitService.StatusAsync(_repo.Root)).Operation);
    }

    [Fact]
    public async Task Log_pages_searches_and_follows_a_renamed_file()
    {
        var first = _repo.Commit("Erster Commit", ("alt.txt", "inhalt\nder datei\nbleibt\n"));
        for (var index = 2; index <= 6; index++)
        {
            _repo.Commit($"Commit {index}", ($"f{index}.txt", $"{index}\n"));
        }

        _repo.Git("mv", "alt.txt", "neu.txt");
        var renamed = _repo.Commit("Umbenannt");
        _repo.Git("switch", "-c", "seitenweg", "HEAD~2");
        var side = _repo.Commit("Seitenweg mit Fehlerbehebung", ("s.txt", "s\n"));
        _repo.Git("switch", "main");

        var all = await GitService.LogAsync(_repo.Root, new LogQuery());
        Assert.Equal(8, all.Count);
        Assert.Contains(all, commit => commit.Sha == side);
        var onlyMain = await GitService.LogAsync(_repo.Root, new LogQuery { AllRefs = false });
        Assert.Equal(7, onlyMain.Count);
        Assert.Equal(renamed, onlyMain[0].Sha);
        Assert.Equal(first, onlyMain[^1].Sha);
        Assert.Equal(TestRepo.AuthorName, onlyMain[0].Author.Name);

        var page = await GitService.LogAsync(_repo.Root, new LogQuery { AllRefs = false, Skip = 2, Count = 3 });
        Assert.Equal(onlyMain.Skip(2).Take(3).Select(commit => commit.Sha), page.Select(commit => commit.Sha));
        Assert.Equal([side], (await GitService.LogAsync(_repo.Root, new LogQuery { Ref = "seitenweg", Count = 1 })).Select(commit => commit.Sha));

        Assert.Equal([side], (await GitService.LogAsync(_repo.Root, new LogQuery { Search = "fehlerBEHEBUNG" })).Select(commit => commit.Sha));
        Assert.Equal(8, (await GitService.LogAsync(_repo.Root, new LogQuery { Search = "anna berger" })).Count);
        Assert.Equal([first], (await GitService.LogAsync(_repo.Root, new LogQuery { Search = first[..8] })).Select(commit => commit.Sha));
        Assert.Empty(await GitService.LogAsync(_repo.Root, new LogQuery { Search = "gibt es nicht" }));

        var history = await GitService.LogAsync(_repo.Root, new LogQuery { AllRefs = false, Path = "neu.txt" });
        Assert.Equal([renamed, first], history.Select(commit => commit.Sha));

        Assert.Empty(await GitService.LogAsync(_repo.Init("leer"), new LogQuery()));
    }

    [Fact]
    public async Task Refs_show_ahead_behind_gone_tags_and_a_detached_head()
    {
        _repo.AddOrigin();
        _repo.Commit("Eins", ("a.txt", "1\n"));
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "main", SetUpstream: true), null);
        _repo.Commit("Zwei", ("a.txt", "2\n"));
        _repo.Commit("Drei", ("a.txt", "3\n"));
        await GitService.CreateTagAsync(_repo.Root, "v1.0", "HEAD~1", "Version 1.0");
        await GitService.CreateTagAsync(_repo.Root, "leicht", "HEAD", null);
        await GitService.CreateBranchAsync(_repo.Root, "kurz", "HEAD", checkout: false);
        await GitService.PushAsync(_repo.Root, new PushRequest("origin", "kurz", SetUpstream: true), null);
        _repo.Git("push", "origin", "--delete", "kurz");

        var refs = await GitService.RefsAsync(_repo.Root);

        var main = refs.Single(entry => entry is { Kind: RefKind.LocalBranch, Name: "main" });
        Assert.Equal(("origin/main", 2, 0, true), (main.Upstream, main.Ahead, main.Behind, main.IsCurrent));
        Assert.True(refs.Single(entry => entry.Name == "kurz").IsUpstreamGone);
        Assert.Equal(["origin/main"], refs.Where(entry => entry.Kind == RefKind.RemoteBranch).Select(entry => entry.Name));
        var tag = refs.Single(entry => entry.Name == "v1.0");
        Assert.Equal((RefKind.Tag, _repo.GitIn(_repo.Root, "rev-parse", "HEAD~1").Trim(), "Version 1.0"), (tag.Kind, tag.TargetSha, tag.TagMessage));
        Assert.Null(refs.Single(entry => entry.Name == "leicht").TagMessage);

        var status = await GitService.StatusAsync(_repo.Root);
        Assert.Equal(("origin/main", 2, 0), (status.Upstream, status.Ahead, status.Behind));

        await GitService.CheckoutAsync(_repo.Root, "v1.0");
        var detached = await GitService.RefsAsync(_repo.Root);
        Assert.Equal((RefKind.Head, true, tag.TargetSha), (detached[0].Kind, detached[0].IsCurrent, detached[0].TargetSha));
        Assert.DoesNotContain(detached, entry => entry.Kind == RefKind.LocalBranch && entry.IsCurrent);
    }

    [Fact]
    public async Task Stashes_remotes_submodules_and_worktrees_of_a_real_repository()
    {
        _repo.Commit("Eins", ("a.txt", "1\n"));
        _repo.Write("a.txt", "geändert\n");
        await GitService.StashAsync(_repo.Root, "Mein Zwischenstand", includeUntracked: false);
        var stash = Assert.Single(await GitService.StashesAsync(_repo.Root));
        Assert.Equal((0, _repo.Head()), (stash.Index, stash.BaseSha));
        Assert.Contains("Mein Zwischenstand", stash.Message);

        var library = _repo.Init("bibliothek");
        _repo.Commit(library, "Bibliothek", ("lib.txt", "lib\n"));
        _repo.Git("submodule", "add", TestRepo.FileUrl(library), "libs/bib");
        _repo.Commit("Submodul");
        var submodule = Assert.Single(await GitService.SubmodulesAsync(_repo.Root));
        Assert.Equal(("libs/bib", TestRepo.FileUrl(library), SubmoduleState.Current), (submodule.Path, submodule.Url, submodule.State));

        Assert.Empty(await GitService.RemotesAsync(_repo.Root));
        await GitService.AddRemoteAsync(_repo.Root, "upstream", "https://example.com/team/repo.git");
        var remote = Assert.Single(await GitService.RemotesAsync(_repo.Root));
        Assert.Equal(new RemoteInfo("upstream", "https://example.com/team/repo.git", "https://example.com/team/repo.git"), remote);
    }

    [Fact]
    public async Task Worktrees_are_listed_with_the_current_one()
    {
        _repo.Commit("Eins", ("a.txt", "1\n"));
        var second = await GitService.AddWorktreeAsync(_repo.Root, Path.Combine(_repo.Base, "zweite kopie"), "zweig", createBranch: true);

        var worktrees = await GitService.WorktreesAsync(_repo.Root);
        Assert.Equal(2, worktrees.Count);
        Assert.Equal((true, "main", true), (worktrees[0].IsMain, worktrees[0].Branch, worktrees[0].IsCurrent));
        Assert.Equal(("zweig", false), (worktrees[1].Branch, worktrees[1].IsCurrent));
        Assert.True(GitParsers.SamePath(second, worktrees[1].Path));
        Assert.True((await GitService.WorktreesAsync(second))[1].IsCurrent);

        await GitService.RemoveWorktreeAsync(_repo.Root, second, force: false);
        Assert.Single(await GitService.WorktreesAsync(_repo.Root));
        Assert.Equal("folder", (await Assert.ThrowsAsync<BusinessException>(() => GitService.RemoveWorktreeAsync(_repo.Root, _repo.Root, false))).Field);
    }

    [Fact]
    public async Task Commit_details_and_compare_list_files_with_counts_renames_and_binaries()
    {
        var first = _repo.Commit("Erster", ("a.txt", "a\nb\nc\n"), ("lang.txt", "eine längere Datei\nmit mehreren Zeilen\nzum Umbenennen\n"));
        File.WriteAllBytes(Path.Combine(_repo.Root, "bild.bin"), [0, 1, 2, 0, 255]);
        _repo.Write("a.txt", "a\nB\nc\nd\n");
        Directory.CreateDirectory(Path.Combine(_repo.Root, "neu"));
        _repo.Git("mv", "lang.txt", "neu/lang.txt");
        var second = _repo.Commit("Zweiter");

        var root = await GitService.CommitDetailsAsync(_repo.Root, first);
        Assert.Empty(root.Commit.Parents);
        Assert.Equal([("a.txt", FileChangeKind.Added, 3), ("lang.txt", FileChangeKind.Added, 3)], root.Files.Select(file => (file.Path, file.Kind, file.Additions)));

        var details = await GitService.CommitDetailsAsync(_repo.Root, second[..10]);
        Assert.Equal((second, "Zweiter", first), (details.Commit.Sha, details.Commit.Subject, details.Commit.Parents[0]));
        Assert.Equal([("a.txt", null, FileChangeKind.Modified, 2, 1), ("bild.bin", null, FileChangeKind.Added, -1, -1), ("neu/lang.txt", (string?)"lang.txt", FileChangeKind.Renamed, 0, 0)],
            details.Files.OrderBy(file => file.Path, StringComparer.Ordinal).Select(file => (file.Path, file.OldPath, file.Kind, file.Additions, file.Deletions)));

        var compared = await GitService.CompareAsync(_repo.Root, first, "HEAD");
        Assert.Equal(3, compared.Count);
        Assert.Equal("sha", (await Assert.ThrowsAsync<BusinessException>(() => GitService.CommitDetailsAsync(_repo.Root, "abcdef1234"))).Field);
    }

    [Fact]
    public async Task Diffs_of_working_tree_index_commit_range_untracked_and_binary()
    {
        var first = _repo.Commit("Erster", ("a.txt", "eins\nzwei\ndrei\n"));
        _repo.Write("a.txt", "eins\nZWEI\ndrei\n");
        var working = await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.WorkingTree, "a.txt"));
        Assert.Equal(("a.txt", FileChangeKind.Modified), (working.Path, working.Kind));
        Assert.Equal([DiffLineKind.Context, DiffLineKind.Removed, DiffLineKind.Added, DiffLineKind.Context], working.Hunks.Single().Lines.Select(line => line.Kind));

        await GitService.StageAsync(_repo.Root, ["a.txt"]);
        var index = await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.Index, "a.txt"));
        Assert.Equal("ZWEI", index.Hunks.Single().Lines[2].Text);
        Assert.Empty((await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.WorkingTree, "a.txt"))).Hunks);

        var second = await GitService.CreateCommitAsync(_repo.Root, new CommitRequest("Zweiter"));
        var commit = await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.Commit, "a.txt", Sha: second, ContextLines: 0));
        Assert.Equal([DiffLineKind.Removed, DiffLineKind.Added], commit.Hunks.Single().Lines.Select(line => line.Kind));
        var rootCommit = await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.Commit, "a.txt", Sha: first));
        Assert.Equal((FileChangeKind.Added, 3), (rootCommit.Kind, rootCommit.Hunks.Single().Lines.Count));
        var range = await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.Range, "a.txt", Sha: second, FromSha: first));
        Assert.Equal(commit.Hunks.Single().Lines.Select(line => line.Text), range.Hunks.Single().Lines.Where(line => line.Kind != DiffLineKind.Context).Select(line => line.Text));

        _repo.Write("neu ä.txt", "x\ny\n");
        var untracked = await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.WorkingTree, "neu ä.txt"));
        Assert.Equal(("neu ä.txt", FileChangeKind.Untracked, 2), (untracked.Path, untracked.Kind, untracked.Hunks.Single().Lines.Count));

        File.WriteAllBytes(Path.Combine(_repo.Root, "b.bin"), [0, 1, 2, 3]);
        _repo.Commit("Binär");
        File.WriteAllBytes(Path.Combine(_repo.Root, "b.bin"), [0, 1, 2, 4]);
        Assert.True((await GitService.DiffAsync(_repo.Root, new DiffRequest(DiffSource.WorkingTree, "b.bin"))).IsBinary);
    }

    [Fact]
    public async Task Blame_files_of_revisions_identity_and_config()
    {
        var first = _repo.Commit("Erster", ("a.txt", "eins\nzwei\n"));
        var second = _repo.Commit("Zweiter", ("a.txt", "eins\nZWEI\ndrei\n"));

        var blame = await GitService.BlameAsync(_repo.Root, "a.txt");
        Assert.Equal([(1, first, "eins"), (2, second, "ZWEI"), (3, second, "drei")], blame.Select(line => (line.Number, line.Sha, line.Text)));
        Assert.Equal((TestRepo.AuthorName, "Zweiter"), (blame[1].Author, blame[1].Summary));
        Assert.Equal(2, (await GitService.BlameAsync(_repo.Root, "a.txt", first)).Count);
        Assert.Equal("path", (await Assert.ThrowsAsync<BusinessException>(() => GitService.BlameAsync(_repo.Root, "fehlt.txt"))).Field);

        Assert.Equal("eins\nzwei\n", Encoding.UTF8.GetString(await GitService.ShowFileAsync(_repo.Root, first, "a.txt")));
        _repo.Write("a.txt", "im index\n");
        await GitService.StageAsync(_repo.Root, ["a.txt"]);
        Assert.Equal("im index\n", Encoding.UTF8.GetString(await GitService.ShowFileAsync(_repo.Root, ":", "a.txt")));
        Assert.Equal("path", (await Assert.ThrowsAsync<BusinessException>(() => GitService.ShowFileAsync(_repo.Root, "HEAD", "fehlt.txt"))).Field);

        Assert.Equal((TestRepo.AuthorName, TestRepo.AuthorEmail), await GitService.IdentityAsync(_repo.Root));
        await GitService.SetIdentityAsync(_repo.Root, "Arbeit Anna", "anna@firma.example", "ABC123", "openpgp");
        Assert.Equal(("Arbeit Anna", "anna@firma.example"), await GitService.IdentityAsync(_repo.Root));
        Assert.Equal(("ABC123", "openpgp", "true"), (await GitService.ConfigAsync(_repo.Root, "user.signingkey"), await GitService.ConfigAsync(_repo.Root, "gpg.format"),
            await GitService.ConfigAsync(_repo.Root, "commit.gpgsign")));
        await GitService.SetIdentityAsync(_repo.Root, "", "", null, null);
        Assert.Equal((TestRepo.AuthorName, TestRepo.AuthorEmail), await GitService.IdentityAsync(_repo.Root)); // the global identity again
        Assert.Equal("false", await GitService.ConfigAsync(_repo.Root, "commit.gpgsign"));
        Assert.Null(await GitService.ConfigAsync(_repo.Root, "user.signingkey"));
        Assert.Equal("email", (await Assert.ThrowsAsync<BusinessException>(() => GitService.SetIdentityAsync(_repo.Root, "x", "keine-mail", null, null))).Field);
    }
}
