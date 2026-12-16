using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ThixGit.Controls;
using ThixGit.Controls.Graph;
using ThixGit.Core.Git;
using ThixGit.Core.Infrastructure;

namespace ThixGit.Views;

/// <summary>
/// Blame of one file, drawn (only the visible lines): a gutter that names the commit of every block of lines (short sha, author, date and the
/// subject below when the block has room), the blocks in alternating tints, line numbers and the code in the monospace font. A click on a line
/// raises <see cref="CommitActivated"/> with its commit (not for lines that are not committed yet). Several per window work.
/// </summary>
public sealed class BlameView : Control
{
    public const double RowHeight = 20;
    public const double GutterWidth = 320;

    /// <summary>The sha git gives lines that are not committed yet.</summary>
    private const string UncommittedSha = "0000000000000000000000000000000000000000";

    private readonly ScrollPair _scroll;
    private IReadOnlyList<BlameLine> _lines = [];
    private int[] _blockOf = [];
    private int[] _blockStart = [];
    private int _maxDisplayLength;
    private int _tabWidth = 4;
    private int _hoverBlock = -1;
    private DiffPaint? _paint;
    private Cursor? _handCursor;

    public BlameView()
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
            InvalidateVisual();
        };
    }

    /// <summary>A line was clicked: the sha of its commit.</summary>
    public event EventHandler<string>? CommitActivated;

    /// <summary>The blamed lines in file order.</summary>
    public IReadOnlyList<BlameLine> Lines
    {
        get => _lines;
        set
        {
            _lines = value ?? [];
            _blockOf = new int[_lines.Count];
            var starts = new List<int>();
            var maxLength = 0;
            for (var index = 0; index < _lines.Count; index++)
            {
                if (index == 0 || _lines[index].Sha != _lines[index - 1].Sha)
                {
                    starts.Add(index);
                }

                _blockOf[index] = starts.Count - 1;
                maxLength = Math.Max(maxLength, TabExpansion.DisplayLength(_lines[index].Text, _tabWidth));
            }

            _blockStart = [.. starts];
            _maxDisplayLength = maxLength;
            _scroll.Reset();
            InvalidateArrange();
            InvalidateVisual();
        }
    }

    public int TabWidth
    {
        get => _tabWidth;
        set
        {
            _tabWidth = Math.Clamp(value, 1, 16);
            InvalidateVisual();
        }
    }

    /// <summary>The number of commit blocks (tests).</summary>
    public int BlockCount => _blockStart.Length;

    /// <summary>"Now" for the relative dates (tests and snapshots pin it).</summary>
    public DateTimeOffset? Now { get; set; }

    private DiffPaint Paint => _paint ??= new DiffPaint(this);

    private double ViewWidth => Math.Max(0, Bounds.Width - _scroll.VerticalWidth);

    private double ViewHeight => Math.Max(0, Bounds.Height - _scroll.HorizontalHeight);

    private double NumberWidth => Math.Max(3, _lines.Count.ToString(CultureInfo.InvariantCulture).Length) * Paint.CharWidth + 24;

    private double TextLeft => GutterWidth + NumberWidth + 8;

    /// <summary>Clicks a line (tests): raises <see cref="CommitActivated"/> like the pointer does.</summary>
    internal void Activate(int line)
    {
        if (line >= 0 && line < _lines.Count && _lines[line].Sha != UncommittedSha)
        {
            CommitActivated?.Invoke(this, _lines[line].Sha);
        }
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        _scroll.Measure();
        return new Size(double.IsInfinity(availableSize.Width) ? 900 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 480 : availableSize.Height);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var viewWidth = Math.Max(0, finalSize.Width - _scroll.VerticalWidth);
            var viewHeight = Math.Max(0, finalSize.Height - _scroll.HorizontalHeight);
            var codeWidth = _maxDisplayLength * Paint.CharWidth + 32;
            _scroll.Update(viewWidth + Math.Max(0, codeWidth - (viewWidth - TextLeft)), _lines.Count * RowHeight, viewWidth, viewHeight);
        }

        _scroll.Arrange(finalSize);
        return finalSize;
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var paint = Paint;
        var view = new Rect(0, 0, ViewWidth, ViewHeight);
        context.FillRectangle(paint.Surface, new Rect(Bounds.Size));
        if (_lines.Count == 0)
        {
            return;
        }

        var now = Now ?? AppClock.Now;
        using (context.PushClip(view))
        {
            var first = Math.Max(0, (int)Math.Floor(_scroll.Y / RowHeight));
            var last = Math.Min(_lines.Count - 1, (int)Math.Floor((_scroll.Y + view.Height) / RowHeight));
            for (var index = first; index <= last; index++)
            {
                var rect = new Rect(0, index * RowHeight - _scroll.Y, view.Width, RowHeight);
                var block = _blockOf[index];
                if (block % 2 == 1)
                {
                    context.FillRectangle(paint.Background2, rect);
                }

                if (block == _hoverBlock)
                {
                    context.FillRectangle(paint.Hover, rect);
                }
            }

            for (var index = first; index <= last; index++)
            {
                var y = index * RowHeight - _scroll.Y;
                var block = _blockOf[index];
                var start = _blockStart[block];
                var end = block + 1 < _blockStart.Length ? _blockStart[block + 1] : _lines.Count;
                if (index == start || index == first)
                {
                    RenderBlockLabel(context, paint, block, start, end, Math.Max(start, first), now);
                }

                var number = paint.Label((index + 1).ToString(CultureInfo.InvariantCulture), paint.TextFaint, 11.5, mono: true);
                context.DrawText(number, new Point(GutterWidth + NumberWidth - 10 - number.Width, y + (RowHeight - number.Height) / 2));
                using (context.PushClip(new Rect(TextLeft - 2, y, Math.Max(0, view.Width - TextLeft + 2), RowHeight)))
                {
                    var code = paint.Code(TabExpansion.Expand(_lines[index].Text, _tabWidth).Text, paint.Text);
                    context.DrawText(code, new Point(TextLeft - _scroll.X, y + (RowHeight - code.Height) / 2));
                }
            }

            context.DrawLine(paint.BorderPen, new Point(GutterWidth + 0.5, 0), new Point(GutterWidth + 0.5, Math.Min(view.Height, _lines.Count * RowHeight - _scroll.Y)));
        }
    }

    /// <summary>The label of a block in the gutter, from its first visible line: sha, author, date; the subject in the line below.</summary>
    private void RenderBlockLabel(DrawingContext context, DiffPaint paint, int block, int start, int end, int firstShown, DateTimeOffset now)
    {
        var line = _lines[start];
        var y = firstShown * RowHeight - _scroll.Y;
        var uncommitted = line.Sha == UncommittedSha;
        var x = 14.0;
        var sha = paint.Label(uncommitted ? "–––––––" : line.Sha[..Math.Min(7, line.Sha.Length)], uncommitted ? paint.TextFaint : paint.AccentText, 11.5, mono: true);
        context.DrawText(sha, new Point(x, y + (RowHeight - sha.Height) / 2));
        x += 7 * paint.CharWidth * 0.92 + 12;
        var date = paint.Label(uncommitted ? "" : GraphText.Relative(line.When, now), paint.TextMuted, 12);
        var dateX = GutterWidth - 14 - date.Width;
        var author = paint.Label(uncommitted ? T("Nicht committet", "Not committed") : line.Author, paint.Text, 12, bold: false, maxWidth: Math.Max(10, dateX - x - 10));
        context.DrawText(author, new Point(x, y + (RowHeight - author.Height) / 2));
        context.DrawText(date, new Point(dateX, y + (RowHeight - date.Height) / 2));
        if (!uncommitted && end - firstShown >= 2)
        {
            var summary = paint.Label(line.Summary, paint.TextMuted, 12, maxWidth: GutterWidth - 28);
            context.DrawText(summary, new Point(14, y + RowHeight + (RowHeight - summary.Height) / 2));
        }
    }

    private int LineAt(Point position) =>
        position.X > ViewWidth || position.Y > ViewHeight ? -1 : (int)Math.Floor((position.Y + _scroll.Y) / RowHeight) is var line && line < _lines.Count ? line : -1;

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        var line = LineAt(e.GetPosition(this));
        if (line >= 0)
        {
            e.Handled = true;
            Activate(line);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var line = LineAt(e.GetPosition(this));
        var block = line >= 0 && _lines[line].Sha != UncommittedSha ? _blockOf[line] : -1;
        if (block != _hoverBlock)
        {
            _hoverBlock = block;
            Cursor = block >= 0 ? _handCursor ??= new Cursor(StandardCursorType.Hand) : null;
            if (block >= 0)
            {
                ToolTip.SetTip(this, $"{_lines[line].Summary}\n{_lines[line].Author} · {GraphText.Numeric(_lines[line].When)}");
            }
            else
            {
                ToolTip.SetTip(this, null);
            }

            InvalidateVisual();
        }
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hoverBlock = -1;
        Cursor = null;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.X != 0)
        {
            _scroll.SetX(_scroll.X - (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? e.Delta.Y : e.Delta.X) * 60);
        }
        else
        {
            _scroll.SetY(_scroll.Y - e.Delta.Y * 3 * RowHeight);
        }

        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var page = Math.Max(RowHeight, ViewHeight - 2 * RowHeight);
        switch (e.Key)
        {
            case Key.Down: _scroll.SetY(_scroll.Y + RowHeight); break;
            case Key.Up: _scroll.SetY(_scroll.Y - RowHeight); break;
            case Key.PageDown: _scroll.SetY(_scroll.Y + page); break;
            case Key.PageUp: _scroll.SetY(_scroll.Y - page); break;
            case Key.Home: _scroll.SetY(0); break;
            case Key.End: _scroll.SetY(_scroll.MaxY); break;
            default: return;
        }

        e.Handled = true;
    }
}
