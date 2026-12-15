using System.Runtime.InteropServices;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;
using ThixGit.Core.Models;

namespace ThixGit.Tests;

/// <summary>
/// The pure parts of the git engine against canned output (no git needed): status, log, refs, stashes, remotes, submodules, worktrees, changed
/// files, unified diffs, blame, progress, the failure messages, the version line and the places of git, the MinGit release, partial patches
/// and the todo of the interactive rebase.
/// </summary>
public sealed class GitEngineParserTests
{
    private const string Sha1 = "1111111111111111111111111111111111111111";
    private const string Sha2 = "2222222222222222222222222222222222222222";
    private const string Sha3 = "3333333333333333333333333333333333333333";

    [Fact]
    public void Status_v2_reads_branch_renames_conflicts_and_unicode_paths_with_spaces()
    {
        var output = string.Join('\0',
            $"# branch.oid {Sha1}",
            "# branch.head feature/äöü",
            "# branch.upstream origin/feature/äöü",
            "# branch.ab +2 -1",
            "1 M. N... 100644 100644 100644 aaaa bbbb src/a b.txt",
            "1 .M N... 100644 100644 100644 aaaa aaaa docs/über uns.md",
            "1 MD N... 100644 100644 000000 aaaa bbbb beides.txt",
            "1 A. N... 000000 100644 100644 0000 bbbb neu.txt",
            "2 R. N... 100644 100644 100644 aaaa aaaa R100 neuer name.txt",
            "alter name.txt",
            "u UU N... 100644 100644 100644 100644 a b c konflikt.txt",
            "u DU N... 100644 000000 100644 100644 a b c gelöscht von uns.txt",
            "u AA N... 000000 100644 100644 100644 a b c beide neu.txt",
            "? neue Datei ä.txt",
            "! ignoriert.log",
            "");

        var status = GitParsers.ParseStatus(output);

        Assert.Equal(("feature/äöü", Sha1, "origin/feature/äöü", 2, 1), (status.Branch, status.HeadSha, status.Upstream, status.Ahead, status.Behind));
        Assert.Equal(["src/a b.txt", "beides.txt", "neu.txt", "neuer name.txt"], status.Staged.Select(change => change.Path));
        Assert.Equal([FileChangeKind.Modified, FileChangeKind.Modified, FileChangeKind.Added, FileChangeKind.Renamed], status.Staged.Select(change => change.Kind));
        Assert.Equal("alter name.txt", status.Staged[3].OldPath);
        Assert.Equal([("docs/über uns.md", FileChangeKind.Modified), ("beides.txt", FileChangeKind.Deleted), ("neue Datei ä.txt", FileChangeKind.Untracked)],
            status.Unstaged.Select(change => (change.Path, change.Kind)));
        Assert.Equal([("konflikt.txt", ConflictKind.BothModified), ("gelöscht von uns.txt", ConflictKind.DeletedByUs), ("beide neu.txt", ConflictKind.BothAdded)],
            status.Conflicted.Select(change => (change.Path, change.Conflict)));
        Assert.All(status.Conflicted, change => Assert.Equal(FileChangeKind.Conflicted, change.Kind));
        Assert.False(status.IsClean);
    }

    [Fact]
    public void Status_v2_of_a_new_repository_and_a_detached_head()
    {
        var empty = GitParsers.ParseStatus("# branch.oid (initial)\0# branch.head main\0");
        Assert.Equal(("main", (string?)null), (empty.Branch, empty.HeadSha));
        Assert.True(empty.IsClean);

        var detached = GitParsers.ParseStatus($"# branch.oid {Sha2}\0# branch.head (detached)\0");
        Assert.Null(detached.Branch);
        Assert.Equal(Sha2, detached.HeadSha);
    }

    [Theory]
    [InlineData("DD", ConflictKind.BothDeleted)]
    [InlineData("AU", ConflictKind.AddedByUs)]
    [InlineData("UD", ConflictKind.DeletedByThem)]
    [InlineData("UA", ConflictKind.AddedByThem)]
    [InlineData("DU", ConflictKind.DeletedByUs)]
    [InlineData("AA", ConflictKind.BothAdded)]
    [InlineData("UU", ConflictKind.BothModified)]
    public void Every_unmerged_code_has_its_conflict_kind(string code, ConflictKind kind) => Assert.Equal(kind, GitParsers.ConflictKindOf(code));

    [Fact]
    public void Log_records_survive_newlines_and_separators_in_bodies()
    {
        const char f = GitParsers.FieldSeparator;
        var output =
            $"{Sha1}{f}{Sha2} {Sha3}{f}Anna Berger{f}anna@example.com{f}2026-12-01T09:00:00+01:00{f}Bob{f}bob@example.com{f}2026-12-01T10:30:00+01:00{f}Merge branch 'x'{f}Erste Zeile\n\nZweiter Absatz\nmit Ümlaut\n\0" +
            $"\n{Sha2}{f}{f}Zoë{f}zoe@example.com{f}2026-11-30T08:00:00Z{f}Zoë{f}zoe@example.com{f}2026-11-30T08:00:00Z{f}Erster Commit{f}\0";

        var commits = GitParsers.ParseLog(output);

        Assert.Equal(2, commits.Count);
        Assert.Equal([Sha2, Sha3], commits[0].Parents);
        Assert.True(commits[0].IsMerge);
        Assert.Equal("Erste Zeile\n\nZweiter Absatz\nmit Ümlaut", commits[0].Body);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.FromHours(1)), commits[0].Committer.When);
        Assert.Equal(("Anna Berger", "anna@example.com"), (commits[0].Author.Name, commits[0].Author.Email));
        Assert.Empty(commits[1].Parents);
        Assert.Equal(("Zoë", "Erster Commit", ""), (commits[1].Author.Name, commits[1].Subject, commits[1].Body));
        Assert.Equal("2222222", commits[1].ShortSha);
    }

    [Fact]
    public void Refs_read_upstreams_tracking_peeled_tags_and_skip_the_remote_head()
    {
        const char f = GitParsers.FieldSeparator;
        const char r = GitParsers.RecordSeparator;
        var output =
            $"refs/heads/main{f}{Sha1}{f}{f}origin/main{f}[ahead 2, behind 3]{f}*{f}commit{f}subject{r}\n" +
            $"refs/heads/alt{f}{Sha2}{f}{f}origin/alt{f}[gone]{f} {f}commit{f}x{r}\n" +
            $"refs/heads/lokal{f}{Sha2}{f}{f}{f}{f} {f}commit{f}x{r}\n" +
            $"refs/remotes/origin/HEAD{f}{Sha1}{f}{f}{f}{f} {f}commit{f}{r}\n" +
            $"refs/remotes/origin/main{f}{Sha1}{f}{f}{f}{f} {f}commit{f}{r}\n" +
            $"refs/tags/v1.0{f}{Sha3}{f}{Sha1}{f}{f}{f} {f}tag{f}Version 1.0\n\nmit Notizen\n{r}\n" +
            $"refs/tags/leicht{f}{Sha2}{f}{f}{f}{f} {f}commit{f}subject{r}\n";

        var refs = GitParsers.ParseRefs(output);

        Assert.Equal(["main", "alt", "lokal", "origin/main", "v1.0", "leicht"], refs.Select(entry => entry.Name));
        var main = refs[0];
        Assert.Equal((RefKind.LocalBranch, "origin/main", 2, 3, true, false), (main.Kind, main.Upstream, main.Ahead, main.Behind, main.IsCurrent, main.IsUpstreamGone));
        Assert.True(refs[1].IsUpstreamGone);
        Assert.Null(refs[2].Upstream);
        Assert.Equal((RefKind.RemoteBranch, "origin", "refs/remotes/origin/main"), (refs[3].Kind, refs[3].Remote, refs[3].FullName));
        Assert.Equal((RefKind.Tag, Sha1, "Version 1.0\n\nmit Notizen"), (refs[4].Kind, refs[4].TargetSha, refs[4].TagMessage));
        Assert.Equal((Sha2, (string?)null), (refs[5].TargetSha, refs[5].TagMessage));
    }

    [Theory]
    [InlineData("", 0, 0, false)]
    [InlineData("[ahead 4]", 4, 0, false)]
    [InlineData("[behind 7]", 0, 7, false)]
    [InlineData("[ahead 1, behind 12]", 1, 12, false)]
    [InlineData("[gone]", 0, 0, true)]
    public void Tracking_of_an_upstream(string track, int ahead, int behind, bool gone) =>
        Assert.Equal((ahead, behind, gone), GitParsers.ParseTrack(track));

    [Fact]
    public void Stashes_remotes_submodules_and_worktrees()
    {
        const char f = GitParsers.FieldSeparator;
        var stashes = GitParsers.ParseStashes(
            $"stash@{{0}}{f}{Sha1}{f}{Sha2} {Sha3}{f}2026-12-01T09:00:00+01:00{f}On main: Zwischenstand\0stash@{{1}}{f}{Sha3}{f}{Sha2}{f}2026-11-30T09:00:00+01:00{f}WIP on main: 2222222 Erster\0");
        Assert.Equal([(0, Sha1, "On main: Zwischenstand", Sha2), (1, Sha3, "WIP on main: 2222222 Erster", Sha2)], stashes.Select(stash => (stash.Index, stash.Sha, stash.Message, stash.BaseSha)));

        var remotes = GitParsers.ParseRemotes("origin\thttps://github.com/a/b.git (fetch)\norigin\tgit@github.com:a/b.git (push)\nfork\t/srv/git/b.git (fetch)\nfork\t/srv/git/b.git (push)\n");
        Assert.Equal([new RemoteInfo("origin", "https://github.com/a/b.git", "git@github.com:a/b.git"), new RemoteInfo("fork", "/srv/git/b.git", "/srv/git/b.git")], remotes);

        var urls = GitParsers.ParseSubmoduleUrls("submodule.lib.path\nlibs/lib eins\0submodule.lib.url\nhttps://example.com/lib.git\0submodule.x.path\nx\0");
        var submodules = GitParsers.ParseSubmodules($" {Sha1} libs/lib eins (v1.0-3-g1111111)\n-{Sha2} x\n+{Sha3} y\nU{Sha1} z\n", urls);
        Assert.Equal([("libs/lib eins", "https://example.com/lib.git", SubmoduleState.Current), ("x", "", SubmoduleState.NotInitialized), ("y", "", SubmoduleState.Modified), ("z", "", SubmoduleState.Conflict)],
            submodules.Select(entry => (entry.Path, entry.Url, entry.State)));

        var root = Path.Combine(Path.GetTempPath(), "wt-main");
        var other = Path.Combine(Path.GetTempPath(), "wt zwei");
        var worktrees = GitParsers.ParseWorktrees($"worktree {root.Replace('\\', '/')}\nHEAD {Sha1}\nbranch refs/heads/main\n\nworktree {other.Replace('\\', '/')}\nHEAD {Sha2}\ndetached\nlocked wichtig\n\n", other);
        Assert.Equal(2, worktrees.Count);
        Assert.Equal((true, "main", false, false), (worktrees[0].IsMain, worktrees[0].Branch, worktrees[0].IsLocked, worktrees[0].IsCurrent));
        Assert.Equal((false, (string?)null, true, true, Sha2), (worktrees[1].IsMain, worktrees[1].Branch, worktrees[1].IsLocked, worktrees[1].IsCurrent, worktrees[1].HeadSha));
        Assert.True(GitParsers.SamePath(other, worktrees[1].Path));
    }

    [Fact]
    public void Raw_and_numstat_give_kinds_renames_and_counts_binary_as_minus_one()
    {
        var output = string.Join('\0',
            ":100644 100644 aaaa bbbb M", "src/ä b.txt",
            ":000000 100644 0000 cccc A", "neu.txt",
            ":100644 100644 dddd dddd R087", "alt.txt", "neu/name.txt",
            ":100644 000000 eeee 0000 D", "weg.txt",
            ":100644 100644 ffff 9999 M", "bild.png",
            "3\t1\tsrc/ä b.txt",
            "5\t0\tneu.txt",
            "1\t1\t", "alt.txt", "neu/name.txt",
            "0\t9\tweg.txt",
            "-\t-\tbild.png",
            "");

        var files = GitParsers.ParseRawNumstat(output);

        Assert.Equal([("src/ä b.txt", null, FileChangeKind.Modified, 3, 1), ("neu.txt", null, FileChangeKind.Added, 5, 0), ("neu/name.txt", "alt.txt", FileChangeKind.Renamed, 1, 1),
                ("weg.txt", null, FileChangeKind.Deleted, 0, 9), ("bild.png", (string?)null, FileChangeKind.Modified, -1, -1)],
            files.Select(file => (file.Path, file.OldPath, file.Kind, file.Additions, file.Deletions)));
    }

    [Fact]
    public void A_unified_diff_with_two_hunks_line_numbers_and_no_newline_at_the_end()
    {
        const string output = """
            diff --git a/src/app.txt b/src/app.txt
            index 1111111..2222222 100644
            --- a/src/app.txt
            +++ b/src/app.txt
            @@ -1,3 +1,3 @@ Abschnitt
             eins
            -zwei
            +ZWEI
             drei
            @@ -10,2 +10,3 @@
             zehn
            -elf
            \ No newline at end of file
            +elf
            +zwölf
            \ No newline at end of file

            """;

        var diff = Assert.Single(GitDiffParser.Parse(output.Replace("\r", "")));

        Assert.Equal(("src/app.txt", FileChangeKind.Modified, "100644", false), (diff.Path, diff.Kind, diff.NewMode, diff.IsBinary));
        Assert.Equal(2, diff.Hunks.Count);
        Assert.Equal((1, 3, 1, 3, "@@ -1,3 +1,3 @@ Abschnitt"), (diff.Hunks[0].OldStart, diff.Hunks[0].OldCount, diff.Hunks[0].NewStart, diff.Hunks[0].NewCount, diff.Hunks[0].Header));
        Assert.Equal([(DiffLineKind.Context, 1, 1), (DiffLineKind.Removed, 2, null), (DiffLineKind.Added, null, 2), (DiffLineKind.Context, 3, 3)],
            diff.Hunks[0].Lines.Select(line => (line.Kind, line.OldNumber, line.NewNumber)));
        Assert.Equal([DiffLineKind.Context, DiffLineKind.Removed, DiffLineKind.NoNewlineAtEnd, DiffLineKind.Added, DiffLineKind.Added, DiffLineKind.NoNewlineAtEnd],
            diff.Hunks[1].Lines.Select(line => line.Kind));
        Assert.Equal((int?)11, diff.Hunks[1].Lines[3].NewNumber);
        Assert.StartsWith("diff --git a/src/app.txt b/src/app.txt\nindex", diff.RawPatchHeader);
        Assert.EndsWith("+++ b/src/app.txt\n", diff.RawPatchHeader);
    }

    [Fact]
    public void Diff_headers_new_deleted_renamed_mode_binary_quoted_and_crlf()
    {
        var output = string.Join('\n',
            "diff --git a/neu.txt b/neu.txt", "new file mode 100644", "index 0000000..1111111", "--- /dev/null", "+++ b/neu.txt", "@@ -0,0 +1,2 @@", "+a\r", "+b\r",
            "diff --git a/weg.txt b/weg.txt", "deleted file mode 100755", "index 1111111..0000000", "--- a/weg.txt", "+++ /dev/null", "@@ -1 +0,0 @@", "-x",
            "diff --git a/alt name.txt b/neu name.txt", "similarity index 90%", "rename from alt name.txt", "rename to neu name.txt", "index 1..2 100644", "--- a/alt name.txt", "+++ b/neu name.txt", "@@ -1 +1 @@", "-a", "+b",
            "diff --git a/run.sh b/run.sh", "old mode 100644", "new mode 100755",
            "diff --git a/bild.png b/bild.png", "index 1111111..2222222 100644", "Binary files a/bild.png and b/bild.png differ",
            "diff --git \"a/tab\\there.txt\" \"b/tab\\there.txt\"", "index 1..2 100644", "--- \"a/tab\\there.txt\"", "+++ \"b/tab\\there.txt\"", "@@ -1 +1 @@", "-a", "+b",
            "");

        var diffs = GitDiffParser.Parse(output);

        Assert.Equal([("neu.txt", FileChangeKind.Added), ("weg.txt", FileChangeKind.Deleted), ("neu name.txt", FileChangeKind.Renamed), ("run.sh", FileChangeKind.Modified),
            ("bild.png", FileChangeKind.Modified), ("tab\there.txt", FileChangeKind.Modified)], diffs.Select(diff => (diff.Path, diff.Kind)));
        Assert.True(diffs[0].Hunks[0].Lines.All(line => line.HasCarriageReturn && line.Text.Length == 1));
        Assert.Equal(("100644", (string?)null), (diffs[0].NewMode, diffs[0].OldMode));
        Assert.Equal("100755", diffs[1].OldMode);
        Assert.Equal("alt name.txt", diffs[2].OldPath);
        Assert.Equal(("100644", "100755"), (diffs[3].OldMode, diffs[3].NewMode));
        Assert.True(diffs[4].IsBinary);
        Assert.Empty(diffs[4].Hunks);
    }

    [Fact]
    public void A_diff_that_is_too_large_is_not_parsed_and_latin1_keeps_every_byte()
    {
        var lines = string.Join('\n', Enumerable.Range(0, GitDiffParser.MaxLines + 10).Select(index => "+" + index));
        var big = Assert.Single(GitDiffParser.Parse($"diff --git a/x b/x\n--- a/x\n+++ b/x\n@@ -0,0 +1,{GitDiffParser.MaxLines + 10} @@\n{lines}\n"));
        Assert.True(big.IsTooLarge);
        Assert.Empty(big.Hunks);

        byte[] latin1 = [.. "diff --git a/x b/x\n--- a/x\n+++ b/x\n@@ -1 +1 @@\n-Gr"u8, 0xFC, 0xDF, .. "e\n+Hallo\n"u8];
        var diff = Assert.Single(GitDiffParser.Parse(latin1));
        Assert.Equal("latin1", diff.TextEncoding);
        Assert.Equal("Gr\u00fc\u00dfe", diff.Hunks[0].Lines[0].Text);
        var patch = GitPatchBuilder.Build(diff, new PatchSelection([0], []), reverse: false)!;
        Assert.Contains((byte)0xFC, GitPatchBuilder.Encode(diff, patch));
    }

    [Fact]
    public void Blame_porcelain_gives_every_line_with_its_commit()
    {
        var output = string.Join('\n',
            $"{Sha1} 1 1 2", "author Anna Berger", "author-mail <anna@example.com>", "author-time 1764576000", "author-tz +0100", "committer Anna Berger", "summary Erster Commit", "filename a.txt", "\teins",
            $"{Sha1} 2 2", "\tzwei\r",
            $"{Sha2} 3 3 1", "author Bob", "author-time 1764662400", "author-tz -0500", "summary Zweiter", "previous 1111 a.txt", "filename a.txt", "\tdrei",
            "");

        var lines = GitParsers.ParseBlame(output);

        Assert.Equal([(1, Sha1, "Anna Berger", "eins"), (2, Sha1, "Anna Berger", "zwei"), (3, Sha2, "Bob", "drei")], lines.Select(line => (line.Number, line.Sha, line.Author, line.Text)));
        Assert.Equal("Zweiter", lines[2].Summary);
        Assert.Equal(TimeSpan.FromHours(-5), lines[2].When.Offset);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1764576000), lines[0].When);
    }

    [Theory]
    [InlineData("Receiving objects:  45% (450/1000), 1.20 MiB | 2.00 MiB/s", "Receiving objects", 45)]
    [InlineData("remote: Counting objects: 100% (12/12), done.", "Counting objects", 100)]
    [InlineData("Resolving deltas:   7% (1/14)", "Resolving deltas", 7)]
    [InlineData("remote: Enumerating objects: 15, done.", "Enumerating objects", null)]
    [InlineData("Cloning into 'x'...", "", null)]
    public void Progress_lines(string line, string phase, int? percent)
    {
        var progress = GitParsers.ParseProgress(line);
        Assert.Equal((phase, percent, line), (progress.Phase, progress.Percent, progress.Line));
    }

    [Fact]
    public void Failures_get_german_messages_and_flags_and_never_show_credentials()
    {
        var auth = GitErrors.ToException(128, "fatal: Authentication failed for 'https://anna:geheim@github.com/a/b.git/'\n", "");
        Assert.True(auth.IsAuthenticationFailure);
        Assert.Equal(GitFailure.Authentication, auth.Failure);
        Assert.DoesNotContain("geheim", auth.Details);
        Assert.Contains("Anmeldung", auth.Message);

        Assert.True(GitErrors.ToException(128, "fatal: could not read Username for 'https://github.com': terminal prompts disabled", "").IsAuthenticationFailure);
        Assert.True(GitErrors.ToException(128, "fatal: unable to access 'https://x/': Could not resolve host: x", "").IsNetworkFailure);
        Assert.True(GitErrors.ToException(128, "ssh: connect to host x port 22: Connection timed out", "").IsNetworkFailure);
        var rejected = GitErrors.ToException(1, " ! [rejected]        main -> main (non-fast-forward)\nerror: failed to push some refs", "");
        Assert.True(rejected.IsRejected);
        Assert.Contains("abgelehnt", rejected.Message);
        Assert.Equal(GitFailure.LocalChangesWouldBeOverwritten,
            GitErrors.ToException(1, "error: Your local changes to the following files would be overwritten by checkout:\n\ta.txt\nPlease commit your changes or stash them before you switch branches.", "").Failure);
        Assert.Equal(GitFailure.NotARepository, GitErrors.ToException(128, "fatal: not a git repository (or any of the parent directories): .git", "").Failure);
        Assert.Equal(GitFailure.NothingToCommit, GitErrors.ToException(1, "", "On branch main\nnothing to commit, working tree clean").Failure);
        var unknown = GitErrors.ToException(2, "hint: x\nfatal: etwas Seltsames", "");
        Assert.Equal((GitFailure.Unknown, 2), (unknown.Failure, unknown.ExitCode));
        Assert.Equal("Git ist mit einem Fehler beendet (Code 2): etwas Seltsames", unknown.Message);
        Assert.Equal("git clone https://***@host/r.git \"a b\"", GitCli.Describe(["clone", "https://user:pw@host/r.git", "a b"]));
    }

    [Fact]
    public void The_version_line_and_the_places_where_git_is_looked_for()
    {
        Assert.Equal(new Version(2, 45, 1), GitLocator.ParseVersion("git version 2.45.1.windows.1"));
        Assert.Equal(new Version(2, 39, 5), GitLocator.ParseVersion("git version 2.39.5 (Apple Git-154)"));
        Assert.Equal(new Version(2, 30), GitLocator.ParseVersion("git version 2.30"));
        Assert.Null(GitLocator.ParseVersion("bash: git: command not found"));
        Assert.True(GitLocator.ParseVersion("git version 2.29.2") < GitLocator.MinimumVersion);

        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(@"D:\Tools\Git", "cmd", "git.exe"), Path.Combine(@"C:\bin", "git.exe"), Path.Combine(@"C:\Program Files", "Git", "cmd", "git.exe"),
            Path.Combine(@"C:\Data", "git", "cmd", "git.exe"),
        };
        var windows = GitLocator.Candidates(@"D:\Tools\Git", @"C:\nothing;C:\bin", windows: true, mac: false, @"C:\Program Files", @"C:\Users\a\AppData\Local",
            Path.Combine(@"C:\Data", "git"), () => false, present.Contains);
        Assert.Equal(["settings", "PATH", "Program Files", "MinGit"], windows.Select(candidate => candidate.Source));

        var macPresent = new HashSet<string> { "/usr/bin/git", "/opt/homebrew/bin/git" };
        var withoutTools = GitLocator.Candidates("", "/usr/bin:/opt/homebrew/bin", windows: false, mac: true, null, null, "/data/git", () => false, macPresent.Contains);
        Assert.Equal(["/opt/homebrew/bin/git"], withoutTools.Select(candidate => candidate.Path)); // the stub of /usr/bin only asks for the tools
        var withTools = GitLocator.Candidates("", "", windows: false, mac: true, null, null, "/data/git", () => true, macPresent.Contains);
        Assert.Equal([("/usr/bin/git", "Xcode"), ("/opt/homebrew/bin/git", "Homebrew")], withTools);

        // PATH is split with the separator of the platform asked about, whatever the host is (':' on macOS, ';' on Windows)
        var fromPath = GitLocator.Candidates("", "/nothing:/opt/tools/bin", windows: false, mac: true, null, null, "/data/git", () => false,
            path => path == Path.Combine("/opt/tools/bin", "git"));
        Assert.Equal([(Path.Combine("/opt/tools/bin", "git"), "PATH")], fromPath);
    }

    [Fact]
    public void Missing_Xcode_tools_are_asked_for_again_until_they_are_installed()
    {
        var previous = GitLocator.XcodeToolsProbe;
        var asked = 0;
        var installed = false;
        GitLocator.XcodeToolsProbe = () =>
        {
            asked++;
            return installed;
        };
        GitLocator.ResetXcodeToolsForTests();
        try
        {
            // before Apple's installer finished: missing – and asked again at the next search ("Erneut suchen" after "Git installieren")
            Assert.False(GitLocator.HasXcodeTools());
            Assert.False(GitLocator.HasXcodeTools());
            installed = true;
            Assert.True(GitLocator.HasXcodeTools());

            // installed is remembered
            Assert.True(GitLocator.HasXcodeTools());
            Assert.Equal(3, asked);
        }
        finally
        {
            GitLocator.XcodeToolsProbe = previous;
            GitLocator.ResetXcodeToolsForTests();
        }
    }

    private const string ReleaseJson = """
        {
          "tag_name": "v2.47.1.windows.1",
          "body": "Changes ...\n\nFilename | SHA-256\n-------- | -------\nGit-2.47.1-64-bit.exe | 0000000000000000000000000000000000000000000000000000000000000000\nMinGit-2.47.1-64-bit.zip | ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789\nMinGit-2.47.1-busybox-64-bit.zip | 1111111111111111111111111111111111111111111111111111111111111111\n",
          "assets": [
            { "name": "Git-2.47.1-64-bit.exe", "size": 1, "browser_download_url": "https://github.com/git-for-windows/git/releases/download/v2.47.1.windows.1/Git-2.47.1-64-bit.exe" },
            { "name": "MinGit-2.47.1-busybox-64-bit.zip", "size": 2, "browser_download_url": "https://github.com/x/MinGit-2.47.1-busybox-64-bit.zip" },
            { "name": "MinGit-2.47.1-64-bit.zip", "size": 37000000, "browser_download_url": "https://github.com/git-for-windows/git/releases/download/v2.47.1.windows.1/MinGit-2.47.1-64-bit.zip" },
            { "name": "MinGit-2.47.1-arm64.zip", "size": 36000000, "digest": "sha256:2222222222222222222222222222222222222222222222222222222222222222", "browser_download_url": "https://github.com/x/MinGit-2.47.1-arm64.zip" },
            { "name": "MinGit-2.47.1-32-bit.zip", "size": 3, "browser_download_url": "https://github.com/x/MinGit-2.47.1-32-bit.zip" }
          ]
        }
        """;

    [Fact]
    public void The_mingit_release_is_picked_with_its_hash_and_refused_without_one()
    {
        var x64 = MinGitInstaller.PickRelease(ReleaseJson, Architecture.X64);
        Assert.Equal(("2.47.1", "MinGit-2.47.1-64-bit.zip", "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", 37000000L), (x64.Version, x64.AssetName, x64.Sha256, x64.Size));
        Assert.StartsWith("https://github.com/git-for-windows/", x64.DownloadUrl);

        var arm = MinGitInstaller.PickRelease(ReleaseJson, Architecture.Arm64); // not in the table: the digest of the API
        Assert.Equal(("MinGit-2.47.1-arm64.zip", new string('2', 64)), (arm.AssetName, arm.Sha256));

        var withoutHash = ReleaseJson.Replace("MinGit-2.47.1-64-bit.zip | ABCDEF", "Other.zip | ABCDEF");
        Assert.Contains("Prüfsumme", Assert.Throws<BusinessException>(() => MinGitInstaller.PickRelease(withoutHash, Architecture.X64)).Message);
        Assert.Throws<BusinessException>(() => MinGitInstaller.PickRelease("""{"body":"","assets":[]}""", Architecture.X64));
    }

    [Fact]
    public void Partial_patches_keep_unselected_removals_as_context_forward_and_unselected_additions_reverse()
    {
        var diff = Assert.Single(GitDiffParser.Parse(string.Join('\n', "diff --git a/a.txt b/a.txt", "index 1..2 100644", "--- a/a.txt", "+++ b/a.txt",
            "@@ -1,4 +1,4 @@", " eins", "-zwei", "-drei", "+ZWEI", "+DREI", " vier",
            "@@ -10,2 +10,3 @@", " zehn", "+neu", " elf", "")));

        var forward = GitPatchBuilder.Build(diff, new PatchSelection([], [(0, 1), (0, 3)]), reverse: false);
        Assert.Equal("diff --git a/a.txt b/a.txt\nindex 1..2 100644\n--- a/a.txt\n+++ b/a.txt\n@@ -1,4 +1,4 @@\n eins\n-zwei\n drei\n+ZWEI\n vier\n", forward);

        var reverse = GitPatchBuilder.Build(diff, new PatchSelection([1], [(0, 3)]), reverse: true);
        Assert.Equal("diff --git a/a.txt b/a.txt\nindex 1..2 100644\n--- a/a.txt\n+++ b/a.txt\n@@ -1,3 +1,4 @@\n eins\n+ZWEI\n DREI\n vier\n@@ -9,2 +10,3 @@\n zehn\n+neu\n elf\n", reverse);

        Assert.Null(GitPatchBuilder.Build(diff, new PatchSelection([], [(0, 0)]), reverse: false)); // a context line changes nothing

        var added = Assert.Single(GitDiffParser.Parse("diff --git a/n.txt b/n.txt\nnew file mode 100644\nindex 0000000..1\n--- /dev/null\n+++ b/n.txt\n@@ -0,0 +1,2 @@\n+a\n+b\n"));
        var keepNew = GitPatchBuilder.Build(added, new PatchSelection([], [(0, 0)]), reverse: false);
        Assert.Equal("diff --git a/n.txt b/n.txt\nnew file mode 100644\nindex 0000000..1\n--- /dev/null\n+++ b/n.txt\n@@ -0,0 +1,1 @@\n+a\n", keepNew);
        var becomesChange = GitPatchBuilder.Build(added, new PatchSelection([], [(0, 0)]), reverse: true);
        Assert.Equal("diff --git a/n.txt b/n.txt\n--- a/n.txt\n+++ b/n.txt\n@@ -1,1 +1,2 @@\n+a\n b\n", becomesChange);
    }

    [Fact]
    public void The_todo_of_an_interactive_rebase_and_the_sequence_editor_mode()
    {
        var messages = new List<string>();
        var todo = InteractiveRebase.BuildTodo(
        [
            new RebaseStep(RebaseAction.Pick, "aaaa111", "Eins"),
            new RebaseStep(RebaseAction.Squash, "bbbb222", "Zwei", "Eins und zwei"),
            new RebaseStep(RebaseAction.Fixup, "cccc333", "Drei"),
            new RebaseStep(RebaseAction.Reword, "dddd444", "Vier", "Vier – neu"),
            new RebaseStep(RebaseAction.Edit, "eeee555", "Fünf"),
            new RebaseStep(RebaseAction.Drop, "ffff666", "Sechs"),
        ], message =>
        {
            messages.Add(message);
            return $"/tmp/m{messages.Count}.txt";
        }, "/usr/bin/git");

        Assert.Equal(
            "exec '/usr/bin/git' rev-parse HEAD > '/tmp/m1.txt.head'\npick aaaa111 Eins\nsquash bbbb222 Zwei\nfixup cccc333 Drei\n" +
            "exec read before < '/tmp/m1.txt.head'; test \"$('/usr/bin/git' rev-parse HEAD)\" = \"$before\" || '/usr/bin/git' commit --amend --only --allow-empty -F '/tmp/m1.txt'\n" +
            "exec '/usr/bin/git' rev-parse HEAD > '/tmp/m2.txt.head'\npick dddd444 Vier\n" +
            "exec read before < '/tmp/m2.txt.head'; test \"$('/usr/bin/git' rev-parse HEAD)\" = \"$before\" || '/usr/bin/git' commit --amend --only --allow-empty -F '/tmp/m2.txt'\n" +
            "edit eeee555 Fünf\ndrop ffff666 Sechs\n", todo);
        Assert.Equal(["Eins und zwei", "Vier – neu"], messages);
        Assert.Equal("'C:/Program Files/it'\\''s/plan.todo'", InteractiveRebase.ShellQuote(@"C:\Program Files\it's\plan.todo"));
        Assert.Equal("cp '/x/plan.todo'", InteractiveRebase.SequenceEditorCommand("/x/plan.todo")); // the test host is not ThixGit

        var range = new[] { "aaaa1111", "bbbb2222" };
        InteractiveRebase.Validate([new RebaseStep(RebaseAction.Pick, "bbbb2222", "b"), new RebaseStep(RebaseAction.Pick, "aaaa", "a")], range);
        Assert.Throws<BusinessException>(() => InteractiveRebase.Validate([new RebaseStep(RebaseAction.Pick, "aaaa1111", "a")], range));
        Assert.Throws<BusinessException>(() => InteractiveRebase.Validate([new RebaseStep(RebaseAction.Squash, "aaaa1111", "a"), new RebaseStep(RebaseAction.Pick, "bbbb2222", "b")], range));
        Assert.Throws<BusinessException>(() => InteractiveRebase.Validate([new RebaseStep(RebaseAction.Pick, "aaaa1111", "a"), new RebaseStep(RebaseAction.Pick, "cccc3333", "c")], range));

        var folder = Path.Combine(Path.GetTempPath(), "thixgit-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var plan = Path.Combine(folder, "plan.todo");
            var target = Path.Combine(folder, "git-rebase-todo");
            File.WriteAllText(plan, "pick 1 a\n");
            File.WriteAllText(target, "pick 2 b\n");
            Assert.Equal(0, InteractiveRebase.RunSequenceEditor([InteractiveRebase.SequenceEditorArgument, plan, target]));
            Assert.Equal("pick 1 a\n", File.ReadAllText(target));
            Assert.Equal(2, InteractiveRebase.RunSequenceEditor([InteractiveRebase.SequenceEditorArgument]));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("https://github.com/a/b.git", true)]
    [InlineData("http://server:8080/r", true)]
    [InlineData("ssh://git@host:2222/r.git", true)]
    [InlineData("git@github.com:a/b.git", true)]
    [InlineData("file:///C:/repos/x.git", true)]
    [InlineData("", false)]
    [InlineData("--upload-pack=evil", false)]
    [InlineData("https://host/a b", false)]
    [InlineData("nur-text", false)]
    public void Remote_addresses_are_checked(string url, bool valid)
    {
        if (valid)
        {
            Assert.Equal(url, GitService.ValidateRemoteUrl(url));
            return;
        }

        Assert.Equal("url", Assert.Throws<BusinessException>(() => GitService.ValidateRemoteUrl(url)).Field);
    }
}
