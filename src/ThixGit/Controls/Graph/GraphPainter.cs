using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace ThixGit.Controls.Graph;

/// <summary>
/// The paint of one graph control in one theme mode: the brushes of MatDesktop's theme (<c>Mat.*</c>), the lane colours of the data palette
/// (<see cref="DataColors"/>), the fonts of the window, pens and icon geometries. Made again when the mode changes; one per control, so two
/// graphs in one window never share state.
/// </summary>
internal sealed class GraphPainter
{
    public const double LaneThickness = 2.5;

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private readonly Control _control;
    private readonly Dictionary<(int Color, bool Dashed), Pen> _lanePens = [];
    private readonly Dictionary<int, Pen> _thinPens = [];
    private readonly Dictionary<int, Pen> _workInProgressPens = [];
    private readonly Dictionary<IBrush, Pen> _outlinePens = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, (Geometry? Stroke, Geometry? Fill)> _icons = [];
    private readonly Dictionary<string, FormattedText> _initials = new(StringComparer.Ordinal);

    public GraphPainter(Control control)
    {
        _control = control;
        IsDark = ChartPaint.IsDark(control);
        Surface = Brush("Mat.Surface");
        Text = Brush("Mat.Text");
        TextMuted = Brush("Mat.TextMuted");
        TextFaint = Brush("Mat.TextFaint");
        Border = Brush("Mat.Border");
        Selection = Brush("Mat.AccentSoft");
        Hover = Brush("Mat.Surface2");
        Neutral = Brush("Mat.Surface3");
        SearchHit = Brush("Mat.Warning");
        Accent = Brush("Mat.Accent");
        OnLane = DataColors.LabelOnFill(dark: true);
        Font = TextElement.GetFontFamily(control);
        Mono = control.TryFindResource("Mat.Mono", control.ActualThemeVariant, out var mono) && mono is FontFamily family ? family : Font;
        AccentPen = new Pen(Accent, 1.5);
        BorderPen = new Pen(Border, 1);
    }

    public bool IsDark { get; }

    public IBrush Surface { get; }

    public IBrush Text { get; }

    public IBrush TextMuted { get; }

    public IBrush TextFaint { get; }

    public IBrush Border { get; }

    public IBrush Selection { get; }

    public IBrush Hover { get; }

    public IBrush Neutral { get; }

    /// <summary>The mark behind a search hit (drawn at a third of its strength).</summary>
    public IBrush SearchHit { get; }

    public IBrush Accent { get; }

    /// <summary>White: the initials on a node.</summary>
    public IBrush OnLane { get; }

    public FontFamily Font { get; }

    public FontFamily Mono { get; }

    public Pen AccentPen { get; }

    public Pen BorderPen { get; }

    public IBrush Lane(int color) => DataColors.Brush(color, IsDark);

    public IBrush SoftLane(int color) => DataColors.Soft(color, IsDark);

    /// <summary>The pen of a lane line: 2.5 px, round ends and joins; dashed = the dotted line of the work in progress.</summary>
    public Pen LanePen(int color, bool dashed)
    {
        if (!_lanePens.TryGetValue((color, dashed), out var pen))
        {
            pen = new Pen(Lane(color), LaneThickness, dashed ? new DashStyle([0.01, 2.2], 0) : null, PenLineCap.Round, PenLineJoin.Round);
            _lanePens[(color, dashed)] = pen;
        }

        return pen;
    }

    /// <summary>A hairline in a lane colour (the connector from the chips to the node, the outline of a remote chip).</summary>
    public Pen ThinPen(int color)
    {
        if (!_thinPens.TryGetValue(color, out var pen))
        {
            pen = new Pen(Lane(color), 1.25, lineCap: PenLineCap.Round);
            _thinPens[color] = pen;
        }

        return pen;
    }

    /// <summary>The dashed circle of the WIP node.</summary>
    public Pen WorkInProgressNodePen(int color)
    {
        if (!_workInProgressPens.TryGetValue(color, out var pen))
        {
            pen = new Pen(Lane(color), 1.75, new DashStyle([1.6, 1.3], 0));
            _workInProgressPens[color] = pen;
        }

        return pen;
    }

    /// <summary>The ring around a node in the colour behind it: lines passing close by keep a little air to the node.</summary>
    public Pen OutlinePen(IBrush background)
    {
        if (!_outlinePens.TryGetValue(background, out var pen))
        {
            pen = new Pen(background, 2);
            _outlinePens[background] = pen;
        }

        return pen;
    }

    /// <summary>A line of a lane: straight when it stays in its lane, a smooth S-shaped cubic Bézier when it changes lanes.</summary>
    public static void DrawLaneLine(DrawingContext context, Pen pen, Point from, Point to)
    {
        if (Math.Abs(from.X - to.X) < 0.5)
        {
            context.DrawLine(pen, from, to);
            return;
        }

        var middle = (from.Y + to.Y) / 2;
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(from, false);
            figure.CubicBezierTo(new Point(from.X, middle), new Point(to.X, middle), to);
            figure.EndFigure(false);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    /// <summary>A text in the font of the window, cut with "…" at <paramref name="maxWidth"/>.</summary>
    public FormattedText Label(string text, double size, IBrush brush, FontWeight weight = FontWeight.Normal, bool mono = false,
        double maxWidth = double.PositiveInfinity)
    {
        var formatted = new FormattedText(text, German, FlowDirection.LeftToRight, new Typeface(mono ? Mono : Font, FontStyle.Normal, weight), size, brush);
        if (!double.IsPositiveInfinity(maxWidth))
        {
            formatted.MaxTextWidth = Math.Max(1, maxWidth);
            formatted.MaxLineCount = 1;
            formatted.Trimming = TextTrimming.CharacterEllipsis;
        }

        return formatted;
    }

    /// <summary>The two letters on a node (made once per text).</summary>
    public FormattedText Initials(string initials)
    {
        if (!_initials.TryGetValue(initials, out var text))
        {
            text = Label(initials, 8.5, OnLane, FontWeight.Bold);
            _initials[initials] = text;
        }

        return text;
    }

    /// <summary>Draws an icon of MatDesktop's sprite (24 grid, line of 2) into <paramref name="bounds"/>.</summary>
    public void DrawIcon(DrawingContext context, string name, Rect bounds, IBrush brush, double strokeWidth = 2.2)
    {
        var (stroke, fill) = Icon(name);
        if (stroke is null)
        {
            return;
        }

        var scale = Math.Min(bounds.Width, bounds.Height) / 24.0;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(bounds.X, bounds.Y)))
        {
            context.DrawGeometry(null, new Pen(brush, strokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), stroke);
            if (fill is not null)
            {
                context.DrawGeometry(brush, null, fill);
            }
        }
    }

    /// <summary>A brush of the theme; transparent when the theme has none (a control outside of a window).</summary>
    private IBrush Brush(string key) => ChartPaint.Brush(_control, key) ?? new ImmutableSolidColorBrush(default(Color));

    private (Geometry? Stroke, Geometry? Fill) Icon(string name)
    {
        if (!_icons.TryGetValue(name, out var icon))
        {
            var stroke = _control.TryFindResource("MatIcon." + name, out var found) ? found as Geometry : null;
            var fill = _control.TryFindResource("MatIcon." + name + ".Fill", out var foundFill) ? foundFill as Geometry : null;
            icon = (stroke, fill);
            _icons[name] = icon;
        }

        return icon;
    }
}
