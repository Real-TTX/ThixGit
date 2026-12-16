using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using ThixGit.Controls.Graph;
using ThixGit.Core.Git;
using ThixGit.Core.Graph;

namespace ThixGit.Controls;

/// <summary>A label on a commit row: a branch, a tag, a stash or a detached HEAD.</summary>
/// <param name="IsUpstreamOf">A remote branch that is the upstream of a local branch on the same commit: shown merged into that branch's pill.</param>
public sealed record GraphRefLabel(string Name, RefKind Kind, bool IsCurrent, bool IsUpstreamOf /* local branch tracking it shown merged */);

/// <summary>One row of the graph: its layout, its commit (null for the WIP row) and its labels.</summary>
public sealed record GraphEntry
{
    public required GraphRow Row { get; init; }

    /// <summary>Null for the WIP row.</summary>
    public CommitInfo? Commit { get; init; }

    public bool IsWorkInProgress { get; init; }

    /// <summary>"// WIP  ✎ 3  + 1  − 2"; empty shows "// WIP".</summary>
    public string WorkInProgressText { get; init; } = "";

    public IReadOnlyList<GraphRefLabel> Refs { get; init; } = [];

    /// <summary>Filtered out by search but kept for the graph (drawn at 40 % opacity).</summary>
    public bool IsDimmed { get; init; }

    /// <summary>The sha of the row (the virtual one for the WIP row).</summary>
    public string Sha => Row.Sha;
}

/// <summary>The columns of the graph, left to right.</summary>
public enum GraphColumn
{
    Refs,
    Graph,
    Message,
    Author,
    Date,
    Sha,
}

/// <summary>
/// Which columns the graph shows and how wide they are (px). The message takes the rest of the width; the graph is as wide as its lanes need
/// while <see cref="GraphWidth"/> is 0. Immutable: a resize in the header makes a new one (<see cref="CommitGraphView.ColumnsChanged"/>).
/// </summary>
public sealed record GraphColumns
{
    public static GraphColumns Default { get; } = new();

    public bool ShowRefs { get; init; } = true;

    public double RefsWidth { get; init; } = 190;

    public bool ShowGraph { get; init; } = true;

    /// <summary>0 = as wide as the lanes of the rows need.</summary>
    public double GraphWidth { get; init; }

    public bool ShowMessage { get; init; } = true;

    public bool ShowAuthor { get; init; } = true;

    public double AuthorWidth { get; init; } = 140;

    public bool ShowDate { get; init; } = true;

    public double DateWidth { get; init; } = 104;

    public bool ShowSha { get; init; } = true;

    public double ShaWidth { get; init; } = 76;

    /// <summary>The German title in the header.</summary>
    public static string Title(GraphColumn column) => column switch
    {
        GraphColumn.Refs => "Branch / Tag",
        GraphColumn.Graph => "Graph",
        GraphColumn.Message => T("Commit-Nachricht", "Commit message"),
        GraphColumn.Author => T("Autor", "Author"),
        GraphColumn.Date => T("Datum", "Date"),
        _ => "SHA",
    };

    /// <summary>The narrowest a column can be resized to.</summary>
    public static double MinWidth(GraphColumn column) => column switch
    {
        GraphColumn.Refs => 60,
        GraphColumn.Graph => 32,
        GraphColumn.Message => 120,
        GraphColumn.Sha => 56,
        _ => 64,
    };

    public bool IsVisible(GraphColumn column) => column switch
    {
        GraphColumn.Refs => ShowRefs,
        GraphColumn.Graph => ShowGraph,
        GraphColumn.Message => ShowMessage,
        GraphColumn.Author => ShowAuthor,
        GraphColumn.Date => ShowDate,
        _ => ShowSha,
    };

    /// <summary>The width set for a column (0 for the message, which takes the rest, and for an automatic graph).</summary>
    public double WidthOf(GraphColumn column) => column switch
    {
        GraphColumn.Refs => RefsWidth,
        GraphColumn.Graph => GraphWidth,
        GraphColumn.Author => AuthorWidth,
        GraphColumn.Date => DateWidth,
        GraphColumn.Sha => ShaWidth,
        _ => 0,
    };

    public GraphColumns WithVisible(GraphColumn column, bool visible) => column switch
    {
        GraphColumn.Refs => this with { ShowRefs = visible },
        GraphColumn.Graph => this with { ShowGraph = visible },
        GraphColumn.Message => this with { ShowMessage = visible },
        GraphColumn.Author => this with { ShowAuthor = visible },
        GraphColumn.Date => this with { ShowDate = visible },
        _ => this with { ShowSha = visible },
    };

    /// <summary>A new width (at least <see cref="MinWidth"/>); the message has none of its own.</summary>
    public GraphColumns WithWidth(GraphColumn column, double width)
    {
        var value = Math.Round(Math.Max(MinWidth(column), width));
        return column switch
        {
            GraphColumn.Refs => this with { RefsWidth = value },
            GraphColumn.Graph => this with { GraphWidth = value },
            GraphColumn.Author => this with { AuthorWidth = value },
            GraphColumn.Date => this with { DateWidth = value },
            GraphColumn.Sha => this with { ShaWidth = value },
            _ => this,
        };
    }
}

/// <summary>
/// The commit graph: a header with resizable columns, the rows drawn with a <see cref="Avalonia.Media.DrawingContext"/> (only the visible ones –
/// smooth at 100 000 rows) and a scroll bar. Lanes in the colours of the data palette, nodes with the author's initials, a ring for merges, a
/// dashed node for the work in progress; ref chips at the left, message, author, relative date and short sha. Click selects, double click or
/// Enter activates, right click asks for a context menu, a branch chip can be dragged onto another row; the keyboard moves the selection. All
/// state belongs to the instance: several graphs in one window work side by side.
/// </summary>
public sealed partial class CommitGraphView : Control
{
    public const double RowHeight = 28;
    public const double HeaderHeight = 28;
    public const double LaneSpacing = 16;

    /// <summary><see cref="NearEnd"/> fires when the last visible row is this close to the end.</summary>
    public const int NearEndDistance = 200;

    public static readonly DirectProperty<CommitGraphView, IReadOnlyList<GraphEntry>> ItemsProperty =
        AvaloniaProperty.RegisterDirect<CommitGraphView, IReadOnlyList<GraphEntry>>(nameof(Items), view => view.Items, (view, value) => view.Items = value);

    public static readonly DirectProperty<CommitGraphView, string?> SelectedShaProperty =
        AvaloniaProperty.RegisterDirect<CommitGraphView, string?>(nameof(SelectedSha), view => view.SelectedSha, (view, value) => view.SelectedSha = value);

    public static readonly DirectProperty<CommitGraphView, GraphColumns> ColumnsProperty =
        AvaloniaProperty.RegisterDirect<CommitGraphView, GraphColumns>(nameof(Columns), view => view.Columns, (view, value) => view.Columns = value);

    public static readonly DirectProperty<CommitGraphView, string?> HighlightProperty =
        AvaloniaProperty.RegisterDirect<CommitGraphView, string?>(nameof(Highlight), view => view.Highlight, (view, value) => view.Highlight = value);

    private readonly ScrollBar _scrollBar;
    private IReadOnlyList<GraphEntry> _items = [];
    private Dictionary<string, int> _indexBySha = new(StringComparer.Ordinal);
    private string? _selectedSha;
    private GraphColumns _columns = GraphColumns.Default;
    private string? _highlight;
    private double _offset;
    private int _maxLanes = 1;
    private bool _nearEndRaised;
    private bool _updatingScrollBar;
    private WorkInProgressConnector? _connector;
    private GraphPainter? _painter;
    private Size _arrangedSize;

    public CommitGraphView()
    {
        Focusable = true;
        ClipToBounds = true;
        _scrollBar = new ScrollBar { Orientation = Orientation.Vertical, SmallChange = RowHeight, Minimum = 0, IsVisible = false };
        _scrollBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_updatingScrollBar)
            {
                SetOffset(_scrollBar.Value);
            }
        };
        VisualChildren.Add(_scrollBar);
        LogicalChildren.Add(_scrollBar);
        ActualThemeVariantChanged += (_, _) =>
        {
            _painter = null;
            InvalidateVisual();
        };
    }

    /// <summary>Raised when the selected row changes (by a click, the keyboard or <see cref="SelectedSha"/>); null = nothing selected.</summary>
    public event EventHandler<GraphEntry?>? SelectionChanged;

    /// <summary>Double click or Enter on a row (<see cref="ActivatedLabel"/>: the chip the double click hit).</summary>
    public event EventHandler<GraphEntry>? ItemActivated;

    /// <summary>The chip under the double click that raised <see cref="ItemActivated"/> (null: the row itself, or Enter).</summary>
    public GraphRefLabel? ActivatedLabel { get; private set; }

    /// <summary>A left click on a row – also on the row already selected (SelectionChanged does not come then).</summary>
    public event EventHandler<GraphEntry>? ItemClicked;

    /// <summary>
    /// Right click on a row or on a ref label of it (Label set), or the menu key / Shift+F10 on the selected row; Where is relative to this
    /// control (the pointer, or the row's left edge). Hides Control.ContextRequested (the routed event of Avalonia).
    /// </summary>
    public new event EventHandler<(GraphEntry Entry, GraphRefLabel? Label, Point Where)>? ContextRequested;

    /// <summary>A branch label was dragged onto another row (TargetLabel: the label it was dropped on, if any).</summary>
    public event EventHandler<(GraphRefLabel Dragged, GraphEntry Target, GraphRefLabel? TargetLabel)>? RefDropped;

    /// <summary>The visible rows came within <see cref="NearEndDistance"/> rows of the end: load the next page (once per <see cref="Items"/>).</summary>
    public event EventHandler? NearEnd;

    /// <summary>The person resized a column or switched one on or off in the header (save <see cref="Columns"/> to keep it).</summary>
    public event EventHandler<GraphColumns>? ColumnsChanged;

    /// <summary>Dates as "12.12.2026 14:32" instead of "vor 3 Std." in every graph (a setting of the app; applies at the next paint).</summary>
    public static bool UseAbsoluteDates { get; set; }

    /// <summary>The rows to show.</summary>
    public IReadOnlyList<GraphEntry> Items
    {
        get => _items;
        set
        {
            var items = value ?? [];
            if (ReferenceEquals(items, _items))
            {
                return;
            }

            var old = _items;
            _items = items;
            IndexItems();
            _nearEndRaised = false;
            RaisePropertyChanged(ItemsProperty, old, items);
            UpdateScrollRange();
            InvalidateVisual();
            CheckNearEnd();
        }
    }

    public string? SelectedSha
    {
        get => _selectedSha;
        set
        {
            if (string.Equals(value, _selectedSha, StringComparison.Ordinal))
            {
                return;
            }

            var old = _selectedSha;
            _selectedSha = value;
            RaisePropertyChanged(SelectedShaProperty, old, value);
            InvalidateVisual();
            SelectionChanged?.Invoke(this, SelectedEntry);
        }
    }

    /// <summary>The entry of <see cref="SelectedSha"/> (null when it is not among the rows).</summary>
    public GraphEntry? SelectedEntry => _selectedSha is not null && _indexBySha.TryGetValue(_selectedSha, out var index) ? _items[index] : null;

    /// <summary>Which columns, their widths (refs, graph, message, author, date, sha).</summary>
    public GraphColumns Columns
    {
        get => _columns;
        set
        {
            var columns = value ?? GraphColumns.Default;
            if (columns == _columns)
            {
                return;
            }

            var old = _columns;
            _columns = columns;
            RaisePropertyChanged(ColumnsProperty, old, columns);
            InvalidateVisual();
        }
    }

    /// <summary>Search text to highlight in the messages.</summary>
    public string? Highlight
    {
        get => _highlight;
        set
        {
            if (string.Equals(value, _highlight, StringComparison.Ordinal))
            {
                return;
            }

            var old = _highlight;
            _highlight = value;
            RaisePropertyChanged(HighlightProperty, old, value);
            InvalidateVisual();
        }
    }

    /// <summary>Scrolls so that the row of <paramref name="sha"/> is visible (centred when it was far away).</summary>
    public void ScrollIntoView(string sha)
    {
        if (_indexBySha.TryGetValue(sha, out var index))
        {
            ScrollIndexIntoView(index, center: true);
        }
    }

    /// <summary>The index of a row by its sha, -1 when it is not shown.</summary>
    public int IndexOf(string sha) => _indexBySha.TryGetValue(sha, out var index) ? index : -1;

    /// <summary>The scroll position in px (rows × <see cref="RowHeight"/>).</summary>
    internal double Offset => _offset;

    /// <summary>The first row that is (at least partly) visible.</summary>
    internal int FirstVisibleIndex => (int)Math.Floor(_offset / RowHeight);

    /// <summary>How many rows fit into the visible height (partly visible ones included).</summary>
    internal int VisibleRowCount => (int)Math.Ceiling(RowsHeight / RowHeight) + 1;

    private double RowsHeight => Math.Max(0, Bounds.Height - HeaderHeight);

    private double RowsWidth => Math.Max(0, Bounds.Width - (_scrollBar.IsVisible ? _scrollBar.DesiredSize.Width : 0));

    private double MaxOffset => Math.Max(0, _items.Count * RowHeight - RowsHeight);

    private GraphPainter Painter => _painter ??= new GraphPainter(this);

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        _scrollBar.Measure(new Size(double.PositiveInfinity, Math.Max(0, availableSize.Height - HeaderHeight)));
        var width = double.IsInfinity(availableSize.Width) ? 900 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? 480 : availableSize.Height;
        return new Size(width, height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        var barWidth = _scrollBar.DesiredSize.Width;
        _scrollBar.Arrange(new Rect(finalSize.Width - barWidth, HeaderHeight, barWidth, Math.Max(0, finalSize.Height - HeaderHeight)));
        if (finalSize != _arrangedSize)
        {
            // Bounds take the new size only after this method: the scroll range follows right after.
            _arrangedSize = finalSize;
            Dispatcher.UIThread.Post(() =>
            {
                UpdateScrollRange();
                CheckNearEnd();
            });
        }

        return finalSize;
    }

    private void IndexItems()
    {
        var index = new Dictionary<string, int>(_items.Count, StringComparer.Ordinal);
        var maxLanes = 1;
        _connector = null;
        for (var row = 0; row < _items.Count; row++)
        {
            var entry = _items[row];
            index.TryAdd(entry.Row.Sha, row);
            maxLanes = Math.Max(maxLanes, entry.Row.Width);
        }

        _indexBySha = index;
        _maxLanes = maxLanes;
        FindWorkInProgressConnector();
    }

    /// <summary>
    /// A WIP row from <see cref="GraphLayout.WorkInProgressRow"/> whose HEAD is not the next row: its line to HEAD is not in the rows, the
    /// graph draws it over the rows in between.
    /// </summary>
    private void FindWorkInProgressConnector()
    {
        for (var row = 0; row < _items.Count; row++)
        {
            var wip = _items[row].Row;
            if (!wip.IsWorkInProgress || wip.HeadSha is null || !_indexBySha.TryGetValue(wip.HeadSha, out var head) || head <= row)
            {
                continue;
            }

            var next = _items[row + 1].Row;
            var continued = next.Lines.Any(line => line.FromLane == wip.Lane && line.Span != GraphSpan.CenterToBottom && line.IsDashed);
            if (!continued)
            {
                _connector = new WorkInProgressConnector(row, head, wip.Lane, wip.Color);
            }

            return;
        }
    }

    private void SetOffset(double value)
    {
        var offset = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, MaxOffset);
        if (Math.Abs(offset - _offset) < 0.01)
        {
            return;
        }

        _offset = offset;
        SyncScrollBar();
        InvalidateVisual();
        CheckNearEnd();
    }

    private void UpdateScrollRange()
    {
        var visible = MaxOffset > 0;
        if (_scrollBar.IsVisible != visible)
        {
            _scrollBar.IsVisible = visible;
        }

        if (_offset > MaxOffset)
        {
            _offset = MaxOffset;
            InvalidateVisual();
        }

        SyncScrollBar();
    }

    private void SyncScrollBar()
    {
        _updatingScrollBar = true;
        try
        {
            _scrollBar.Maximum = MaxOffset;
            _scrollBar.ViewportSize = RowsHeight;
            _scrollBar.LargeChange = Math.Max(RowHeight, RowsHeight - RowHeight);
            _scrollBar.Value = _offset;
        }
        finally
        {
            _updatingScrollBar = false;
        }
    }

    private void ScrollIndexIntoView(int index, bool center)
    {
        var top = index * RowHeight;
        if (top >= _offset && top + RowHeight <= _offset + RowsHeight)
        {
            return;
        }

        var far = top < _offset - RowsHeight || top > _offset + 2 * RowsHeight;
        if (center && far)
        {
            SetOffset(top - (RowsHeight - RowHeight) / 2);
            return;
        }

        SetOffset(top < _offset ? top : top + RowHeight - RowsHeight);
    }

    /// <summary>Fires <see cref="NearEnd"/> once per list when the visible rows reach the last <see cref="NearEndDistance"/>.</summary>
    private void CheckNearEnd()
    {
        if (_nearEndRaised || _items.Count == 0 || Bounds.Height <= 0)
        {
            return;
        }

        var lastVisible = FirstVisibleIndex + VisibleRowCount;
        if (lastVisible < _items.Count - NearEndDistance)
        {
            return;
        }

        _nearEndRaised = true;
        Dispatcher.UIThread.Post(() => NearEnd?.Invoke(this, EventArgs.Empty));
    }

    private void Select(int index, bool scroll)
    {
        if (index < 0 || index >= _items.Count)
        {
            return;
        }

        SelectedSha = _items[index].Row.Sha;
        if (scroll)
        {
            ScrollIndexIntoView(index, center: false);
        }
    }

    private void RaiseColumnsChanged() => ColumnsChanged?.Invoke(this, _columns);

    /// <summary>The dashed line from a WIP row to its HEAD over the rows in between.</summary>
    private sealed record WorkInProgressConnector(int WorkInProgressIndex, int HeadIndex, int Lane, int Color);
}
