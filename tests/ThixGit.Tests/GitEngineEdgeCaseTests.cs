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
