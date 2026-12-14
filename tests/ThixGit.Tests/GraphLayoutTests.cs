using System.Diagnostics;
using ThixGit.Core.Graph;

namespace ThixGit.Tests;

/// <summary>
/// The layout of the commit graph (pure: no git, no files): lanes, bends, colours, missing parents and the WIP row. Every layout is also
/// checked for consistency – what leaves a row at the bottom enters the next one at the top in the same lanes and colours.
/// </summary>
public sealed class GraphLayoutTests
{
    [Fact]
    public void A_linear_history_is_one_straight_lane_in_colour_0()
    {
        var rows = GraphLayout.Build([C("c", "b"), C("b", "a"), C("a")]);

        Assert.All(rows, row => Assert.Equal((0, 0, 1), (row.Lane, row.Color, row.Width)));
        Assert.Equal([Line(0, 0, GraphSpan.CenterToBottom, 0)], rows[0].Lines);
        Assert.Equal([Line(0, 0, GraphSpan.TopToCenter, 0), Line(0, 0, GraphSpan.CenterToBottom, 0)], rows[1].Lines);
        Assert.Equal([Line(0, 0, GraphSpan.TopToCenter, 0)], rows[2].Lines);
        Assert.All(rows, row => Assert.False(row.IsMerge || row.HasMissingParent));
        AssertConsistent(rows);
    }

    [Fact]
    public void A_branch_bends_out_of_the_merge_and_back_into_its_base()
    {
        // m merges f into b; f and b both start at a.
        var rows = GraphLayout.Build([C("m", "b", "f"), C("f", "a"), C("b", "a"), C("a")]);

        Assert.True(rows[0].IsMerge);
        Assert.Equal([Line(0, 0, GraphSpan.CenterToBottom, 0), Line(0, 1, GraphSpan.CenterToBottom, 1)], rows[0].Lines);
        Assert.Equal((1, 1), (rows[1].Lane, rows[1].Color));
        Assert.Equal(
            [Line(0, 0, GraphSpan.TopToBottom, 0), Line(1, 1, GraphSpan.TopToCenter, 1), Line(1, 1, GraphSpan.CenterToBottom, 1)],
            rows[1].Lines);
        Assert.Equal((0, 0), (rows[2].Lane, rows[2].Color));
        Assert.Equal([Line(0, 0, GraphSpan.TopToCenter, 0), Line(1, 0, GraphSpan.TopToCenter, 1)], rows[3].Lines);
        Assert.Equal(2, rows.Max(row => row.Width));
        AssertConsistent(rows);
    }

    [Fact]
    public void An_octopus_merge_gives_every_further_parent_a_lane_and_they_meet_at_the_root()
    {
        var rows = GraphLayout.Build([C("o", "a", "b", "c"), C("c", "r"), C("b", "r"), C("a", "r"), C("r")]);

        Assert.True(rows[0].IsMerge);
        Assert.Equal(
            [Line(0, 0, GraphSpan.CenterToBottom, 0), Line(0, 1, GraphSpan.CenterToBottom, 1), Line(0, 2, GraphSpan.CenterToBottom, 2)],
            rows[0].Lines);
        Assert.Equal(3, rows[0].Width);
        Assert.Equal([2, 1, 0], rows.Skip(1).Take(3).Select(row => row.Lane));
        Assert.Equal(
            [Line(0, 0, GraphSpan.TopToCenter, 0), Line(1, 0, GraphSpan.TopToCenter, 1), Line(2, 0, GraphSpan.TopToCenter, 2)],
            rows[4].Lines);
        AssertConsistent(rows);
    }

    [Fact]
    public void Two_roots_end_their_lanes_and_the_other_lane_moves_left()
    {
        // m joins two unrelated histories: a and x are both roots.
        var rows = GraphLayout.Build([C("m", "a", "x"), C("a"), C("x")]);

        Assert.Equal((0, 0), (rows[1].Lane, rows[1].Color));
        // a ends at its node, x moves from lane 1 to lane 0 below it
        Assert.Equal([Line(0, 0, GraphSpan.TopToCenter, 0), Line(1, 0, GraphSpan.TopToBottom, 1)], rows[1].Lines);
        Assert.Equal((0, 1), (rows[2].Lane, rows[2].Color));
        Assert.Equal([Line(0, 0, GraphSpan.TopToCenter, 1)], rows[2].Lines);
        AssertConsistent(rows);

        // two separate histories one below the other: the second one starts in the freed lane 0 with a new colour
        var separate = GraphLayout.Build([C("b", "a"), C("a"), C("y", "x"), C("x")]);
        Assert.Equal([0, 0, 0, 0], separate.Select(row => row.Lane));
        Assert.Equal([0, 0, 1, 1], separate.Select(row => row.Color));
        AssertConsistent(separate);
    }

    [Fact]
    public void Criss_cross_merges_stay_consistent()
    {
        // m1 = merge(a, b), m2 = merge(b, a): both tips, the classic criss-cross.
        var rows = GraphLayout.Build([C("m1", "a", "b"), C("m2", "b", "a"), C("b", "r"), C("a", "r"), C("r")]);

        Assert.True(rows[0].IsMerge && rows[1].IsMerge);
        Assert.Equal(0, rows[0].Lane);
        Assert.Equal(2, rows[1].Lane);
        // m2's first parent continues straight in its lane, the second bends into the lane already waiting for a
        Assert.Contains(rows[1].Lines, line => line is { Span: GraphSpan.CenterToBottom, FromLane: 2, ToLane: 2 });
        Assert.Contains(rows[1].Lines, line => line is { Span: GraphSpan.CenterToBottom, FromLane: 2, ToLane: 0 });
        // b: the two lanes waiting for it meet at its node
        Assert.Equal(1, rows[2].Lane);
        Assert.Contains(rows[2].Lines, line => line is { Span: GraphSpan.TopToCenter, FromLane: 2, ToLane: 1 });
        Assert.Equal(3, rows.Max(row => row.Width));
        AssertConsistent(rows);
    }

    [Fact]
    public void Freed_lanes_are_reused_so_the_graph_stays_narrow()
    {
        // two feature branches one after the other: the second takes the lane the first one left
        var rows = GraphLayout.Build([C("a", "b", "x"), C("x", "b"), C("b", "c", "y"), C("y", "c"), C("c")]);

        Assert.Equal(1, rows[1].Lane);
        Assert.Equal(1, rows[3].Lane);
        Assert.Equal(2, rows.Max(row => row.Width));
        Assert.Equal([1, 2], new[] { rows[1].Color, rows[3].Color });

        // a long history of short feature branches never grows wider than two lanes
        var history = new List<GraphCommit>();
        for (var index = 0; index < 50; index++)
        {
            history.Add(C($"m{index}", $"m{index + 1}", $"f{index}"));
            history.Add(C($"f{index}", $"m{index + 1}"));
        }

        history.Add(C("m50"));
        var longHistory = GraphLayout.Build(history);
        Assert.Equal(2, longHistory.Max(row => row.Width));
        AssertConsistent(longHistory);
    }

    [Fact]
    public void Colours_stay_with_their_lane_and_a_page_lays_out_like_the_whole_history()
    {
        var history = GenerateHistory(2_000);
        var rows = GraphLayout.Build(history);

        // the first-parent chain of the first commit keeps colour 0 and lane 0
        var firstParentChain = new HashSet<string>(StringComparer.Ordinal);
        var bySha = history.ToDictionary(commit => commit.Sha);
        for (var sha = history[0].Sha; sha is not null && bySha.TryGetValue(sha, out var commit); sha = commit.Parents.FirstOrDefault())
        {
            firstParentChain.Add(sha);
        }

        Assert.True(firstParentChain.Count > 100);
        Assert.All(rows.Where(row => firstParentChain.Contains(row.Sha)), row => Assert.Equal((0, 0), (row.Lane, row.Color)));
        Assert.All(rows, row => Assert.InRange(row.Color, 0, GraphLayout.PaletteSize - 1));

        // paging: the first 500 commits alone lay out exactly like the first 500 rows of the whole history
        var page = GraphLayout.Build(history.Take(500).ToList());
        for (var index = 0; index < page.Count; index++)
        {
            Assert.Equal((rows[index].Lane, rows[index].Color, rows[index].Width), (page[index].Lane, page[index].Color, page[index].Width));
            Assert.Equal(rows[index].Lines, page[index].Lines);
        }

        // deterministic
        var again = GraphLayout.Build(history);
        Assert.True(rows.Zip(again).All(pair => pair.First.Lane == pair.Second.Lane && pair.First.Lines.SequenceEqual(pair.Second.Lines)));
        AssertConsistent(rows);
    }

    [Fact]
    public void A_missing_parent_keeps_its_lane_to_the_bottom()
    {
        var single = GraphLayout.Build([C("b", "a"), C("a", "z")]);
        Assert.True(single[1].HasMissingParent);
        Assert.Contains(single[1].Lines, line => line.Span == GraphSpan.CenterToBottom);

        // a merge whose second parent is outside the page: that lane runs past every row below
        var rows = GraphLayout.Build([C("m", "b", "z"), C("b", "c"), C("c")]);
        Assert.True(rows[0].HasMissingParent);
        Assert.False(rows[1].HasMissingParent);
        Assert.Contains(rows[1].Lines, line => line is { Span: GraphSpan.TopToBottom, FromLane: 1, ToLane: 1, Color: 1 });
        Assert.Contains(rows[2].Lines, line => line is { Span: GraphSpan.TopToBottom, FromLane: 1, ToLane: 0, Color: 1 });
        AssertConsistent(rows);
    }

    [Fact]
    public void The_WIP_row_hangs_on_HEAD_in_its_colour()
    {
        var history = new[] { C("m", "b", "f"), C("f", "a"), C("b", "a"), C("a") };
        var rows = GraphLayout.Build(history);

        // HEAD on top: the WIP row sits in its lane with a dashed line down to it
        var top = GraphLayout.WorkInProgressRow(rows, "m");
        Assert.True(top.IsWorkInProgress);
        Assert.Equal("m", top.HeadSha);
        Assert.Equal((0, 0), (top.Lane, top.Color));
        Assert.Equal([Line(0, 0, GraphSpan.CenterToBottom, 0) with { IsDashed = true }], top.Lines);

        var feature = GraphLayout.WorkInProgressRow(rows, "f");
        Assert.Equal((1, 1), (feature.Lane, feature.Color));
        Assert.Empty(GraphLayout.WorkInProgressRow(rows, "unknown").Lines);

        // laid out with the commits: a lane of its own down to HEAD (f), the commits keep their colours
        var withWorkInProgress = GraphLayout.Build(history, "f");
        Assert.Equal(history.Length + 1, withWorkInProgress.Count);
        Assert.True(withWorkInProgress[0].IsWorkInProgress);
        Assert.Equal("f", withWorkInProgress[0].HeadSha);
        Assert.Equal(rows.Select(row => row.Color), withWorkInProgress.Skip(1).Select(row => row.Color));
        var head = withWorkInProgress[2];
        Assert.Equal(head.Color, withWorkInProgress[0].Color);
        Assert.Contains(withWorkInProgress[1].Lines, line => line.IsDashed && line.Span == GraphSpan.TopToBottom && line.Color == head.Color);
        Assert.Contains(head.Lines, line => line.IsDashed && line.Span == GraphSpan.TopToCenter && line.ToLane == head.Lane);
        Assert.DoesNotContain(withWorkInProgress.Skip(3).SelectMany(row => row.Lines), line => line.IsDashed);
        // the WIP lane sits left of the main line; HEAD's branch, older than the WIP line, takes HEAD's node, and below the WIP lane the
        // main line moves back to lane 0, where HEAD's branch comes back into it in its own colour
        Assert.Equal((1, 0), (withWorkInProgress[1].Lane, withWorkInProgress[1].Color));
        Assert.Equal(2, head.Lane);
        Assert.Equal((0, 0), (withWorkInProgress[^1].Lane, withWorkInProgress[^1].Color));
        Assert.Contains(withWorkInProgress[^1].Lines, line => line is { Span: GraphSpan.TopToCenter, FromLane: 1, ToLane: 0 } && line.Color == head.Color);
        AssertConsistent(withWorkInProgress, firstRowMayStartAtTop: false);

        // HEAD on top as well
        var onTop = GraphLayout.Build(history, "m");
        Assert.Equal((0, 0), (onTop[0].Lane, onTop[0].Color));
        Assert.Equal(rows.Select(row => (row.Lane, row.Color)), onTop.Skip(1).Select(row => (row.Lane, row.Color)));
        AssertConsistent(onTop);
    }

    [Fact]
    public void A_hundred_thousand_commits_lay_out_in_well_under_a_second()
    {
        var history = GenerateHistory(100_000);
        GraphLayout.Build(history.Take(1000).ToList()); // warm up the JIT

        var watch = Stopwatch.StartNew();
        var rows = GraphLayout.Build(history);
        watch.Stop();

        Assert.Equal(100_000, rows.Count);
        Assert.True(watch.ElapsedMilliseconds < 2_000, $"layout took {watch.ElapsedMilliseconds} ms");
        Assert.True(rows.Max(row => row.Width) < 12);
        AssertConsistent(rows);
    }

    private static GraphCommit C(string sha, params string[] parents) => new(sha, parents);

    private static GraphLine Line(int from, int to, GraphSpan span, int color) => new(from, to, span, color);

    /// <summary>
    /// A history in topological order: a main line with a feature branch merged every few commits; the features fork off a little further down,
    /// some of them overlap; the last commit is the root.
    /// </summary>
    internal static List<GraphCommit> GenerateHistory(int count)
    {
        var commits = new List<GraphCommit>(count);
        var main = 0;
        while (commits.Count < count - 1)
        {
            var mainSha = $"m{main}";
            if (main % 4 == 0)
            {
                var length = 1 + main % 3;
                var forkAt = $"m{main + 1 + main % 5}";
                commits.Add(new GraphCommit(mainSha, [$"m{main + 1}", $"f{main}-0"]));
                for (var step = 0; step < length && commits.Count < count - 1; step++)
                {
                    commits.Add(new GraphCommit($"f{main}-{step}", [step + 1 < length ? $"f{main}-{step + 1}" : forkAt]));
                }
            }
            else
            {
                commits.Add(new GraphCommit(mainSha, [$"m{main + 1}"]));
            }

            main++;
        }

        // the root ends the main line; whatever forks below it is outside the page
        commits.Add(new GraphCommit($"m{main}", []));
        return commits;
    }

    /// <summary>What leaves a row at the bottom enters the next one at the top in the same lanes and colours; nodes sit where lines meet.</summary>
    internal static void AssertConsistent(IReadOnlyList<GraphRow> rows, bool firstRowMayStartAtTop = false)
    {
        Dictionary<int, int>? below = null;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var top = new Dictionary<int, int>();
            foreach (var line in row.Lines)
            {
                Assert.True(line.FromLane >= 0 && line.ToLane >= 0, $"row {index}: negative lane");
                Assert.True(Math.Max(line.FromLane, line.ToLane) < row.Width, $"row {index}: line outside the width");
                if (line.Span == GraphSpan.TopToCenter)
                {
                    Assert.Equal(row.Lane, line.ToLane);
                }

                if (line.Span == GraphSpan.CenterToBottom)
                {
                    Assert.Equal(row.Lane, line.FromLane);
                }

                if (line.Span != GraphSpan.CenterToBottom)
                {
                    top[line.FromLane] = line.Color;
                }
            }

            if (below is null)
            {
                Assert.True(firstRowMayStartAtTop || top.Count == 0, "the first row has lines from above");
            }
            else
            {
                Assert.Equal(below.OrderBy(pair => pair.Key), top.OrderBy(pair => pair.Key));
            }

            below = [];
            foreach (var line in row.Lines.Where(line => line.Span != GraphSpan.TopToCenter))
            {
                if (below.TryGetValue(line.ToLane, out var color))
                {
                    Assert.Equal(color, line.Color);
                }

                below[line.ToLane] = line.Color;
            }
        }
    }
}
