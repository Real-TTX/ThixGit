using Avalonia;
using Avalonia.Media;
using ThixGit.Controls.Graph;
using ThixGit.Core.Graph;
using ThixGit.Core.Infrastructure;

namespace ThixGit.Controls;

/// <summary>The painting of <see cref="CommitGraphView"/>: header, row backgrounds, lane lines, nodes, chips and the texts of the columns.</summary>
public sealed partial class CommitGraphView
{
    private const double GraphPadding = 14;
    private const double NodeRadius = 9;
    private const double MergeRadius = 5.5;
    private const double TextPadding = 10;
    private const double ChipHeight = 20;
    private const double ChipGap = 4;
    private const double ChipPadding = 7;
    private const double ChipIcon = 12;
    private const double ChipIconGap = 3;
    private const double ChipMaxText = 150;
    private const double ChipFontSize = 11.5;
    private const double MessageFontSize = 13;
    private const double ColumnFontSize = 12;

    /// <summary>How many rows the last paint drew (only the visible ones).</summary>
    internal int RenderedRowCount { get; private set; }

    /// <summary>The width the graph column takes while it has no width of its own: the lanes of the widest row.</summary>
    private double AutoGraphWidth => Math.Clamp(2 * GraphPadding + (_maxLanes - 1) * LaneSpacing, 56, 280);

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var paint = Painter;
        var width = RowsWidth;
        context.FillRectangle(paint.Surface, new Rect(Bounds.Size));
        var slots = Slots();
        using (context.PushClip(new Rect(0, HeaderHeight, width, RowsHeight)))
        {
            RenderRows(context, paint, slots, width);
            RenderDragGhost(context, paint);
        }

        RenderHeader(context, paint, slots);
    }

    internal List<ColumnSlot> Slots() => GraphColumnLayout.Compute(_columns, RowsWidth, AutoGraphWidth);

    /// <summary>The top of a row in control coordinates.</summary>
    private double RowTop(int index) => HeaderHeight + index * RowHeight - _offset;

    private static double LaneX(ColumnSlot graph, int lane) => graph.X + GraphPadding + lane * LaneSpacing;

    private static ColumnSlot? SlotOf(List<ColumnSlot> slots, GraphColumn column)
    {
        foreach (var slot in slots)
        {
            if (slot.Column == column)
            {
                return slot;
            }
        }

        return null;
    }

    private void RenderRows(DrawingContext context, GraphPainter paint, List<ColumnSlot> slots, double width)
    {
        var first = FirstVisibleIndex;
        var last = Math.Min(_items.Count - 1, (int)Math.Floor((_offset + RowsHeight) / RowHeight));
        RenderedRowCount = Math.Max(0, last - first + 1);
        if (first > last)
        {
            return;
        }

        // backgrounds: the selected row, the row under the pointer, the target of a drag
        for (var index = first; index <= last; index++)
        {
            var rect = new Rect(4, RowTop(index) + 1, Math.Max(0, width - 8), RowHeight - 2);
            var background = Background(index, paint);
            if (background is not null)
            {
                context.DrawRectangle(background, null, rect, 6, 6);
            }

            if (_drag is { IsDragging: true } drag && drag.TargetIndex == index)
            {
                context.DrawRectangle(null, paint.AccentPen, rect.Deflate(0.75), 6, 6);
            }
        }

        var graph = SlotOf(slots, GraphColumn.Graph);
        if (graph is { } graphSlot)
        {
            using (context.PushClip(new Rect(graphSlot.X, HeaderHeight, graphSlot.Width, RowsHeight)))
            {
                RenderLines(context, paint, graphSlot, first, last);
                for (var index = first; index <= last; index++)
                {
                    RenderNode(context, paint, graphSlot, index);
                }
            }
        }

        var refs = SlotOf(slots, GraphColumn.Refs);
        for (var index = first; index <= last; index++)
        {
            var entry = _items[index];
            using (entry.IsDimmed ? context.PushOpacity(0.4) : default(DrawingContext.PushedState?))
            {
                if (refs is { } refsSlot)
                {
                    RenderChips(context, paint, refsSlot, graph, index);
                }

                RenderTexts(context, paint, slots, index);
            }
        }
    }

    private IBrush? Background(int index, GraphPainter paint)
    {
        if (_selectedSha is not null && string.Equals(_items[index].Row.Sha, _selectedSha, StringComparison.Ordinal))
        {
            return paint.Selection;
        }

        return index == _hoverIndex && _drag is not { IsDragging: true } ? paint.Hover : null;
    }

    private void RenderLines(DrawingContext context, GraphPainter paint, ColumnSlot graph, int first, int last)
    {
        for (var index = first; index <= last; index++)
        {
            var top = RowTop(index);
            var center = top + RowHeight / 2;
            var bottom = top + RowHeight;
            foreach (var line in _items[index].Row.Lines)
            {
                var (fromY, toY) = line.Span switch
                {
                    GraphSpan.TopToCenter => (top, center),
                    GraphSpan.CenterToBottom => (center, bottom),
                    _ => (top, bottom),
                };
                GraphPainter.DrawLaneLine(context, paint.LanePen(line.Color, line.IsDashed),
                    new Point(LaneX(graph, line.FromLane), fromY), new Point(LaneX(graph, line.ToLane), toY));
            }
        }

        // the WIP row of GraphLayout.WorkInProgressRow: its dashed line to HEAD over the rows in between
        if (_connector is { } connector && connector.WorkInProgressIndex <= last && connector.HeadIndex >= first)
        {
            var x = LaneX(graph, connector.Lane);
            var fromY = RowTop(connector.WorkInProgressIndex) + RowHeight;
            var toY = RowTop(connector.HeadIndex) + RowHeight / 2 - NodeRadius;
            if (toY > fromY)
            {
                context.DrawLine(paint.LanePen(connector.Color, dashed: true), new Point(x, fromY), new Point(x, toY));
            }
        }
    }

    private void RenderNode(DrawingContext context, GraphPainter paint, ColumnSlot graph, int index)
    {
        var entry = _items[index];
        var row = entry.Row;
        var center = new Point(LaneX(graph, row.Lane), RowTop(index) + RowHeight / 2);
        var background = Background(index, paint) ?? paint.Surface;
        if (entry.IsWorkInProgress || row.IsWorkInProgress)
        {
            context.DrawEllipse(background, paint.WorkInProgressNodePen(row.Color), center, NodeRadius, NodeRadius);
            paint.DrawIcon(context, "edit", new Rect(center.X - 5, center.Y - 5, 10, 10), paint.Lane(row.Color), 2.4);
            return;
        }

        using (entry.IsDimmed ? context.PushOpacity(0.4) : default(DrawingContext.PushedState?))
        {
            var selected = _selectedSha is not null && string.Equals(row.Sha, _selectedSha, StringComparison.Ordinal);
            if (row.IsMerge)
            {
                if (selected)
                {
                    context.DrawEllipse(null, paint.ThinPen(row.Color), center, MergeRadius + 3.5, MergeRadius + 3.5);
                }

                context.DrawEllipse(background, paint.LanePen(row.Color, dashed: false), center, MergeRadius, MergeRadius);
                return;
            }

            if (selected)
            {
                context.DrawEllipse(null, paint.ThinPen(row.Color), center, NodeRadius + 3, NodeRadius + 3);
            }

            context.DrawEllipse(paint.Lane(row.Color), paint.OutlinePen(background), center, NodeRadius, NodeRadius);
            var initials = paint.Initials(GraphText.Initials(entry.Commit?.Author.Name));
            context.DrawText(initials, new Point(center.X - initials.Width / 2, center.Y - initials.Height / 2));
        }
    }

    private void RenderChips(DrawingContext context, GraphPainter paint, ColumnSlot refs, ColumnSlot? graph, int index)
    {
        var chips = LayoutChips(index, refs);
        if (chips.Count == 0)
        {
            return;
        }

        var row = _items[index].Row;
        using (context.PushClip(new Rect(refs.X, HeaderHeight, refs.Width, RowsHeight)))
        {
            foreach (var chip in chips)
            {
                DrawChip(context, paint, chip, row.Color);
            }
        }

        // a thin connector from the chips to the node
        if (graph is not { } graphSlot)
        {
            return;
        }

        var nodeX = LaneX(graphSlot, row.Lane);
        var fromX = Math.Min(chips[^1].Bounds.Right, refs.Right) + 2;
        var toX = nodeX - (row.IsMerge ? MergeRadius : NodeRadius) - 2;
        if (toX > fromX && nodeX <= graphSlot.Right)
        {
            var y = RowTop(index) + RowHeight / 2;
            context.DrawLine(paint.ThinPen(row.Color), new Point(fromX, y), new Point(toX, y));
        }
    }

    private void DrawChip(DrawingContext context, GraphPainter paint, PlacedChip placed, int color)
    {
        var chip = placed.Chip;
        var rect = placed.Bounds;
        var (fill, pen, text, icon) = chip.Kind switch
        {
            GraphChipKind.LocalBranch => (paint.Lane(color), (IPen?)null, ChartPaint.LabelOn(paint.Lane(color)), ChartPaint.LabelOn(paint.Lane(color))),
            GraphChipKind.RemoteBranch => (paint.SoftLane(color), paint.ThinPen(color), paint.Text, paint.Lane(color)),
            GraphChipKind.Head => (paint.Surface, paint.ThinPen(color), paint.Text, paint.Lane(color)),
            GraphChipKind.More => (paint.Neutral, null, paint.TextMuted, paint.TextMuted),
            _ => (paint.Neutral, null, paint.Text, paint.TextMuted),
        };
        context.DrawRectangle(fill, pen, rect.Deflate(pen is null ? 0 : 0.6), ChipHeight / 2, ChipHeight / 2);

        var x = rect.X + ChipPadding;
        var iconTop = rect.Y + (ChipHeight - ChipIcon) / 2;
        foreach (var name in IconsBefore(chip))
        {
            paint.DrawIcon(context, name, new Rect(x, iconTop, ChipIcon, ChipIcon), icon);
            x += ChipIcon + ChipIconGap;
        }

        var label = paint.Label(chip.Text, ChipFontSize, text, ChipWeight(chip), maxWidth: placed.TextWidth + 0.5);
        context.DrawText(label, new Point(x, rect.Y + (ChipHeight - label.Height) / 2));
        x += placed.TextWidth + ChipIconGap;
        if (chip.Upstream is not null)
        {
            paint.DrawIcon(context, "cloud", new Rect(x, iconTop, ChipIcon, ChipIcon), icon);
        }
    }

    private void RenderTexts(DrawingContext context, GraphPainter paint, List<ColumnSlot> slots, int index)
    {
        var entry = _items[index];
        var top = RowTop(index);
        foreach (var slot in slots)
        {
            var maxWidth = slot.Width - 2 * TextPadding;
            if (maxWidth < 8)
            {
                continue;
            }

            var text = slot.Column switch
            {
                GraphColumn.Message => MessageText(entry, paint, maxWidth),
                GraphColumn.Author when entry.Commit is { } commit => paint.Label(commit.Author.Name, ColumnFontSize, paint.TextMuted, maxWidth: maxWidth),
                GraphColumn.Date when entry.Commit is { } commit => paint.Label(DateText(commit.Author.When), ColumnFontSize, paint.TextMuted, maxWidth: maxWidth),
                GraphColumn.Sha when entry.Commit is { } commit => paint.Label(commit.ShortSha, 11.5, paint.TextFaint, mono: true, maxWidth: maxWidth),
                _ => null,
            };
            if (text is null)
            {
                continue;
            }

            var origin = new Point(slot.X + TextPadding, top + (RowHeight - text.Height) / 2);
            if (slot.Column == GraphColumn.Message)
            {
                DrawSearchHits(context, paint, entry, text, origin);
            }

            context.DrawText(text, origin);
        }
    }

    private FormattedText MessageText(GraphEntry entry, GraphPainter paint, double maxWidth)
    {
        if (entry.IsWorkInProgress || entry.Row.IsWorkInProgress)
        {
            var wip = string.IsNullOrEmpty(entry.WorkInProgressText) ? "// WIP" : entry.WorkInProgressText;
            return paint.Label(wip, MessageFontSize, paint.TextMuted, FontWeight.SemiBold, maxWidth: maxWidth);
        }

        return paint.Label(entry.Commit?.Subject ?? "", MessageFontSize, paint.Text, maxWidth: maxWidth);
    }

    /// <summary>Marks every occurrence of <see cref="Highlight"/> in the subject (case-insensitive).</summary>
    private void DrawSearchHits(DrawingContext context, GraphPainter paint, GraphEntry entry, FormattedText text, Point origin)
    {
        var subject = entry.Commit?.Subject;
        if (string.IsNullOrWhiteSpace(_highlight) || string.IsNullOrEmpty(subject))
        {
            return;
        }

        for (var start = subject.IndexOf(_highlight, StringComparison.OrdinalIgnoreCase); start >= 0;
             start = subject.IndexOf(_highlight, start + _highlight.Length, StringComparison.OrdinalIgnoreCase))
        {
            var geometry = text.BuildHighlightGeometry(origin, start, _highlight.Length);
            if (geometry is not null)
            {
                using (context.PushOpacity(0.32))
                {
                    context.DrawGeometry(paint.SearchHit, null, geometry);
                }
            }
        }
    }

    private static string DateText(DateTimeOffset when) => UseAbsoluteDates ? GraphText.Numeric(when) : GraphText.Relative(when, AppClock.Now);

    private void RenderHeader(DrawingContext context, GraphPainter paint, List<ColumnSlot> slots)
    {
        context.FillRectangle(paint.Surface, new Rect(0, 0, Bounds.Width, HeaderHeight));
        for (var index = 0; index < slots.Count; index++)
        {
            var slot = slots[index];
            var title = paint.Label(GraphColumns.Title(slot.Column), 11.5, paint.TextMuted, FontWeight.SemiBold, maxWidth: Math.Max(1, slot.Width - 2 * TextPadding));
            context.DrawText(title, new Point(slot.X + TextPadding, (HeaderHeight - title.Height) / 2));
            if (index < slots.Count - 1)
            {
                var x = Math.Round(slot.Right) + 0.5;
                context.DrawLine(paint.BorderPen, new Point(x, 8), new Point(x, HeaderHeight - 8));
            }
        }

        context.DrawLine(paint.BorderPen, new Point(0, HeaderHeight - 0.5), new Point(Bounds.Width, HeaderHeight - 0.5));
    }

    private void RenderDragGhost(DrawingContext context, GraphPainter paint)
    {
        if (_drag is not { IsDragging: true } drag)
        {
            return;
        }

        var width = ChipChrome(drag.Chip) + drag.TextWidth;
        var ghost = new PlacedChip(drag.Chip, new Rect(drag.Current.X + 10, drag.Current.Y - ChipHeight / 2, width, ChipHeight), drag.TextWidth);
        using (context.PushOpacity(0.85))
        {
            DrawChip(context, paint, ghost, _items[drag.SourceIndex].Row.Color);
        }
    }

    /// <summary>
    /// The chips of a row in the refs column: as many as fit (the first one is shortened when it alone is too wide), the rest as "+n".
    /// The same layout serves painting and hit testing.
    /// </summary>
    internal List<PlacedChip> LayoutChips(int index, ColumnSlot refs)
    {
        var placed = new List<PlacedChip>();
        var entry = _items[index];
        if (entry.Refs.Count == 0)
        {
            return placed;
        }

        var chips = GraphChips.Group(entry.Refs);
        var top = RowTop(index) + (RowHeight - ChipHeight) / 2;
        var x = refs.X + 8;
        var right = refs.Right - 8;
        var next = 0;
        for (; next < chips.Count; next++)
        {
            var chip = chips[next];
            var reserve = next < chips.Count - 1 ? MoreChipWidth(chips.Count - next - 1) + ChipGap : 0;
            var textWidth = Math.Min(ChipMaxText, MeasureChipText(chip));
            if (x + ChipChrome(chip) + textWidth + reserve > right)
            {
                if (placed.Count > 0)
                {
                    break;
                }

                // the first chip alone is too wide: shorten its name
                textWidth = right - reserve - x - ChipChrome(chip);
                if (textWidth < 24)
                {
                    break;
                }
            }

            var width = ChipChrome(chip) + textWidth;
            placed.Add(new PlacedChip(chip, new Rect(x, top, width, ChipHeight), textWidth));
            x += width + ChipGap;
        }

        var hidden = chips.Count - next;
        if (hidden > 0)
        {
            var more = new GraphChip(GraphChipKind.More, $"+{hidden}", null) { Hidden = entry.Refs };
            placed.Add(new PlacedChip(more, new Rect(x, top, MoreChipWidth(hidden), ChipHeight), MeasureChipText(more)));
        }

        return placed;
    }

    private double MoreChipWidth(int hidden) => 2 * ChipPadding + Painter.Label($"+{hidden}", ChipFontSize, Painter.TextMuted, FontWeight.Medium).Width;

    private double MeasureChipText(GraphChip chip) => Painter.Label(chip.Text, ChipFontSize, Painter.Text, ChipWeight(chip)).Width;

    private static FontWeight ChipWeight(GraphChip chip) => chip.IsCurrent ? FontWeight.Bold : FontWeight.Medium;

    /// <summary>Padding and icons of a chip (everything but its text).</summary>
    private static double ChipChrome(GraphChip chip)
    {
        var icons = IconsBefore(chip).Count() + (chip.Upstream is null ? 0 : 1);
        return 2 * ChipPadding + icons * (ChipIcon + ChipIconGap);
    }

    /// <summary>The icons in front of the name: a check on the current branch, a cloud on a remote one, the tag, the stash.</summary>
    private static IEnumerable<string> IconsBefore(GraphChip chip)
    {
        switch (chip.Kind)
        {
            case GraphChipKind.LocalBranch when chip.IsCurrent:
                yield return "check";
                break;
            case GraphChipKind.RemoteBranch:
                yield return "cloud";
                break;
            case GraphChipKind.Tag:
                yield return "tag";
                break;
            case GraphChipKind.Stash:
                yield return "archive";
                break;
        }
    }
}
