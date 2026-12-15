using Avalonia;
using Avalonia.Input;
using ThixGit.Core.Git;

namespace ThixGit.Controls;

/// <summary>The pointer and the keyboard of <see cref="DiffView"/>: selecting lines, the hunk buttons, scrolling, copying.</summary>
public sealed partial class DiffView
{
    private int _hoverRow = -1;
    private HunkButton? _hoverButton;
    private bool _dragging;
    private HashSet<int> _dragBase = [];
    private Cursor? _handCursor;

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || _diff is null)
        {
            return;
        }

        Focus();
        var position = point.Position;
        if (position.X > ViewWidth || position.Y > ViewHeight)
        {
            return;
        }

        e.Handled = true;
        if (ButtonAt(position) is { } button)
        {
            var selection = button.ForSelection && SelectedPatch is { } selected ? selected : new PatchSelection([button.Hunk], []);
            RaiseAction(button.Action, selection);
            return;
        }

        var row = HitRow(position, out var stickyHunk);
        if (stickyHunk >= 0)
        {
            SelectHunk(stickyHunk);
            return;
        }

        if (row < 0 || row >= _rows.Count)
        {
            return;
        }

        var item = _rows[row];
        if (item.Kind == DiffRowKind.HunkHeader)
        {
            SelectHunk(item.Hunk);
            return;
        }

        if (item.Kind != DiffRowKind.Line)
        {
            return;
        }

        var modifiers = e.KeyModifiers;
        if (modifiers.HasFlag(KeyModifiers.Shift) && Anchor >= 0)
        {
            _selected.Clear();
            AddRange(Anchor, row);
        }
        else if (IsCommandKey(modifiers))
        {
            if (!_selected.Remove(row))
            {
                _selected.Add(row);
            }

            Anchor = row;
        }
        else
        {
            _selected.Clear();
            _selected.Add(row);
            Anchor = row;
            SelectionSide = _layout == DiffLayout.SideBySide && position.X >= HalfWidth ? 1 : 0;
        }

        _dragBase = [.. _selected];
        _dragBase.Remove(row);
        _dragging = !modifiers.HasFlag(KeyModifiers.Shift);
        e.Pointer.Capture(this);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_dragging && Anchor >= 0)
        {
            if (position.Y < 0)
            {
                _scroll.SetY(_scroll.Y - RowHeight);
            }
            else if (position.Y > ViewHeight)
            {
                _scroll.SetY(_scroll.Y + RowHeight);
            }

            var row = Math.Clamp(RowAt(position.Y + _scroll.Y), 0, _rows.Count - 1);
            _selected.Clear();
            _selected.UnionWith(_dragBase);
            AddRange(Anchor, row);
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
            return;
        }

        var button = ButtonAt(position);
        var hoverRow = button is null && position.X <= ViewWidth && position.Y <= ViewHeight ? HitRow(position, out _) : -1;
        if (hoverRow >= 0 && (hoverRow >= _rows.Count || _rows[hoverRow].Kind != DiffRowKind.Line))
        {
            hoverRow = -1;
        }

        if (button != _hoverButton || hoverRow != _hoverRow)
        {
            _hoverButton = button;
            _hoverRow = hoverRow;
            Cursor = button is not null ? _handCursor ??= new Cursor(StandardCursorType.Hand) : null;
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging)
        {
            _dragging = false;
            e.Pointer.Capture(null);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverRow >= 0 || _hoverButton is not null)
        {
            _hoverRow = -1;
            _hoverButton = null;
            Cursor = null;
            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var horizontal = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y : e.Delta.X;
        var vertical = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0 : e.Delta.Y;
        if (horizontal != 0)
        {
            _scroll.SetX(_scroll.X - horizontal * 60);
        }

        if (vertical != 0)
        {
            _scroll.SetY(_scroll.Y - vertical * 3 * RowHeight);
        }

        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (IsCommandKey(e.KeyModifiers) && e.Key == Key.C)
        {
            var text = SelectedText;
            if (text.Length > 0)
            {
                _ = Ui.CopyTextAsync(this, text);
            }

            e.Handled = true;
            return;
        }

        if (IsCommandKey(e.KeyModifiers) && e.Key == Key.A)
        {
            SelectAll();
            e.Handled = true;
            return;
        }

        var page = Math.Max(RowHeight, ViewHeight - 2 * RowHeight);
        switch (e.Key)
        {
            case Key.Escape when _selected.Count > 0:
                ClearSelection();
                break;
            case Key.Down:
                _scroll.SetY(_scroll.Y + RowHeight);
                break;
            case Key.Up:
                _scroll.SetY(_scroll.Y - RowHeight);
                break;
            case Key.PageDown:
                _scroll.SetY(_scroll.Y + page);
                break;
            case Key.PageUp:
                _scroll.SetY(_scroll.Y - page);
                break;
            case Key.Home:
                _scroll.SetY(0);
                break;
            case Key.End:
                _scroll.SetY(_scroll.MaxY);
                break;
            case Key.Right:
                _scroll.SetX(_scroll.X + 40);
                break;
            case Key.Left:
                _scroll.SetX(_scroll.X - 40);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>The row under a point (control coordinates); stickyHunk is the hunk when the point is on the sticky header.</summary>
    private int HitRow(Point position, out int stickyHunk)
    {
        stickyHunk = -1;
        if (_sticky is { } sticky && sticky.Bounds.Contains(position))
        {
            stickyHunk = sticky.Hunk;
            return -1;
        }

        return RowAt(position.Y + _scroll.Y);
    }

    /// <summary>Where the last paint put a hunk button (tests click it); null when it is not visible.</summary>
    internal Rect? ButtonBounds(int hunk, DiffActions action) =>
        _buttons.LastOrDefault(button => button.Hunk == hunk && button.Action == action)?.Bounds;

    /// <summary>The text the last paint gave a hunk button's purpose: true = it acts on the selection ("Auswahl …").</summary>
    internal bool? ButtonIsForSelection(int hunk, DiffActions action) =>
        _buttons.LastOrDefault(button => button.Hunk == hunk && button.Action == action)?.ForSelection;

    private HunkButton? ButtonAt(Point position)
    {
        // the sticky header is painted last and lies on top
        for (var index = _buttons.Count - 1; index >= 0; index--)
        {
            if (_buttons[index].Bounds.Contains(position))
            {
                return _buttons[index];
            }
        }

        return null;
    }

    private void AddRange(int from, int to)
    {
        for (var row = Math.Min(from, to); row <= Math.Max(from, to); row++)
        {
            if (row >= 0 && row < _rows.Count && _rows[row].Kind == DiffRowKind.Line)
            {
                _selected.Add(row);
            }
        }
    }

    /// <summary>A click on a hunk header selects the changed lines of the hunk.</summary>
    private void SelectHunk(int hunk)
    {
        _selected.Clear();
        for (var row = 0; row < _rows.Count; row++)
        {
            var item = _rows[row];
            if (item.Kind == DiffRowKind.Line && item.Hunk == hunk
                && item.Lines().Any(line => _diff!.Hunks[hunk].Lines[line].Kind is DiffLineKind.Added or DiffLineKind.Removed))
            {
                _selected.Add(row);
            }
        }

        Anchor = _selected.Count > 0 ? _selected.Min() : -1;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }
}
