using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ThixGit.Controls.Graph;

namespace ThixGit.Controls;

/// <summary>What is under a point of a <see cref="CommitGraphView"/>.</summary>
/// <param name="Index">The row (-1: none, the header or below the last row).</param>
/// <param name="ResizeColumn">In the header: the column whose edge is under the point.</param>
internal readonly record struct GraphHit(int Index, GraphColumn? Column, GraphChip? Chip, GraphColumn? ResizeColumn, bool IsHeader);

/// <summary>The input of <see cref="CommitGraphView"/>: pointer (select, activate, context, drag a branch, resize a column), wheel, keyboard, tooltips.</summary>
public sealed partial class CommitGraphView
{
    private const double ResizeGrip = 4;
    private const double DragThreshold = 4;

    private int _hoverIndex = -1;
    private DragState? _drag;
    private ResizeState? _resize;
    private string? _toolTip;
    private Cursor? _resizeCursor;
    private Cursor? _dropCursor;
    private Cursor? _noDropCursor;

    /// <summary>What is under <paramref name="point"/> (control coordinates): the row, the column, a chip, a resize edge of the header.</summary>
    internal GraphHit HitTest(Point point)
    {
        var slots = Slots();
        GraphColumn? column = null;
        ColumnSlot? columnSlot = null;
        foreach (var slot in slots)
        {
            if (point.X >= slot.X && point.X < slot.Right)
            {
                column = slot.Column;
                columnSlot = slot;
            }
        }

        if (point.Y < HeaderHeight)
        {
            foreach (var slot in slots)
            {
                if (slot.ResizeEdge is { } edge && Math.Abs(point.X - edge) <= ResizeGrip)
                {
                    return new GraphHit(-1, slot.Column, null, slot.Column, true);
                }
            }

            return new GraphHit(-1, column, null, null, true);
        }

        var index = (int)Math.Floor((point.Y - HeaderHeight + _offset) / RowHeight);
        if (point.X > RowsWidth || index < 0 || index >= _items.Count)
        {
            return new GraphHit(-1, column, null, null, false);
        }

        GraphChip? chip = null;
        if (columnSlot is { Column: GraphColumn.Refs } refs)
        {
            chip = LayoutChips(index, refs).FirstOrDefault(placed => placed.Bounds.Contains(point)).Chip;
        }

        return new GraphHit(index, column, chip, null, false);
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !ReferenceEquals(e.Source, this))
        {
            return;
        }

        Focus();
        var point = e.GetPosition(this);
        var properties = e.GetCurrentPoint(this).Properties;
        var hit = HitTest(point);
        if (hit.IsHeader)
        {
            if (properties.IsLeftButtonPressed && hit.ResizeColumn is { } column)
            {
                var slot = Slots().First(candidate => candidate.Column == column);
                _resize = new ResizeState(column, point.X, slot.Width, slot.IsAnchoredRight);
                e.Pointer.Capture(this);
            }
            else if (properties.IsRightButtonPressed)
            {
                OpenColumnMenu();
            }

            e.Handled = true;
            return;
        }

        if (hit.Index < 0)
        {
            return;
        }

        var entry = _items[hit.Index];
        if (properties.IsRightButtonPressed)
        {
            Select(hit.Index, scroll: false);
            ContextRequested?.Invoke(this, (entry, hit.Chip?.Label, point));
            e.Handled = true;
            return;
        }

        if (!properties.IsLeftButtonPressed)
        {
            return;
        }

        Select(hit.Index, scroll: false);
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            ActivatedLabel = hit.Chip?.Label;
            ItemActivated?.Invoke(this, entry);
            return;
        }

        ItemClicked?.Invoke(this, entry);

        if (hit.Chip is { IsDraggable: true } chip)
        {
            _drag = new DragState(chip, hit.Index, point, Math.Min(ChipMaxText, MeasureChipText(chip)));
            e.Pointer.Capture(this);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = e.GetPosition(this);
        if (_resize is { } resize)
        {
            var delta = point.X - resize.StartX;
            Columns = _columns.WithWidth(resize.Column, resize.IsAnchoredRight ? resize.StartWidth - delta : resize.StartWidth + delta);
            return;
        }

        if (_drag is { } drag)
        {
            MoveDrag(drag, point);
            return;
        }

        var hit = HitTest(point);
        Cursor = hit.ResizeColumn is not null ? _resizeCursor ??= new Cursor(StandardCursorType.SizeWestEast) : null;
        if (hit.Index != _hoverIndex)
        {
            _hoverIndex = hit.Index;
            InvalidateVisual();
        }

        UpdateToolTip(hit);
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_resize is not null)
        {
            _resize = null;
            e.Pointer.Capture(null);
            RaiseColumnsChanged();
            return;
        }

        if (_drag is not { } drag)
        {
            return;
        }

        _drag = null;
        Cursor = null;
        e.Pointer.Capture(null);
        InvalidateVisual();
        if (drag is { IsDragging: true, TargetIndex: >= 0 } && drag.Chip.Label is { } label)
        {
            RefDropped?.Invoke(this, (label, _items[drag.TargetIndex], drag.TargetLabel));
        }
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_resize is not null)
        {
            _resize = null;
            RaiseColumnsChanged();
        }

        if (_drag is not null)
        {
            _drag = null;
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverIndex >= 0)
        {
            _hoverIndex = -1;
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Handled)
        {
            return;
        }

        SetOffset(_offset - e.Delta.Y * RowHeight * 3);
        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _items.Count == 0)
        {
            return;
        }

        var current = _selectedSha is not null && _indexBySha.TryGetValue(_selectedSha, out var selected) ? selected : -1;
        var page = Math.Max(1, (int)(RowsHeight / RowHeight) - 1);
        if (e.Key == Key.Enter)
        {
            if (current >= 0)
            {
                ActivatedLabel = null;
                ItemActivated?.Invoke(this, _items[current]);
                e.Handled = true;
            }

            return;
        }

        // the menu key or Shift+F10: the menu of the selected row, at the row (without a mouse every action of the graph is reachable)
        if (e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift))
        {
            OpenContextMenuOfSelection();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _drag is not null)
        {
            _drag = null;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        int? target = e.Key switch
        {
            Key.Up => current < 0 ? 0 : current - 1,
            Key.Down => current + 1,
            Key.PageUp => current - page,
            Key.PageDown => Math.Max(current, 0) + page,
            Key.Home => 0,
            Key.End => _items.Count - 1,
            _ => null,
        };
        if (target is not { } index)
        {
            return;
        }

        Select(Math.Clamp(index, 0, _items.Count - 1), scroll: true);
        e.Handled = true;
    }

    /// <summary>Raises <see cref="ContextRequested"/> for the selected row (the first one when nothing is selected), scrolled into view.</summary>
    public void OpenContextMenuOfSelection()
    {
        if (_items.Count == 0)
        {
            return;
        }

        var index = _selectedSha is not null && _indexBySha.TryGetValue(_selectedSha, out var selected) ? selected : 0;
        Select(index, scroll: true);
        var top = Math.Clamp(RowTop(index), HeaderHeight, Math.Max(HeaderHeight, Bounds.Height - RowHeight));
        ContextRequested?.Invoke(this, (_items[index], null, new Point(24, top + RowHeight)));
    }

    private void MoveDrag(DragState drag, Point point)
    {
        if (!drag.IsDragging && Math.Abs(point.X - drag.Start.X) + Math.Abs(point.Y - drag.Start.Y) < DragThreshold)
        {
            return;
        }

        drag.IsDragging = true;
        drag.Current = point;

        // near the top or bottom edge the rows scroll along with the drag
        if (point.Y < HeaderHeight + RowHeight / 2)
        {
            SetOffset(_offset - RowHeight / 2);
        }
        else if (point.Y > Bounds.Height - RowHeight / 2)
        {
            SetOffset(_offset + RowHeight / 2);
        }

        var hit = HitTest(point);
        drag.TargetIndex = hit.Index >= 0 && hit.Index != drag.SourceIndex ? hit.Index : -1;
        drag.TargetLabel = drag.TargetIndex >= 0 ? hit.Chip?.Label : null;
        Cursor = drag.TargetIndex >= 0 ? _dropCursor ??= new Cursor(StandardCursorType.DragMove) : _noDropCursor ??= new Cursor(StandardCursorType.No);
        InvalidateVisual();
    }

    private void UpdateToolTip(GraphHit hit)
    {
        string? tip = null;
        if (hit.Index >= 0)
        {
            var entry = _items[hit.Index];
            tip = hit.Column switch
            {
                GraphColumn.Refs => hit.Chip?.ToolTip,
                GraphColumn.Graph or GraphColumn.Author when entry.Commit is { } commit => $"{commit.Author.Name} <{commit.Author.Email}>",
                GraphColumn.Message when entry.Commit is { } commit => commit.Subject,
                GraphColumn.Date when entry.Commit is { } commit => GraphText.Absolute(commit.Author.When),
                GraphColumn.Sha when entry.Commit is { } commit => commit.Sha,
                _ => null,
            };
        }

        if (string.Equals(tip, _toolTip, StringComparison.Ordinal))
        {
            return;
        }

        _toolTip = tip;
        ToolTip.SetTip(this, tip);
    }

    /// <summary>Right click on the header: switch columns on and off, back to the standard widths.</summary>
    private void OpenColumnMenu()
    {
        var menu = new ContextMenu();
        foreach (var column in Enum.GetValues<GraphColumn>().Where(column => column != GraphColumn.Message))
        {
            var item = new MenuItem { Header = GraphColumns.Title(column), ToggleType = MenuItemToggleType.CheckBox, IsChecked = _columns.IsVisible(column) };
            item.Click += (_, _) =>
            {
                Columns = _columns.WithVisible(column, !_columns.IsVisible(column));
                RaiseColumnsChanged();
            };
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = T("Standardbreiten", "Default widths") };
        reset.Click += (_, _) =>
        {
            Columns = GraphColumns.Default with
            {
                ShowRefs = _columns.ShowRefs,
                ShowGraph = _columns.ShowGraph,
                ShowAuthor = _columns.ShowAuthor,
                ShowDate = _columns.ShowDate,
                ShowSha = _columns.ShowSha,
            };
            RaiseColumnsChanged();
        };
        menu.Items.Add(reset);
        menu.Open(this);
    }

    /// <summary>A branch chip pressed and perhaps being dragged.</summary>
    private sealed class DragState(GraphChip chip, int sourceIndex, Point start, double textWidth)
    {
        public GraphChip Chip { get; } = chip;

        public int SourceIndex { get; } = sourceIndex;

        public Point Start { get; } = start;

        public double TextWidth { get; } = textWidth;

        public bool IsDragging { get; set; }

        public Point Current { get; set; } = start;

        public int TargetIndex { get; set; } = -1;

        public GraphRefLabel? TargetLabel { get; set; }
    }

    /// <summary>A column edge being dragged in the header.</summary>
    private sealed record ResizeState(GraphColumn Column, double StartX, double StartWidth, bool IsAnchoredRight);
}
