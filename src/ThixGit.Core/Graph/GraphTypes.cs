namespace ThixGit.Core.Graph;

/// <summary>A commit as the layout sees it: its sha and its parents (first parent first), nothing else.</summary>
public sealed record GraphCommit(string Sha, IReadOnlyList<string> Parents);

/// <summary>A line inside one row. Y positions: Top (row's top edge), Center (the node's height), Bottom (row's bottom edge).</summary>
public enum GraphSpan
{
    TopToBottom,
    TopToCenter,
    CenterToBottom,
}

/// <summary>
/// One line of a row from lane <see cref="FromLane"/> at its start to lane <see cref="ToLane"/> at its end, in palette colour <see cref="Color"/>.
/// Equal lanes are a straight line, different lanes a bend (drawn as a smooth curve). <see cref="IsDashed"/> marks the line that ties the
/// work in progress to the HEAD commit.
/// </summary>
public readonly record struct GraphLine(int FromLane, int ToLane, GraphSpan Span, int Color)
{
    /// <summary>Part of the dashed connection from the WIP node to the HEAD commit.</summary>
    public bool IsDashed { get; init; }
}

/// <summary>The graph of one commit row: where its node sits, its colour and every line that crosses the row.</summary>
public sealed record GraphRow
{
    public required string Sha { get; init; }

    /// <summary>The node's column.</summary>
    public required int Lane { get; init; }

    /// <summary>Index into the palette (the node's lane colour).</summary>
    public required int Color { get; init; }

    public required IReadOnlyList<GraphLine> Lines { get; init; }

    /// <summary>Lanes used in this row (for the column width).</summary>
    public required int Width { get; init; }

    public bool IsMerge { get; init; }

    /// <summary>A parent outside the loaded page: its line runs to the bottom.</summary>
    public bool HasMissingParent { get; init; }

    /// <summary>Only on the WIP row: the commit the work in progress sits on (HEAD); null everywhere else.</summary>
    public string? HeadSha { get; init; }

    /// <summary>True for the virtual row of the work in progress.</summary>
    public bool IsWorkInProgress => Sha == GraphLayout.WorkInProgressSha;
}
