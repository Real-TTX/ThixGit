using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ThixGit.Core.Git;

namespace ThixGit.Controls;

public enum DiffLayout { Unified, SideBySide }

[Flags]
public enum DiffActions { None = 0, Stage = 1, Unstage = 2, Discard = 4 }

/// <summary>
/// The diff of one file, drawn with a <see cref="Avalonia.Media.DrawingContext"/> (only the visible rows – smooth at 20 000 lines): unified or
/// side by side (a removed line next to the added line that replaced it), gutters with line numbers, the theme's success and danger tints for
/// added and removed lines with the changed words marked stronger, hunk headers with the buttons of <see cref="Actions"/> (the header of the
/// hunk at the top stays visible while it scrolls), "\ Kein Zeilenumbruch am Dateiende", a ↵ on lines with CRLF when the file mixes line endings,
/// notices for binary and too large files, horizontal scrolling. Lines are selected by click, drag and Shift-click (Ctrl/Cmd-click toggles);
/// the hunk buttons then act on the selection ("Auswahl stagen" …), Ctrl/Cmd+C copies its text. All state belongs to the instance: several
/// diff views in one window work side by side.
/// </summary>
public sealed partial class DiffView : Control
{
    public const double RowHeight = 20;
    public const double HunkHeaderHeight = 36;
    public const double NoticeHeight = 30;
    private const double SignWidth = 18;
    private const double TextGap = 4;
    private const double TextEndPadding = 32;

    private readonly ScrollPair _scroll;
    private readonly HashSet<int> _selected = [];
    private FileDiff? _diff;
    private DiffLayout _layout;
    private DiffActions _actions;
    private int _tabWidth = 4;
    private IReadOnlyList<DiffRow> _rows = [];
    private double[] _tops = [0];
    private Dictionary<(int Hunk, int Line), IReadOnlyList<(int Start, int Length)>> _words = [];
    private bool _mixedEndings;
    private int _maxDisplayLength;
    private int _numberDigits = 3;
    private DiffPaint? _paint;
    private double? _pendingScroll;

    public DiffView()
    {
        Focusable = true;
        ClipToBounds = true;
        _scroll = new ScrollPair(InvalidateVisual);
        VisualChildren.Add(_scroll.Vertical);
        VisualChildren.Add(_scroll.Horizontal);
        LogicalChildren.Add(_scroll.Vertical);
        LogicalChildren.Add(_scroll.Horizontal);
        ActualThemeVariantChanged += (_, _) =>
        {
            _paint = null;
            InvalidateMeasure();
            InvalidateVisual();
        };
    }

    /// <summary>"Hunk stagen" / "Auswahl stagen": the hunk or the selected lines, for <c>GitService.StagePatchAsync</c>.</summary>
    public event EventHandler<PatchSelection>? StageRequested;

    /// <summary>"Hunk zurücknehmen" / "Auswahl zurücknehmen" (an index diff).</summary>
    public event EventHandler<PatchSelection>? UnstageRequested;

    /// <summary>"Verwerfen" / "Auswahl verwerfen" (a working-tree diff; the host confirms).</summary>
    public event EventHandler<PatchSelection>? DiscardRequested;

    /// <summary>The selection changed (a click, a drag, the keyboard or a new diff).</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>The diff shown; null shows nothing. The selection is cleared; the scroll position stays when it is the same file again.</summary>
    public FileDiff? Diff
    {
        get => _diff;
        set
        {
            var samePath = value is not null && _diff is not null && value.Path == _diff.Path;
            _diff = value;
            _selected.Clear();
            Anchor = -1;
            Rebuild();
            if (!samePath)
            {
                _scroll.Reset();
            }

            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public DiffLayout Layout
    {
        get => _layout;
        set
        {
            if (value == _layout)
            {
                return;
            }

            // keep the selected lines over the switch
            var lines = SelectedLines().ToHashSet();
            _layout = value;
            Rebuild();
            _selected.Clear();
            for (var row = 0; row < _rows.Count; row++)
            {
                if (_rows[row].Kind == DiffRowKind.Line && _rows[row].Lines().Any(line => lines.Contains((_rows[row].Hunk, line))))
                {
                    _selected.Add(row);
                }
            }

            Anchor = _selected.Count > 0 ? _selected.Min() : -1;
        }
    }

    /// <summary>Which buttons the hunk headers show (and what the selection can do).</summary>
    public DiffActions Actions
    {
        get => _actions;
        set
        {
            _actions = value;
            InvalidateVisual();
        }
    }

    /// <summary>Spaces per tab (1 … 16).</summary>
    public int TabWidth
    {
        get => _tabWidth;
        set
        {
            var width = Math.Clamp(value, 1, 16);
            if (width == _tabWidth)
            {
                return;
            }

            _tabWidth = width;
            Rebuild();
        }
    }

    /// <summary>The rows in the current layout.</summary>
    public IReadOnlyList<DiffRow> Rows => _rows;

    /// <summary>The selected change lines as a selection for partial staging; null when no added or removed line is selected.</summary>
    public PatchSelection? SelectedPatch
    {
        get
        {
            if (_diff is null)
            {
                return null;
            }

            var lines = SelectedLines()
                .Where(item => _diff.Hunks[item.Hunk].Lines[item.Line].Kind is DiffLineKind.Added or DiffLineKind.Removed)
                .Distinct()
                .OrderBy(item => item.Hunk)
                .ThenBy(item => item.Line)
                .ToList();
            return lines.Count == 0 ? null : new PatchSelection([], lines);
        }
    }

    /// <summary>The number of selected added or removed lines.</summary>
    public int SelectedChangeCount => SelectedPatch?.Lines.Count ?? 0;

    /// <summary>The text of the selected lines (side by side: of the side the selection started on), one line per row.</summary>
    public string SelectedText
    {
        get
        {
            if (_diff is null)
            {
                return "";
            }

            var texts = new List<string>();
            foreach (var row in _selected.Order())
            {
                var item = _rows[row];
                var index = _layout == DiffLayout.Unified ? item.Left : SelectionSide == 0 ? item.Left : item.Right;
                if (index < 0)
                {
                    continue;
                }

                var line = _diff.Hunks[item.Hunk].Lines[index];
                if (line.Kind != DiffLineKind.NoNewlineAtEnd)
                {
                    texts.Add(line.Text);
                }
            }

            return string.Join(Environment.NewLine, texts);
        }
    }

    /// <summary>Selects the rows that hold the lines <paramref name="firstLine"/> … <paramref name="lastLine"/> of a hunk (snapshots, tests).</summary>
    public void SelectLines(int hunk, int firstLine, int lastLine)
    {
        _selected.Clear();
        for (var row = 0; row < _rows.Count; row++)
        {
            var item = _rows[row];
            if (item.Kind == DiffRowKind.Line && item.Hunk == hunk && item.Lines().Any(line => line >= firstLine && line <= lastLine))
            {
                _selected.Add(row);
            }
        }

        Anchor = _selected.Count > 0 ? _selected.Min() : -1;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>Selects every line.</summary>
    public void SelectAll()
    {
        _selected.Clear();
        for (var row = 0; row < _rows.Count; row++)
        {
            if (_rows[row].Kind == DiffRowKind.Line)
            {
                _selected.Add(row);
            }
        }

        Anchor = _selected.Count > 0 ? _selected.Min() : -1;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    public void ClearSelection()
    {
        if (_selected.Count == 0)
        {
            return;
        }

        _selected.Clear();
        Anchor = -1;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>The top of a row in content coordinates (tests, scrolling).</summary>
    public double RowTop(int row) => _tops[Math.Clamp(row, 0, _rows.Count)];

    /// <summary>The vertical scroll position (px).</summary>
    public double VerticalOffset => _scroll.Y;

    /// <summary>The horizontal scroll position (px).</summary>
    public double HorizontalOffset => _scroll.X;

    /// <summary>Scrolls so that the row is at the top (or as far as it goes).</summary>
    public void ScrollToRow(int row)
    {
        // also right after a new diff, before its layout: the position is taken again once the sizes are known
        _pendingScroll = RowTop(row);
        _scroll.SetY(RowTop(row));
        InvalidateArrange();
    }

    /// <summary>Scrolls horizontally (tests).</summary>
    internal void ScrollHorizontally(double x) => _scroll.SetX(x);

    /// <summary>How many rows the last paint drew.</summary>
    internal int RenderedRowCount { get; private set; }

    /// <summary>The row the selection started at (-1 none).</summary>
    private int Anchor { get; set; } = -1;

    /// <summary>Side by side: 0 = the selection started on the old side, 1 = on the new side.</summary>
    private int SelectionSide { get; set; } = 1;

    private DiffPaint Paint => _paint ??= new DiffPaint(this);

    private double ViewWidth => Math.Max(0, Bounds.Width - _scroll.VerticalWidth);

    private double ViewHeight => Math.Max(0, Bounds.Height - _scroll.HorizontalHeight);

    private double NumberWidth => _numberDigits * Paint.CharWidth + 20;

    /// <summary>Where the code starts (unified; side by side relative to its half).</summary>
    private double TextLeft => (_layout == DiffLayout.Unified ? 2 * NumberWidth : NumberWidth) + SignWidth + TextGap;

    /// <summary>The width of one side of the side-by-side layout.</summary>
    private double HalfWidth => Math.Floor(ViewWidth / 2);

    private double TextAreaWidth => (_layout == DiffLayout.Unified ? ViewWidth : HalfWidth) - TextLeft;

    private IEnumerable<(int Hunk, int Line)> SelectedLines()
    {
        foreach (var row in _selected)
        {
            if (row >= _rows.Count)
            {
                continue;
            }

            var item = _rows[row];
            foreach (var line in item.Lines())
            {
                yield return (item.Hunk, line);
            }
        }
    }

    private void Rebuild()
    {
        _rows = DiffRows.Build(_diff, _layout);
        _tops = new double[_rows.Count + 1];
        for (var row = 0; row < _rows.Count; row++)
        {
            _tops[row + 1] = _tops[row] + HeightOf(_rows[row]);
        }

        _words = DiffRows.WordChanges(_diff);
        var withReturn = false;
        var withoutReturn = false;
        var maxLength = 0;
        var maxNumber = 0;
        foreach (var hunk in _diff?.Hunks ?? [])
        {
            maxNumber = Math.Max(maxNumber, Math.Max(hunk.OldStart + hunk.OldCount, hunk.NewStart + hunk.NewCount));
            foreach (var line in hunk.Lines)
            {
                if (line.Kind == DiffLineKind.NoNewlineAtEnd)
                {
                    continue;
                }

                withReturn |= line.HasCarriageReturn;
                withoutReturn |= !line.HasCarriageReturn;
                maxLength = Math.Max(maxLength, TabExpansion.DisplayLength(line.Text, _tabWidth));
            }
        }

        _mixedEndings = withReturn && withoutReturn;
        _maxDisplayLength = maxLength + (_mixedEndings ? 2 : 0);
        _numberDigits = Math.Max(3, maxNumber.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
        InvalidateMeasure();
        InvalidateArrange();
        InvalidateVisual();
    }

    private static double HeightOf(DiffRow row) => row.Kind switch
    {
        DiffRowKind.HunkHeader => HunkHeaderHeight,
        DiffRowKind.Notice => NoticeHeight,
        _ => RowHeight,
    };

    /// <summary>The row at a height in content coordinates (-1 above, Count below).</summary>
    private int RowAt(double contentY)
    {
        if (_rows.Count == 0 || contentY < 0)
        {
            return -1;
        }

        if (contentY >= _tops[^1])
        {
            return _rows.Count;
        }

        int low = 0, high = _rows.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_tops[middle] <= contentY)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        _scroll.Measure();
        var width = double.IsInfinity(availableSize.Width) ? 900 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 480 : availableSize.Height;
        return new Size(width, height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        // twice: a shown bar takes space from the other direction
        for (var pass = 0; pass < 2; pass++)
        {
            var viewWidth = Math.Max(0, finalSize.Width - _scroll.VerticalWidth);
            var viewHeight = Math.Max(0, finalSize.Height - _scroll.HorizontalHeight);
            var textArea = (_layout == DiffLayout.Unified ? viewWidth : Math.Floor(viewWidth / 2)) - TextLeft;
            var codeWidth = _maxDisplayLength * Paint.CharWidth + TextEndPadding;
            _scroll.Update(viewWidth + Math.Max(0, codeWidth - textArea), _tops[^1], viewWidth, viewHeight);
        }

        if (_pendingScroll is { } pending)
        {
            _pendingScroll = null;
            _scroll.SetY(pending);
        }

        _scroll.Arrange(finalSize);
        return finalSize;
    }

    private void RaiseAction(DiffActions action, PatchSelection selection)
    {
        var handler = action switch
        {
            DiffActions.Stage => StageRequested,
            DiffActions.Unstage => UnstageRequested,
            _ => DiscardRequested,
        };
        handler?.Invoke(this, selection);
    }

    /// <summary>The hunks that hold selected change lines.</summary>
    private HashSet<int> HunksWithSelection() => SelectedPatch?.Lines.Select(item => item.Hunk).ToHashSet() ?? [];

    private static bool IsCommandKey(KeyModifiers modifiers) =>
        modifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
}
