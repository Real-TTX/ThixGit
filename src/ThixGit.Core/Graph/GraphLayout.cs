using ThixGit.Core.Git;

namespace ThixGit.Core.Graph;

/// <summary>
/// Lays out the commit graph like GitKraken / git-graph: the rows are walked top-down with a list of active lanes, each waiting for the sha of
/// the commit it leads to. A commit takes the lane(s) waiting for it – the one that started first (the leftmost of equals) becomes its node
/// lane, so an older branch keeps its lane and colour where a younger one comes back; the others end at its node (merge lines bending in) –,
/// its first parent continues straight down in the node lane, further parents bend out into a lane already waiting for them or into a free
/// lane right of the node (a new one at the right when none is free), every other lane passes through. At the bottom of every row the free lanes are closed up (the lanes right of them
/// move left in one smooth bend), so the graph stays narrow and never has holes. Colours belong to a lane from its start to its end
/// (eight palette slots in turn; the first-parent chain of the first commit keeps colour 0). O(n · lanes), deterministic.
/// </summary>
public static class GraphLayout
{
    /// <summary>The sha of the virtual work-in-progress row (never a real object name).</summary>
    public const string WorkInProgressSha = "//WIP";

    /// <summary>How many colours the lanes cycle through (the slots of the data palette).</summary>
    public const int PaletteSize = 8;

    private const int Free = -1;
    private const int Unmatched = -2;
    private const int PendingColor = -1;
    private const int NeverStarted = int.MaxValue;

    /// <summary>Commits in the order git log --topo-order (or --date-order) printed them; parents may be missing (paging).
    /// Deterministic: the first parent keeps the lane (straight lines for first-parent history), merges bend in, branches bend out,
    /// freed lanes are reused, colours stay with a lane's branch until it ends. O(n · lanes).</summary>
    public static IReadOnlyList<GraphRow> Build(IReadOnlyList<GraphCommit> commits) => Build(commits, workInProgressHead: null);

    /// <summary>
    /// Like <see cref="Build(IReadOnlyList{GraphCommit})"/>, with a virtual WIP row on top (row 0) whose dashed line runs in a lane of its own
    /// down to <paramref name="workInProgressHead"/> (null: no WIP row). The WIP lane gives way to every other lane where they meet, so the
    /// colours of the commits are the same as without the WIP row; the WIP row and its line take the colour of the HEAD commit.
    /// </summary>
    public static IReadOnlyList<GraphRow> Build(IReadOnlyList<GraphCommit> commits, string? workInProgressHead)
    {
        ArgumentNullException.ThrowIfNull(commits);
        var builder = new Builder(commits, workInProgressHead);
        return builder.Run();
    }

    /// <summary>Optional: the row of a virtual WIP node above everything, connected to the HEAD commit's lane.
    /// When HEAD is not the first row the line in between is not part of the rows: the drawing ties the WIP node to HEAD's node over them.
    /// <see cref="Build(IReadOnlyList{GraphCommit}, string?)"/> reserves a lane for it instead.</summary>
    public static GraphRow WorkInProgressRow(IReadOnlyList<GraphRow> rows, string headSha)
    {
        ArgumentNullException.ThrowIfNull(rows);
        GraphRow? head = null;
        foreach (var row in rows)
        {
            if (row.Sha == headSha)
            {
                head = row;
                break;
            }
        }

        if (head is null)
        {
            return new GraphRow { Sha = WorkInProgressSha, Lane = 0, Color = 0, Lines = [], Width = 1, HeadSha = headSha };
        }

        var width = Math.Max(head.Lane + 1, rows.Count > 0 ? rows[0].Width : 1);
        return new GraphRow
        {
            Sha = WorkInProgressSha,
            Lane = head.Lane,
            Color = head.Color,
            Lines = [new GraphLine(head.Lane, head.Lane, GraphSpan.CenterToBottom, head.Color) { IsDashed = true }],
            Width = width,
            HeadSha = headSha,
        };
    }

    /// <summary>An active lane: the row id it waits for, its colour, whether it is the line of the work in progress, the row it started in.</summary>
    private readonly record struct Lane(int Waiting, int Color, bool IsDashed, int Start)
    {
        public static Lane Empty { get; } = new(Free, 0, false, NeverStarted);

        public bool IsFree => Waiting == Free;
    }

    /// <summary>One run of the layout (all state of the walk; nothing static).</summary>
    private sealed class Builder
    {
        private readonly IReadOnlyList<GraphCommit> _commits;
        private readonly string? _workInProgressHead;
        private readonly int _offset;
        private readonly int _total;
        private readonly Dictionary<string, int> _rowOf;
        private readonly Dictionary<string, int> _missing = new(StringComparer.Ordinal);
        private readonly List<Lane> _lanes = [];
        private readonly List<GraphLine> _lines = new(16);
        private readonly List<int> _parents = new(4);
        private int[] _map = new int[16];
        private int _nextColor;

        public Builder(IReadOnlyList<GraphCommit> commits, string? workInProgressHead)
        {
            _commits = commits;
            _workInProgressHead = workInProgressHead;
            _offset = workInProgressHead is null ? 0 : 1;
            _total = commits.Count + _offset;
            _rowOf = new Dictionary<string, int>(_total, StringComparer.Ordinal);
            for (var index = 0; index < commits.Count; index++)
            {
                _rowOf.TryAdd(commits[index].Sha, index + _offset);
            }
        }

        public IReadOnlyList<GraphRow> Run()
        {
            var rows = new GraphRow[_total];
            var headRow = _workInProgressHead is not null && _rowOf.TryGetValue(_workInProgressHead, out var found) ? found : -1;
            var workInProgressColor = 0;
            for (var row = 0; row < _total; row++)
            {
                var isWorkInProgress = _offset == 1 && row == 0;
                var sha = isWorkInProgress ? WorkInProgressSha : _commits[row - _offset].Sha;
                IReadOnlyList<string> parents = isWorkInProgress
                    ? headRow >= 0 ? [_workInProgressHead!] : []
                    : _commits[row - _offset].Parents;
                rows[row] = BuildRow(row, sha, parents, isWorkInProgress);
                if (row == headRow)
                {
                    workInProgressColor = rows[row].Color;
                }
            }

            if (_offset == 1)
            {
                ResolveWorkInProgressColor(rows, Math.Max(headRow, 0), workInProgressColor);
            }

            return rows;
        }

        private GraphRow BuildRow(int row, string sha, IReadOnlyList<string> parents, bool isWorkInProgress)
        {
            var id = _rowOf.TryGetValue(sha, out var first) && first == row || isWorkInProgress ? row : Unmatched;
            _lines.Clear();
            var topCount = _lanes.Count;

            // The node lane: of the lanes waiting for this commit the one that started first (the older branch keeps its lane and colour where
            // a branch comes back into it), the leftmost of equals. The line of the work in progress started "never" until it reaches HEAD:
            // it gives way to every lane, so the commits look the same with or without a WIP row.
            var node = -1;
            for (var lane = 0; lane < topCount; lane++)
            {
                if (_lanes[lane].Waiting == id && (node < 0 || _lanes[lane].Start < _lanes[node].Start))
                {
                    node = lane;
                }
            }

            if (node < 0)
            {
                // A branch tip (no child in the page): a new lane with a colour of its own.
                node = FirstFreeLane(after: -1);
                _lanes[node] = isWorkInProgress
                    ? new Lane(Unmatched, PendingColor, true, NeverStarted)
                    : new Lane(Unmatched, NextColor(), false, row);
            }

            var nodeColor = _lanes[node].Color == PendingColor && !isWorkInProgress ? NextColor() : _lanes[node].Color;

            // The WIP line counts as a branch of its own from HEAD on.
            var nodeStart = _lanes[node].Start == NeverStarted && !isWorkInProgress ? row : _lanes[node].Start;

            // Lines from the top: lanes waiting for this commit end at its node, all others pass through.
            for (var lane = 0; lane < topCount; lane++)
            {
                var current = _lanes[lane];
                if (current.IsFree)
                {
                    continue;
                }

                if (current.Waiting != id && lane != node)
                {
                    _lines.Add(new GraphLine(lane, lane, GraphSpan.TopToBottom, current.Color) { IsDashed = current.IsDashed });
                    continue;
                }

                if (current.Waiting == id)
                {
                    _lines.Add(new GraphLine(lane, node, GraphSpan.TopToCenter, current.Color) { IsDashed = current.IsDashed });
                }

                if (lane != node)
                {
                    _lanes[lane] = Lane.Empty;
                }
            }

            var hasMissingParent = CollectParents(row, parents);
            if (_parents.Count == 0)
            {
                _lanes[node] = Lane.Empty;
            }
            else
            {
                // The first parent continues straight in the node lane; further parents bend out into a lane waiting for them or a free one.
                _lanes[node] = new Lane(_parents[0], nodeColor, isWorkInProgress, nodeStart);
                _lines.Add(new GraphLine(node, node, GraphSpan.CenterToBottom, nodeColor) { IsDashed = isWorkInProgress });
                for (var index = 1; index < _parents.Count; index++)
                {
                    var target = LaneWaitingFor(_parents[index], exclude: node);
                    if (target < 0)
                    {
                        // a new lane right of the node (a freed one first), never left of it: the older lanes stay at the left
                        target = FirstFreeLane(after: node);
                        _lanes[target] = new Lane(_parents[index], NextColor(), false, row);
                    }

                    _lines.Add(new GraphLine(node, target, GraphSpan.CenterToBottom, _lanes[target].Color));
                }
            }

            CloseUpFreeLanes();
            var width = node + 1;
            foreach (var line in _lines)
            {
                width = Math.Max(width, Math.Max(line.FromLane, line.ToLane) + 1);
            }

            return new GraphRow
            {
                Sha = sha,
                Lane = node,
                Color = nodeColor,
                Lines = _lines.ToArray(),
                Width = width,
                IsMerge = _parents.Count > 1,
                HasMissingParent = hasMissingParent,
                HeadSha = isWorkInProgress ? _workInProgressHead : null,
            };
        }

        /// <summary>The distinct parent ids of the commit; true when one of them is not further down in the page (its lane runs to the bottom).</summary>
        private bool CollectParents(int row, IReadOnlyList<string> parents)
        {
            _parents.Clear();
            var hasMissingParent = false;
            foreach (var parent in parents)
            {
                var id = IdOf(parent);
                if (id <= row || id >= _total)
                {
                    hasMissingParent = true;
                }

                if (!_parents.Contains(id))
                {
                    _parents.Add(id);
                }
            }

            return hasMissingParent;
        }

        /// <summary>The row of a sha in the page, or an id of its own past the rows for a commit outside of it.</summary>
        private int IdOf(string sha)
        {
            if (_rowOf.TryGetValue(sha, out var row))
            {
                return row;
            }

            if (!_missing.TryGetValue(sha, out var id))
            {
                id = _total + _missing.Count;
                _missing[sha] = id;
            }

            return id;
        }

        private int LaneWaitingFor(int id, int exclude)
        {
            for (var lane = 0; lane < _lanes.Count; lane++)
            {
                // never into the dashed line of the work in progress: a merge line there would look dashed too
                if (lane != exclude && _lanes[lane].Waiting == id && !_lanes[lane].IsDashed)
                {
                    return lane;
                }
            }

            return -1;
        }

        /// <summary>The first free lane right of <paramref name="after"/> (a freed one is reused), a new one at the right when none is free.</summary>
        private int FirstFreeLane(int after)
        {
            for (var lane = after + 1; lane < _lanes.Count; lane++)
            {
                if (_lanes[lane].IsFree)
                {
                    return lane;
                }
            }

            _lanes.Add(Lane.Empty);
            return _lanes.Count - 1;
        }

        /// <summary>
        /// Removes the free lanes at the bottom of the row: every lane right of a hole moves left (its line in this row ends in the new lane),
        /// in the same order, so the moves never cross each other.
        /// </summary>
        private void CloseUpFreeLanes()
        {
            if (_map.Length < _lanes.Count)
            {
                _map = new int[Math.Max(_lanes.Count, _map.Length * 2)];
            }

            var next = 0;
            var hasHole = false;
            for (var lane = 0; lane < _lanes.Count; lane++)
            {
                _map[lane] = _lanes[lane].IsFree ? -1 : next++;
                hasHole |= _lanes[lane].IsFree;
            }

            if (!hasHole)
            {
                return;
            }

            for (var index = 0; index < _lines.Count; index++)
            {
                var line = _lines[index];
                if (line.Span != GraphSpan.TopToCenter)
                {
                    _lines[index] = line with { ToLane = _map[line.ToLane] };
                }
            }

            _lanes.RemoveAll(lane => lane.IsFree);
        }

        private int NextColor() => _nextColor++ % PaletteSize;

        /// <summary>The WIP row and its line take the colour HEAD got (known only when the walk reached HEAD).</summary>
        private static void ResolveWorkInProgressColor(GraphRow[] rows, int headRow, int color)
        {
            for (var row = 0; row <= headRow && row < rows.Length; row++)
            {
                var current = rows[row];
                var lines = current.Lines;
                GraphLine[]? fixedLines = null;
                for (var index = 0; index < lines.Count; index++)
                {
                    if (lines[index].Color != PendingColor)
                    {
                        continue;
                    }

                    fixedLines ??= [.. lines];
                    fixedLines[index] = lines[index] with { Color = color };
                }

                if (fixedLines is not null || current.Color == PendingColor)
                {
                    rows[row] = current with
                    {
                        Lines = fixedLines ?? lines,
                        Color = current.Color == PendingColor ? color : current.Color,
                    };
                }
            }
        }
    }
}

/// <summary>Helpers to feed the layout from the engine's types.</summary>
public static class GraphCommits
{
    /// <summary>The layout's view of commits read with <c>GitService.LogAsync</c>.</summary>
    public static IReadOnlyList<GraphCommit> From(IReadOnlyList<CommitInfo> commits)
    {
        ArgumentNullException.ThrowIfNull(commits);
        var result = new GraphCommit[commits.Count];
        for (var index = 0; index < commits.Count; index++)
        {
            result[index] = new GraphCommit(commits[index].Sha, commits[index].Parents);
        }

        return result;
    }
}
