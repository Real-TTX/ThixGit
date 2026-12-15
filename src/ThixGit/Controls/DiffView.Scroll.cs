using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace ThixGit.Controls;

/// <summary>
/// The two scroll bars of a drawn view (<see cref="DiffView"/>, <see cref="Views.BlameView"/>): the view adds <see cref="Vertical"/> and
/// <see cref="Horizontal"/> to its visual children, tells the sizes (<see cref="Update"/>) and paints with <see cref="X"/> / <see cref="Y"/>.
/// Shown only when the content is larger than the viewport. One per view.
/// </summary>
internal sealed class ScrollPair
{
    private readonly Action _changed;
    private bool _syncing;
    private double _contentWidth;
    private double _contentHeight;
    private double _viewWidth;
    private double _viewHeight;

    public ScrollPair(Action changed)
    {
        _changed = changed;
        Vertical = new ScrollBar { Orientation = Orientation.Vertical, SmallChange = 20, Minimum = 0, IsVisible = false };
        Horizontal = new ScrollBar { Orientation = Orientation.Horizontal, SmallChange = 40, Minimum = 0, IsVisible = false };
        Vertical.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_syncing)
            {
                SetY(Vertical.Value);
            }
        };
        Horizontal.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_syncing)
            {
                SetX(Horizontal.Value);
            }
        };
    }

    public ScrollBar Vertical { get; }

    public ScrollBar Horizontal { get; }

    /// <summary>The horizontal scroll position (px).</summary>
    public double X { get; private set; }

    /// <summary>The vertical scroll position (px).</summary>
    public double Y { get; private set; }

    public double MaxX => Math.Max(0, _contentWidth - _viewWidth);

    public double MaxY => Math.Max(0, _contentHeight - _viewHeight);

    /// <summary>The width the vertical bar takes while it is shown.</summary>
    public double VerticalWidth => Vertical.IsVisible ? Vertical.DesiredSize.Width : 0;

    /// <summary>The height the horizontal bar takes while it is shown.</summary>
    public double HorizontalHeight => Horizontal.IsVisible ? Horizontal.DesiredSize.Height : 0;

    public void Measure()
    {
        Vertical.Measure(Size.Infinity);
        Horizontal.Measure(Size.Infinity);
    }

    /// <summary>Places the bars at the right and the bottom of <paramref name="size"/> (below <paramref name="top"/>).</summary>
    public void Arrange(Size size, double top = 0)
    {
        var barWidth = Vertical.DesiredSize.Width;
        var barHeight = Horizontal.DesiredSize.Height;
        Vertical.Arrange(new Rect(size.Width - barWidth, top, barWidth, Math.Max(0, size.Height - top - HorizontalHeight)));
        Horizontal.Arrange(new Rect(0, size.Height - barHeight, Math.Max(0, size.Width - VerticalWidth), barHeight));
    }

    /// <summary>The content and viewport sizes (the viewport without the bars); shows or hides the bars and keeps the positions in range.</summary>
    public void Update(double contentWidth, double contentHeight, double viewWidth, double viewHeight)
    {
        _contentWidth = contentWidth;
        _contentHeight = contentHeight;
        _viewWidth = Math.Max(0, viewWidth);
        _viewHeight = Math.Max(0, viewHeight);
        Vertical.IsVisible = MaxY > 0.5;
        Horizontal.IsVisible = MaxX > 0.5;
        X = Math.Clamp(X, 0, MaxX);
        Y = Math.Clamp(Y, 0, MaxY);
        Sync();
    }

    public void SetX(double value)
    {
        var x = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, MaxX);
        if (Math.Abs(x - X) < 0.01)
        {
            return;
        }

        X = x;
        Sync();
        _changed();
    }

    public void SetY(double value)
    {
        var y = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, MaxY);
        if (Math.Abs(y - Y) < 0.01)
        {
            return;
        }

        Y = y;
        Sync();
        _changed();
    }

    /// <summary>Back to the top left (a new content).</summary>
    public void Reset()
    {
        X = 0;
        Y = 0;
        Sync();
    }

    private void Sync()
    {
        _syncing = true;
        try
        {
            Vertical.Maximum = MaxY;
            Vertical.ViewportSize = _viewHeight;
            Vertical.LargeChange = Math.Max(20, _viewHeight - 40);
            Vertical.Value = Y;
            Horizontal.Maximum = MaxX;
            Horizontal.ViewportSize = _viewWidth;
            Horizontal.LargeChange = Math.Max(40, _viewWidth - 80);
            Horizontal.Value = X;
        }
        finally
        {
            _syncing = false;
        }
    }
}
