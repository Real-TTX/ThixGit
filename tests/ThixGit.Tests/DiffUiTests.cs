using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using ThixGit.Controls;
using ThixGit.Core.Business;
using ThixGit.Core.Git;
using ThixGit.Dialogs;
using ThixGit.Views;

namespace ThixGit.Tests;

/// <summary>
/// The diff, blame, file history, conflict editor and interactive rebase headless with Skia: selecting lines with the pointer gives the right
/// PatchSelection, staging / unstaging / discarding a selection through the DiffPane changes the index and the files of a real repository, the
/// side-by-side rows line up, the conflict editor resolves and saves, the rebase dialog builds the steps git gets.
/// </summary>
public sealed class DiffUiTests
{
    private static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXGIT_SCREENSHOTS");

    // ---- DiffView: rows and selection ---------------------------------------------------------------------------------

    /// <summary>Two hunks: a change of two lines into two (with context), and one added line.</summary>
    private static FileDiff SampleDiff() => new()
    {
        Path = "src/a.txt",
        Kind = FileChangeKind.Modified,
        Hunks =
        [
            new DiffHunk(1, 4, 1, 4, "@@ -1,4 +1,4 @@",
            [
                new DiffLine(DiffLineKind.Context, "a", 1, 1),
                new DiffLine(DiffLineKind.Removed, "b", 2, null),
                new DiffLine(DiffLineKind.Removed, "c", 3, null),
                new DiffLine(DiffLineKind.Added, "B", null, 2),
                new DiffLine(DiffLineKind.Added, "C", null, 3),
                new DiffLine(DiffLineKind.Context, "d", 4, 4),
            ]),
            new DiffHunk(20, 2, 20, 3, "@@ -20,2 +20,3 @@ void Main()",
            [
                new DiffLine(DiffLineKind.Context, "x", 20, 20),
                new DiffLine(DiffLineKind.Added, "y", null, 21),
                new DiffLine(DiffLineKind.Context, "z", 21, 22),
            ]),
        ],
    };

    [AvaloniaFact]
    public void Clicking_dragging_and_shift_clicking_lines_gives_the_right_patch_selection()
    {
        var view = new DiffView { Diff = SampleDiff(), Actions = DiffActions.Stage | DiffActions.Discard };
        var window = Show(view, 900, 500);
        // unified rows: 0 header, 1..6 hunk 0, 7 header, 8..10 hunk 1
        Assert.Equal(11, view.Rows.Count);

        window.MouseDown(RowPoint(view, 2), MouseButton.Left);
        window.MouseUp(RowPoint(view, 2), MouseButton.Left);
        Assert.Equal([(0, 1)], view.SelectedPatch!.Lines);

        window.MouseDown(RowPoint(view, 4), MouseButton.Left, RawInputModifiers.Shift);
        window.MouseUp(RowPoint(view, 4), MouseButton.Left, RawInputModifiers.Shift);
        Assert.Equal([(0, 1), (0, 2), (0, 3)], view.SelectedPatch!.Lines);
        Assert.Empty(view.SelectedPatch.Hunks);

        // a drag from "c" to the context line "d": the context line is selected but is no change
        window.MouseDown(RowPoint(view, 3), MouseButton.Left);
        window.MouseMove(RowPoint(view, 5), RawInputModifiers.LeftMouseButton);
        window.MouseMove(RowPoint(view, 6), RawInputModifiers.LeftMouseButton);
        window.MouseUp(RowPoint(view, 6), MouseButton.Left);
        Assert.Equal([(0, 2), (0, 3), (0, 4)], view.SelectedPatch!.Lines);

        // Ctrl/Cmd adds a line of the other hunk
        window.MouseDown(RowPoint(view, 9), MouseButton.Left, CommandModifier);
        window.MouseUp(RowPoint(view, 9), MouseButton.Left, CommandModifier);
        Assert.Equal([(0, 2), (0, 3), (0, 4), (1, 1)], view.SelectedPatch!.Lines);
        Assert.Equal("c" + Environment.NewLine + "B" + Environment.NewLine + "C" + Environment.NewLine + "d" + Environment.NewLine + "y", view.SelectedText);

        // only a context line: nothing to stage
        window.MouseDown(RowPoint(view, 1), MouseButton.Left);
        window.MouseUp(RowPoint(view, 1), MouseButton.Left);
        Assert.Null(view.SelectedPatch);
        window.Close();
    }

    [AvaloniaFact]
    public void The_hunk_buttons_raise_the_hunk_or_the_selection()
    {
        var view = new DiffView { Diff = SampleDiff(), Actions = DiffActions.Stage | DiffActions.Discard };
        var window = Show(view, 900, 500);
        var staged = new List<PatchSelection>();
        var discarded = new List<PatchSelection>();
        view.StageRequested += (_, selection) => staged.Add(selection);
        view.DiscardRequested += (_, selection) => discarded.Add(selection);
        Assert.Null(view.ButtonBounds(0, DiffActions.Unstage));

        Click(window, view, view.ButtonBounds(1, DiffActions.Stage)!.Value);
        Assert.Equal([1], staged.Single().Hunks);
        Assert.Empty(staged.Single().Lines);

        view.SelectLines(0, 1, 3);
        Settle(window);
        Assert.True(view.ButtonIsForSelection(0, DiffActions.Discard));
        Assert.False(view.ButtonIsForSelection(1, DiffActions.Discard));
        Click(window, view, view.ButtonBounds(0, DiffActions.Discard)!.Value);
        Assert.Equal([(0, 1), (0, 2), (0, 3)], discarded.Single().Lines);
        window.Close();
    }

    [AvaloniaFact]
    public void Side_by_side_puts_a_removed_line_next_to_the_line_that_replaced_it()
    {
        var diff = new FileDiff
        {
            Path = "a.txt",
            Kind = FileChangeKind.Modified,
            Hunks =
            [
                new DiffHunk(1, 5, 1, 4, "@@ -1,5 +1,4 @@",
                [
                    new DiffLine(DiffLineKind.Context, "eins", 1, 1),
                    new DiffLine(DiffLineKind.Removed, "zwei", 2, null),
                    new DiffLine(DiffLineKind.Removed, "drei", 3, null),
                    new DiffLine(DiffLineKind.Removed, "vier", 4, null),
                    new DiffLine(DiffLineKind.Added, "ZWEI", null, 2),
                    new DiffLine(DiffLineKind.Added, "DREI", null, 3),
                    new DiffLine(DiffLineKind.Context, "fünf", 5, 4),
                ]),
                new DiffHunk(9, 1, 8, 2, "@@ -9 +8,2 @@",
                [
                    new DiffLine(DiffLineKind.Removed, "ende", 9, null),
                    new DiffLine(DiffLineKind.NoNewlineAtEnd, "\\ No newline at end of file", null, null),
                    new DiffLine(DiffLineKind.Added, "ende", null, 8),
                    new DiffLine(DiffLineKind.Added, "neu", null, 9),
                ]),
            ],
        };

        var rows = DiffRows.Build(diff, DiffLayout.SideBySide);
        Assert.Equal(
        [
            new DiffRow(DiffRowKind.HunkHeader, 0, -1, -1),
            new DiffRow(DiffRowKind.Line, 0, 0, 0),
            new DiffRow(DiffRowKind.Line, 0, 1, 4),
            new DiffRow(DiffRowKind.Line, 0, 2, 5),
            new DiffRow(DiffRowKind.Line, 0, 3, -1),
            new DiffRow(DiffRowKind.Line, 0, 6, 6),
            new DiffRow(DiffRowKind.HunkHeader, 1, -1, -1),
            new DiffRow(DiffRowKind.Line, 1, 0, 2),
            new DiffRow(DiffRowKind.Line, 1, -1, 3),
            new DiffRow(DiffRowKind.Line, 1, 1, -1),
        ], rows);

        // every line once, the old side only context/removed with rising numbers, the new side only context/added
        foreach (var hunk in Enumerable.Range(0, diff.Hunks.Count))
        {
            var lines = rows.Where(row => row.Hunk == hunk && row.Kind == DiffRowKind.Line).SelectMany(row => row.Lines()).Order();
            Assert.Equal(Enumerable.Range(0, diff.Hunks[hunk].Lines.Count), lines);
        }

        Assert.All(rows.Where(row => row.Kind == DiffRowKind.Line && row.Left >= 0 && row.Right != row.Left), row =>
            Assert.NotEqual(DiffLineKind.Added, diff.Hunks[row.Hunk].Lines[row.Left].Kind));
        Assert.All(rows.Where(row => row.Kind == DiffRowKind.Line && row.Right >= 0 && row.Right != row.Left), row =>
            Assert.NotEqual(DiffLineKind.Removed, diff.Hunks[row.Hunk].Lines[row.Right].Kind));
        var oldNumbers = rows.Where(row => row.Left >= 0).Select(row => diff.Hunks[row.Hunk].Lines[row.Left].OldNumber).OfType<int>().ToList();
        Assert.Equal(oldNumbers.Order(), oldNumbers);

        // a selection in the split layout takes both sides of a row and survives a switch of the layout
        var view = new DiffView { Diff = diff, Layout = DiffLayout.SideBySide };
        var window = Show(view, 1000, 400);
        window.MouseDown(RowPoint(view, 2, x: 700), MouseButton.Left);
        window.MouseUp(RowPoint(view, 2, x: 700), MouseButton.Left);
        Assert.Equal([(0, 1), (0, 4)], view.SelectedPatch!.Lines);
        Assert.Equal("ZWEI", view.SelectedText);
        view.Layout = DiffLayout.Unified;
        Assert.Equal([(0, 1), (0, 4)], view.SelectedPatch!.Lines);
        window.Close();
    }

    [Fact]
    public void Changed_words_are_marked_and_unrelated_lines_are_not()
    {
        var (old, @new) = DiffRows.Compare("    private readonly string _name;", "    private readonly string _displayName;");
        Assert.Equal([(28, 5)], old);
        Assert.Equal([(28, 12)], @new);
        var (left, right) = DiffRows.Compare("return a + b;", "var total = Compute(x, y, z) * factor;");
        Assert.Empty(left);
        Assert.Empty(right);
        var (expanded, map) = TabExpansion.Expand("ab\tc", 4);
        Assert.Equal("ab  c", expanded);
        Assert.Equal([0, 1, 2, 4, 5], map!);
    }

    [AvaloniaFact]
    public void Two_diff_views_in_one_window_keep_their_own_selection_and_paint_in_light_and_dark()
    {
        try
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var left = new DiffView { Diff = SampleDiff(), Actions = DiffActions.Stage };
                var right = new DiffView { Diff = SampleDiff(), Layout = DiffLayout.SideBySide, Actions = DiffActions.Unstage };
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
                Grid.SetColumn(right, 1);
                grid.Children.Add(left);
                grid.Children.Add(right);
                var window = Show(grid, 1600, 420);
                left.SelectLines(0, 1, 2);
                right.SelectLines(1, 1, 1);
                Settle(window);
                Save(window, $"diff-views-{theme}");
                Assert.Equal([(0, 1), (0, 2)], left.SelectedPatch!.Lines);
                Assert.Equal([(1, 1)], right.SelectedPatch!.Lines);
                Assert.Equal(11, left.RenderedRowCount);
                Assert.NotNull(right.ButtonBounds(0, DiffActions.Unstage));
                Assert.Null(right.ButtonBounds(0, DiffActions.Stage));
                window.Close();
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = null;
        }
    }

    // ---- DiffPane against real git ------------------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task Staging_a_selected_line_through_the_pane_changes_the_index_and_unstaging_and_discarding_work_too()
    {
        using var repo = await NewRepoAsync();
        await CommitAsync(repo, "Zahlen", ("zahlen.txt", "eins\nzwei\ndrei\nvier\nfünf\nsechs\nsieben\nacht\nneun\nzehn\n"));
        repo.Write("zahlen.txt", "eins\nZWEI\ndrei\nvier\nfünf\nsechs\nsieben\nacht\nneun\nZEHN\n");
        var pane = new DiffPane(repo.Root);
        var window = Show(pane, 1100, 700);
        await pane.ShowAsync(new DiffRequest(DiffSource.WorkingTree, "zahlen.txt"), DiffActions.Stage | DiffActions.Discard);
        Settle(window);
        var view = pane.DiffView;
        Assert.Equal(DiffPaneMode.Diff, pane.Mode);
        Assert.Equal(2, view.Diff!.Hunks.Count);

        // select "zwei" → "ZWEI" in the first hunk and click "Auswahl stagen"
        var first = view.Diff.Hunks[0].Lines;
        view.SelectLines(0, IndexOf(first, DiffLineKind.Removed, "zwei"), IndexOf(first, DiffLineKind.Added, "ZWEI"));
        Settle(window);
        Assert.Equal(2, view.SelectedChangeCount);
        Click(window, view, view.ButtonBounds(0, DiffActions.Stage)!.Value);
        await WaitUntilAsync(async () => pane.MessageText is not null || (await GitAsync(repo, "diff", "--cached")).Contains("+ZWEI", StringComparison.Ordinal));
        Assert.Null(pane.MessageText);
        var cached = await GitAsync(repo, "diff", "--cached");
        Assert.Contains("-zwei", cached);
        Assert.DoesNotContain("ZEHN", cached);
        await WaitUntil(() => view.Diff?.Hunks.Count == 1);
        Assert.DoesNotContain(view.Diff!.Hunks.SelectMany(item => item.Lines), line => line.Text == "ZWEI");

        // the index diff: unstage the hunk again
        await pane.ShowAsync(new DiffRequest(DiffSource.Index, "zahlen.txt"), DiffActions.Unstage);
        Settle(window);
        Click(window, view, view.ButtonBounds(0, DiffActions.Unstage)!.Value);
        await WaitUntilAsync(async () => (await GitAsync(repo, "diff", "--cached")).Trim().Length == 0);
        await WaitUntil(() => pane.MessageText is not null);
        Assert.Equal("Von dieser Datei ist nichts mehr gestagt.", pane.MessageText);

        // discard the last hunk: asked first – no keeps the file, yes throws the change away
        await pane.ShowAsync(new DiffRequest(DiffSource.WorkingTree, "zahlen.txt"), DiffActions.Stage | DiffActions.Discard);
        Settle(window);
        var asked = new List<string>();
        pane.ConfirmDiscardForTests = question =>
        {
            asked.Add(question);
            return Task.FromResult(asked.Count > 1);
        };
        var last = view.Diff!.Hunks.Count - 1;
        await pane.ApplyAsync(DiffActions.Discard, new PatchSelection([last], []));
        Assert.Contains("ZEHN", repo.Read("zahlen.txt"));
        Click(window, view, view.ButtonBounds(last, DiffActions.Discard)!.Value);
        await WaitUntil(() => !repo.Read("zahlen.txt").Contains("ZEHN", StringComparison.Ordinal));
        Assert.Equal(2, asked.Count);
        Assert.Contains("zahlen.txt", asked[0]);
        Assert.Equal("eins\nZWEI\ndrei\nvier\nfünf\nsechs\nsieben\nacht\nneun\nzehn\n", repo.Read("zahlen.txt"));
        Save(window, "diff-pane");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ignoring_white_space_turns_partial_staging_off_and_errors_show_in_the_pane()
    {
        using var repo = await NewRepoAsync();
        await CommitAsync(repo, "Text", ("text.txt", "a\nb\n"));
        repo.Write("text.txt", "a \nb\nc\n");
        var pane = new DiffPane(repo.Root);
        var window = Show(pane, 1000, 600);
        await pane.ShowAsync(new DiffRequest(DiffSource.WorkingTree, "text.txt", IgnoreWhitespace: true), DiffActions.Stage);
        Settle(window);
        Assert.Equal(DiffActions.None, pane.DiffView.Actions);
        Assert.Contains("Leerzeichen", pane.MessageText);
        Assert.True(pane.Request!.IgnoreWhitespace);

        await pane.ShowAsync(new DiffRequest(DiffSource.WorkingTree, "fehlt/nicht-da.txt"), DiffActions.Stage);
        Settle(window);
        Assert.Equal(DiffPaneMode.Diff, pane.Mode);
        Assert.True(pane.DiffView.Diff is null || pane.DiffView.Diff.Hunks.Count == 0);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Blame_and_history_show_the_commits_of_the_file_and_pick_one()
    {
        using var repo = await NewRepoAsync();
        var first = await CommitAsync(repo, "Anfang", ("notiz.txt", "eins\nzwei\n"));
        var second = await CommitAsync(repo, "Mehr", ("notiz.txt", "eins\nzwei\ndrei\n"));
        await CommitAsync(repo, "Anderes", ("anderes.txt", "x\n"));
        var pane = new DiffPane(repo.Root);
        var window = Show(pane, 1100, 600);
        var picked = new List<string>();
        pane.CommitActivated += (_, sha) => picked.Add(sha);

        await pane.ShowBlameAsync("notiz.txt", null);
        Settle(window);
        Assert.Equal(DiffPaneMode.Blame, pane.Mode);
        Assert.Equal(3, pane.BlameView.Lines.Count);
        Assert.Equal(2, pane.BlameView.BlockCount);
        pane.BlameView.Activate(2);
        Assert.Equal([second], picked);

        await pane.ShowHistoryAsync("notiz.txt");
        Settle(window);
        Assert.Equal(DiffPaneMode.History, pane.Mode);
        Assert.Equal([second, first], pane.HistoryView.Commits.Select(commit => commit.Sha));
        Assert.Equal(second, pane.HistoryView.SelectedSha);
        await WaitUntil(() => pane.HistoryView.DiffView.Diff is not null);
        Assert.Contains(pane.HistoryView.DiffView.Diff!.Hunks.SelectMany(hunk => hunk.Lines), line => line is { Kind: DiffLineKind.Added, Text: "drei" });
        await pane.HistoryView.SelectAsync(first);
        Assert.Equal(FileChangeKind.Added, pane.HistoryView.DiffView.Diff!.Kind);
        Save(window, "file-history");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_history_load_that_ends_late_never_replaces_the_newer_one()
    {
        using var repo = await NewRepoAsync();
        for (var index = 0; index < 12; index++)
        {
            await CommitAsync(repo, $"A {index}", ("a.txt", $"{index}\n"));
        }

        var onlyB = await CommitAsync(repo, "B", ("b.txt", "b\n"));
        var history = new FileHistoryView(repo.Root);
        var window = Show(history, 1100, 600);

        // a.txt first (slow), b.txt right after: whatever ends last, b.txt stays – the older load says it was dropped
        var slow = history.LoadAsync("a.txt");
        var fast = history.LoadAsync("b.txt");
        Assert.True(await fast);
        Assert.False(await slow);
        Assert.Equal("b.txt", history.Path);
        Assert.Equal([onlyB], history.Commits.Select(commit => commit.Sha));

        // the pane: a history replaced by another before it came is not shown, nor its count
        var pane = new DiffPane(repo.Root);
        window.Content = pane;
        var first = pane.ShowHistoryAsync("a.txt");
        var second = pane.ShowHistoryAsync("b.txt");
        await Task.WhenAll(first, second);
        Settle(window);
        Assert.Equal("b.txt", pane.HistoryView.Path);
        Assert.Equal([onlyB], pane.HistoryView.Commits.Select(commit => commit.Sha));
        Assert.Null(pane.MessageText);
        window.Close();
    }

    // ---- conflict editor ----------------------------------------------------------------------------------------------

    /// <summary>A merge of "feature" into main that conflicts in two places of konflikt.txt.</summary>
    private static async Task<TestRepo> ConflictAsync()
    {
        var repo = await NewRepoAsync();
        await CommitAsync(repo, "Basis", ("konflikt.txt", "a\nb\nc\nd\ne\nf\ng\nh\n"));
        await GitAsync(repo, "checkout", "-q", "-b", "feature");
        await CommitAsync(repo, "Feature", ("konflikt.txt", "a\nB-feature\nc\nd\ne\nf\nG-feature\nh\n"));
        await GitAsync(repo, "checkout", "-q", "main");
        await CommitAsync(repo, "Main", ("konflikt.txt", "a\nB-main\nc\nd\ne\nf\nG-main\nh\n"));
        var result = await GitService.MergeAsync(repo.Root, new MergeRequest("feature"));
        Assert.True(result.HasConflicts);
        return repo;
    }

    [AvaloniaFact]
    public async Task The_conflict_editor_resolves_the_regions_saves_and_marks_the_file_resolved()
    {
        using var repo = await ConflictAsync();
        var window = ConflictEditorDialog.Create(repo.Root, "konflikt.txt");
        await window.LoadAsync();
        window.Show();
        Settle(window);
        Assert.False(window.IsSideOnly);
        Assert.Equal(2, window.Regions.Count);
        Assert.Equal(["B-main"], window.Regions[0].Ours);
        Assert.Equal(["B-feature"], window.Regions[0].Theirs);
        Assert.False(window.CanSave);
        Assert.Equal(0, window.CurrentRegion);

        window.Choose(0, ConflictChoice.Theirs);
        Settle(window);
        Assert.False(window.CanSave);
        Assert.Equal(1, window.NextConflict());
        window.Choose(1, ConflictChoice.OursThenTheirs);
        Settle(window);
        Assert.True(window.CanSave);
        Assert.False(window.IsEditedByHand);
        Assert.Equal("a\nB-feature\nc\nd\ne\nf\nG-main\nG-feature\nh\n", window.ResultText);
        Assert.Equal(-1, window.NextConflict());
        Save(window, "conflict-editor");

        await window.SaveAsync();
        Assert.True(window.Resolved);
        Assert.Empty((await StatusAsync(repo)).Conflicted);
        Assert.Equal("a\nB-feature\nc\nd\ne\nf\nG-main\nG-feature\nh\n", repo.Read("konflikt.txt"));
        Assert.Contains((await StatusAsync(repo)).Staged, change => change.Path == "konflikt.txt");
    }

    [AvaloniaFact]
    public async Task A_result_edited_by_hand_can_be_saved_once_its_markers_are_gone()
    {
        using var repo = await ConflictAsync();
        var window = ConflictEditorDialog.Create(repo.Root, "konflikt.txt");
        await window.LoadAsync();
        window.Show();
        window.ChooseAll(ConflictChoice.Ours);
        Settle(window);
        Assert.Equal("a\nB-main\nc\nd\ne\nf\nG-main\nh\n", window.ResultText);

        window.Choose(1, ConflictChoice.Unresolved);
        Settle(window);
        Assert.False(window.CanSave);
        window.ResultText = window.ResultText.Replace("<<<<<<<", "<<<", StringComparison.Ordinal);
        Settle(window);
        Assert.True(window.IsEditedByHand);
        window.ResultText = "von Hand gelöst\n";
        Settle(window);
        Assert.True(window.CanSave);
        await window.SaveAsync();
        Assert.Empty((await StatusAsync(repo)).Conflicted);
        Assert.Equal("von Hand gelöst\n", repo.Read("konflikt.txt"));
    }

    [AvaloniaFact]
    public async Task Closing_the_conflict_editor_with_choices_made_asks_first()
    {
        using var repo = await ConflictAsync();
        var window = ConflictEditorDialog.Create(repo.Root, "konflikt.txt");
        await window.LoadAsync();
        window.Show();
        Settle(window);
        var questions = 0;
        var answer = false;
        window.ConfirmDiscard = () =>
        {
            questions++;
            return Task.FromResult(answer);
        };

        // with a choice Abbrechen asks first, and "no" keeps the work
        window.Choose(0, ConflictChoice.Theirs);
        Settle(window);
        Assert.True(window.HasUnsavedWork);
        Assert.False(await window.CancelAsync());
        Assert.Equal(1, questions);
        Assert.True(window.IsVisible);
        Assert.Equal(ConflictChoice.Theirs, window.Choices[0]);

        // a close in code never asks (the snapshots, the self test, after saving); the window's X goes the way of Abbrechen
        window.Close();
        Settle(window);
        Assert.False(window.IsVisible);
        Assert.Equal(1, questions);

        var again = ConflictEditorDialog.Create(repo.Root, "konflikt.txt");
        await again.LoadAsync();
        again.Show();
        Settle(again);
        again.ConfirmDiscard = () =>
        {
            questions++;
            return Task.FromResult(true);
        };
        Assert.False(again.HasUnsavedWork);
        again.ResultText = again.ResultText.Replace("B-main", "B-von-Hand", StringComparison.Ordinal);
        Settle(again);
        Assert.True(again.HasUnsavedWork);
        Assert.True(await again.CancelAsync());
        Settle(again);
        Assert.Equal(2, questions);
        Assert.False(again.IsVisible);
        Assert.Contains("<<<<<<<", repo.Read("konflikt.txt")); // nothing was saved
    }

    [AvaloniaFact]
    public async Task A_delete_modify_conflict_offers_only_the_sides()
    {
        using var repo = await NewRepoAsync();
        await CommitAsync(repo, "Basis", ("weg.txt", "a\n"));
        await GitAsync(repo, "checkout", "-q", "-b", "feature");
        await GitAsync(repo, "rm", "-q", "weg.txt");
        await CommitAsync(repo, "Gelöscht");
        await GitAsync(repo, "checkout", "-q", "main");
        await CommitAsync(repo, "Geändert", ("weg.txt", "a\nb\n"));
        Assert.True((await GitService.MergeAsync(repo.Root, new MergeRequest("feature"))).HasConflicts);

        var window = ConflictEditorDialog.Create(repo.Root, "weg.txt");
        await window.LoadAsync();
        window.Show();
        Settle(window);
        Assert.True(window.IsSideOnly);
        Save(window, "conflict-side-only");
        await window.ResolveWithAsync(ConflictSide.Ours);
        Assert.True(window.Resolved);
        Assert.Empty((await StatusAsync(repo)).Conflicted);
        Assert.Equal("a\nb\n", repo.Read("weg.txt"));
    }

    // ---- interactive rebase -------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public async Task The_rebase_dialog_builds_the_steps_and_starts_the_rebase()
    {
        using var repo = await NewRepoAsync();
        var start = await CommitAsync(repo, "Basis", ("basis.txt", "b\n"));
        var shas = await Task.Run(() => new[] { "A", "B", "C", "D" }.Select(name => repo.Commit($"Commit {name}", ($"{name}.txt", $"{name}\n"))).ToList());
        var window = InteractiveRebaseDialog.Create(repo.Root, start);
        await window.LoadAsync();
        window.Show();
        Settle(window);
        Assert.Equal(shas, window.Rows.Select(row => row.Sha));

        // D up to the second place, B reworded, C squashed into B, A dropped
        window.Move(3, 1);
        Assert.Equal([shas[0], shas[3], shas[1], shas[2]], window.Rows.Select(row => row.Sha));
        await window.SetActionAsync(2, RebaseAction.Reword);
        Assert.Equal("Commit B", window.Rows[2].Message);
        window.SetMessage(2, "B neu formuliert");
        await window.SetActionAsync(3, RebaseAction.Squash);
        Assert.Equal("Commit B\n\nCommit C", window.Rows[3].Message);
        await window.SetActionAsync(0, RebaseAction.Drop);
        Settle(window);
        Save(window, "interactive-rebase");

        var steps = window.BuildSteps();
        Assert.Equal(
        [
            new RebaseStep(RebaseAction.Drop, shas[0], "Commit A"),
            new RebaseStep(RebaseAction.Pick, shas[3], "Commit D"),
            new RebaseStep(RebaseAction.Reword, shas[1], "Commit B", "B neu formuliert"),
            new RebaseStep(RebaseAction.Squash, shas[2], "Commit C"),
        ], steps);

        await window.StartAsync();
        Assert.True(window.Started);
        var log = await GitService.LogAsync(repo.Root, new LogQuery { AllRefs = false, Count = 3 });
        Assert.Equal(["B neu formuliert", "Commit D", "Basis"], log.Select(commit => commit.Subject));
        Assert.False(repo.Exists("A.txt"));
        Assert.True(repo.Exists("C.txt"));
    }

    [AvaloniaFact]
    public async Task The_rebase_dialog_shows_why_git_refuses()
    {
        using var repo = await NewRepoAsync();
        var start = await CommitAsync(repo, "Basis", ("basis.txt", "b\n"));
        await CommitAsync(repo, "Commit A", ("A.txt", "A\n"));
        await CommitAsync(repo, "Commit B", ("B.txt", "B\n"));
        var window = InteractiveRebaseDialog.Create(repo.Root, start);
        await window.LoadAsync();
        window.Show();
        await window.SetActionAsync(0, RebaseAction.Squash);
        await window.StartAsync();
        Assert.False(window.Started);
        Assert.NotNull(window.MessageText);
        window.Close();
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static int IndexOf(IReadOnlyList<DiffLine> lines, DiffLineKind kind, string text) =>
        lines.Select((line, index) => (line, index)).First(item => item.line.Kind == kind && item.line.Text == text).index;

    /// <summary>The middle of a row of a diff view that fills the window (control = window coordinates).</summary>
    private static Point RowPoint(DiffView view, int row, double x = 300) =>
        new(x, view.RowTop(row) - view.VerticalOffset + (view.Rows[row].Kind == DiffRowKind.HunkHeader ? DiffView.HunkHeaderHeight : DiffView.RowHeight) / 2);

    /// <summary>Clicks the middle of a rectangle of <paramref name="control"/> (its own coordinates).</summary>
    private static void Click(Window window, Control control, Rect bounds)
    {
        var point = control.TranslatePoint(bounds.Center, window) ?? bounds.Center;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle(window);
    }

    private static Window Show(Control content, double width, double height)
    {
        var window = new Window { Width = width, Height = height, Content = content };
        window.Show();
        Settle(window);
        return window;
    }

    // TestRepo waits for git synchronously: on the UI thread of an [AvaloniaFact] that would block git's continuations, so it runs off it

    /// <summary>Only git runs off the UI thread: the data of a test begin on its own (<see cref="UiTestApp.BeginTest"/>, elsewhere it waits for this very app to go).</summary>
    private static async Task<TestRepo> NewRepoAsync()
    {
        var repo = new TestRepo(init: false);
        await Task.Run(() => repo.Init("repo"));
        return repo;
    }

    private static Task<string> CommitAsync(TestRepo repo, string message, params (string Path, string Content)[] files) =>
        Task.Run(() => repo.Commit(message, files));

    private static Task<string> GitAsync(TestRepo repo, params string[] arguments) => Task.Run(() => repo.Git(arguments));

    private static Task<WorkingTreeStatus> StatusAsync(TestRepo repo) => Task.Run(repo.Status);

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < until, "Timed out waiting for git.");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }

        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Lets the work of the UI thread and of git finish until <paramref name="condition"/> holds (10 s at most).</summary>
    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "Timed out waiting for the UI.");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static void Settle(Window window)
    {
        for (var round = 0; round < 4; round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window window, string name)
    {
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }
}
