using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace ThixGit.Controls;

/// <summary>
/// The paint of one drawn text view (<see cref="DiffView"/>, <see cref="Views.BlameView"/>) in one theme mode: the brushes of MatDesktop's theme
/// (<c>Mat.*</c>) – the tints of added and removed lines are the theme's success and danger colours –, the monospace font of the theme (or the
/// platform stack), its character width, and the icons of MatDesktop's sprite. Made again when the mode changes; one per control.
/// </summary>
internal sealed class DiffPaint
{
    public const double MonoSize = 12.5;
    public const double UiSize = 12;

    /// <summary>The platform stack when the theme has no monospace font.</summary>
    public const string MonoStack = "Cascadia Mono, Consolas, SF Mono, Menlo, monospace";

    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    private readonly Control _control;
    private readonly Dictionary<string, (Geometry? Stroke, Geometry? Fill)> _icons = [];

    public DiffPaint(Control control)
    {
        _control = control;
        IsDark = ChartPaint.IsDark(control);
        Surface = Brush("Mat.Surface");
        Surface2 = Brush("Mat.Surface2");
        Surface3 = Brush("Mat.Surface3");
        Background2 = Brush("Mat.Bg2");
        Text = Brush("Mat.Text");
        TextMuted = Brush("Mat.TextMuted");
        TextFaint = Brush("Mat.TextFaint");
        Border = Brush("Mat.Border");
        Accent = Brush("Mat.Accent");
        AccentText = Brush("Mat.AccentText");
        AccentSoft = Brush("Mat.AccentSoft");
        AddedBackground = Brush("Mat.SuccessBg");
        RemovedBackground = Brush("Mat.DangerBg");
        AddedSign = Brush("Mat.SuccessText");
        RemovedSign = Brush("Mat.DangerText");
        DangerText = Brush("Mat.DangerText");
        AddedWord = Alpha(Brush("Mat.Success"), IsDark ? 0.34 : 0.26);
        RemovedWord = Alpha(Brush("Mat.Danger"), IsDark ? 0.36 : 0.24);
        AddedGutter = Alpha(Brush("Mat.Success"), IsDark ? 0.12 : 0.10);
        RemovedGutter = Alpha(Brush("Mat.Danger"), IsDark ? 0.12 : 0.08);
        Selection = Alpha(Accent, IsDark ? 0.18 : 0.12);
        Hover = Alpha(Brush("Mat.Text"), IsDark ? 0.05 : 0.035);
        BorderPen = new Pen(Border, 1);
        AccentPen = new Pen(Accent, 1.5);

        Font = TextElement.GetFontFamily(control);
        Mono = control.TryFindResource("Mat.Mono", control.ActualThemeVariant, out var mono) && mono is FontFamily family
            ? family
            : new FontFamily(MonoStack);
        MonoFace = new Typeface(Mono);
        UiFace = new Typeface(Font);
        UiBold = new Typeface(Font, FontStyle.Normal, FontWeight.SemiBold);
        MonoItalic = new Typeface(Mono, FontStyle.Italic);
        var sample = new FormattedText(new string('M', 40), German, FlowDirection.LeftToRight, MonoFace, MonoSize, Text);
        CharWidth = Math.Max(4, sample.WidthIncludingTrailingWhitespace / 40);
    }

    public bool IsDark { get; }

    public IBrush Surface { get; }

    public IBrush Surface2 { get; }

    public IBrush Surface3 { get; }

    public IBrush Background2 { get; }

    public IBrush Text { get; }

    public IBrush TextMuted { get; }

    public IBrush TextFaint { get; }

    public IBrush Border { get; }

    public IBrush Accent { get; }

    public IBrush AccentText { get; }

    public IBrush AccentSoft { get; }

    public IBrush AddedBackground { get; }

    public IBrush RemovedBackground { get; }

    public IBrush AddedSign { get; }

    public IBrush RemovedSign { get; }

    public IBrush DangerText { get; }

    /// <summary>The mark behind a changed word of an added line (the success colour, translucent over the tint).</summary>
    public IBrush AddedWord { get; }

    public IBrush RemovedWord { get; }

    /// <summary>The gutter of an added line: a little stronger than the line.</summary>
    public IBrush AddedGutter { get; }

    public IBrush RemovedGutter { get; }

    /// <summary>Selected lines: the accent, translucent over the tint of the line.</summary>
    public IBrush Selection { get; }

    public IBrush Hover { get; }

    public Pen BorderPen { get; }

    public Pen AccentPen { get; }

    public FontFamily Font { get; }

    public FontFamily Mono { get; }

    public Typeface MonoFace { get; }

    public Typeface MonoItalic { get; }

    public Typeface UiFace { get; }

    public Typeface UiBold { get; }

    /// <summary>The advance of one character of the monospace font at <see cref="MonoSize"/>.</summary>
    public double CharWidth { get; }

    public FormattedText Code(string text, IBrush brush) =>
        new(text, German, FlowDirection.LeftToRight, MonoFace, MonoSize, brush);

    /// <summary>A text in the font of the window, cut with "…" at <paramref name="maxWidth"/>.</summary>
    public FormattedText Label(string text, IBrush brush, double size = UiSize, bool bold = false, double maxWidth = double.PositiveInfinity, bool mono = false, bool italic = false)
    {
        var face = mono ? (italic ? MonoItalic : MonoFace) : bold ? UiBold : italic ? new Typeface(Font, FontStyle.Italic) : UiFace;
        var formatted = new FormattedText(text, German, FlowDirection.LeftToRight, face, size, brush);
        if (!double.IsPositiveInfinity(maxWidth))
        {
            formatted.MaxTextWidth = Math.Max(1, maxWidth);
            formatted.MaxLineCount = 1;
            formatted.Trimming = TextTrimming.CharacterEllipsis;
        }

        return formatted;
    }

    /// <summary>Draws an icon of MatDesktop's sprite (24 grid) into <paramref name="bounds"/>.</summary>
    public void DrawIcon(DrawingContext context, string name, Rect bounds, IBrush brush, double strokeWidth = 2.2)
    {
        if (!_icons.TryGetValue(name, out var icon))
        {
            var stroke = _control.TryFindResource("MatIcon." + name, out var found) ? found as Geometry : null;
            var fill = _control.TryFindResource("MatIcon." + name + ".Fill", out var foundFill) ? foundFill as Geometry : null;
            icon = (stroke, fill);
            _icons[name] = icon;
        }

        if (icon.Stroke is null)
        {
            return;
        }

        var scale = Math.Min(bounds.Width, bounds.Height) / 24.0;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(bounds.X, bounds.Y)))
        {
            context.DrawGeometry(null, new Pen(brush, strokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), icon.Stroke);
            if (icon.Fill is not null)
            {
                context.DrawGeometry(brush, null, icon.Fill);
            }
        }
    }

    /// <summary>A brush of the theme; transparent when the theme has none (a control outside of a window).</summary>
    private IBrush Brush(string key) => ChartPaint.Brush(_control, key) ?? new ImmutableSolidColorBrush(default(Color));

    /// <summary>A theme colour at a lower opacity (still the theme's colour: nothing of its own).</summary>
    private static IBrush Alpha(IBrush brush, double opacity)
    {
        if (brush is not ISolidColorBrush solid)
        {
            return brush;
        }

        var color = solid.Color;
        return new ImmutableSolidColorBrush(new Color((byte)Math.Round(color.A * opacity), color.R, color.G, color.B));
    }
}

/// <summary>Expands tabs of a line to spaces for a monospace display and maps character positions of the original to the display.</summary>
internal static class TabExpansion
{
    /// <summary>The display text and, when tabs were expanded, the display position of every original position (Length + 1 entries).</summary>
    public static (string Text, int[]? Map) Expand(string text, int tabWidth)
    {
        if (text.IndexOf('\t') < 0)
        {
            return (text, null);
        }

        var width = Math.Max(1, tabWidth);
        var builder = new System.Text.StringBuilder(text.Length + 16);
        var map = new int[text.Length + 1];
        for (var index = 0; index < text.Length; index++)
        {
            map[index] = builder.Length;
            if (text[index] == '\t')
            {
                builder.Append(' ', width - builder.Length % width);
            }
            else
            {
                builder.Append(text[index]);
            }
        }

        map[text.Length] = builder.Length;
        return (builder.ToString(), map);
    }

    /// <summary>The display length of a line (for the width of the horizontal scroll range).</summary>
    public static int DisplayLength(string text, int tabWidth)
    {
        if (text.IndexOf('\t') < 0)
        {
            return text.Length;
        }

        var width = Math.Max(1, tabWidth);
        var length = 0;
        foreach (var c in text)
        {
            length += c == '\t' ? width - length % width : 1;
        }

        return length;
    }
}
