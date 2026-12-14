namespace ThixGit.Controls.Graph;

/// <summary>Where a column sits in the control (x from the left edge).</summary>
internal readonly record struct ColumnSlot(GraphColumn Column, double X, double Width)
{
    public double Right => X + Width;

    /// <summary>Right of the message the columns hang on the right edge: they grow to the left when resized.</summary>
    public bool IsAnchoredRight => Column is GraphColumn.Author or GraphColumn.Date or GraphColumn.Sha;

    /// <summary>The x of the edge a person drags to resize the column (null: the message, which takes the rest).</summary>
    public double? ResizeEdge => Column == GraphColumn.Message ? null : IsAnchoredRight ? X : Right;
}

/// <summary>
/// The columns across the width: refs and graph from the left, author, date and sha from the right, the message in between (it takes the
/// rest, at least <see cref="GraphColumns.MinWidth"/>; when there is too little room the right columns run past the edge and are cut off).
/// </summary>
internal static class GraphColumnLayout
{
    private static readonly GraphColumn[] LeftColumns = [GraphColumn.Refs, GraphColumn.Graph];
    private static readonly GraphColumn[] RightColumns = [GraphColumn.Sha, GraphColumn.Date, GraphColumn.Author];

    public static List<ColumnSlot> Compute(GraphColumns columns, double totalWidth, double autoGraphWidth)
    {
        var slots = new List<ColumnSlot>(6);
        var left = 0.0;
        foreach (var column in LeftColumns.Where(columns.IsVisible))
        {
            var width = column == GraphColumn.Graph && columns.GraphWidth <= 0 ? autoGraphWidth : columns.WidthOf(column);
            slots.Add(new ColumnSlot(column, left, width));
            left += width;
        }

        var rightWidth = RightColumns.Where(columns.IsVisible).Sum(columns.WidthOf);
        var messageWidth = Math.Max(GraphColumns.MinWidth(GraphColumn.Message), totalWidth - left - rightWidth);
        if (columns.IsVisible(GraphColumn.Message))
        {
            slots.Add(new ColumnSlot(GraphColumn.Message, left, messageWidth));
        }

        var right = Math.Max(totalWidth, left + messageWidth + rightWidth);
        var rightSlots = new List<ColumnSlot>(3);
        foreach (var column in RightColumns.Where(columns.IsVisible))
        {
            var width = columns.WidthOf(column);
            right -= width;
            rightSlots.Add(new ColumnSlot(column, right, width));
        }

        rightSlots.Reverse();
        slots.AddRange(rightSlots);
        return slots;
    }
}
