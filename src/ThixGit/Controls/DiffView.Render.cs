using System.Globalization;
using Avalonia;
using Avalonia.Media;
using ThixGit.Core.Git;

namespace ThixGit.Controls;

/// <summary>The painting of <see cref="DiffView"/>: notices, hunk headers with their buttons, the lines with gutters, tints and word marks.</summary>
public sealed partial class DiffView
{
    private const double ButtonHeight = 24;
    private const double ButtonGap = 6;
    private const double ButtonPadding = 10;
    private const double ButtonIcon = 13;

    /// <summary>The buttons of the hunk headers as the last paint placed them (for the pointer).</summary>
    private readonly List<HunkButton> _buttons = [];

    /// <summary>The sticky header of the last paint (hunk, rectangle in control coordinates), when one was drawn.</summary>
    private (int Hunk, Rect Bounds)? _sticky;

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var paint = Paint;
        _buttons.Clear();
        _sticky = null;
        var view = new Rect(0, 0, ViewWidth, ViewHeight);
        context.FillRectangle(paint.Surface, new Rect(Bounds.Size));
        if (_diff is null)
        {
            RenderedRowCount = 0;
            return;
        }

        if (_diff.IsBinary || _diff.IsTooLarge || _diff.Hunks.Count == 0)
        {
            RenderedRowCount = 0;
            RenderEmptyNotice(context, paint, view);
            return;
        }

        using (context.PushClip(view))
        {
            var first = Math.Max(0, RowAt(_scroll.Y));
            var count = 0;
            for (var row = first; row < _rows.Count && _tops[row] - _scroll.Y < view.Height; row++)
            {
                RenderRow(context, paint, row, _tops[row] - _scroll.Y);
                count++;
            }

            RenderedRowCount = count;

            RenderStickyHeader(context, paint, first, view);
        }
    }

    private void RenderRow(DrawingContext context, DiffPaint paint, int row, double y)
    {
        var item = _rows[row];
        switch (item.Kind)
        {
            case DiffRowKind.Notice:
                RenderModeNotice(context, paint, y);
                break;
            case DiffRowKind.HunkHeader:
                RenderHunkHeader(context, paint, item.Hunk, y, isSticky: false);
                break;
            default:
                if (_layout == DiffLayout.Unified)
                {
                    RenderUnifiedLine(context, paint, row, item, y);
                }
                else
                {
                    RenderSide(context, paint, row, item.Hunk, item.Left, 0, y, isOld: true);
                    RenderSide(context, paint, row, item.Hunk, item.Right, HalfWidth + 1, y, isOld: false);
                    context.DrawLine(paint.BorderPen, new Point(HalfWidth + 0.5, y), new Point(HalfWidth + 0.5, y + RowHeight));
                }

                break;
        }
    }

    // ---- notices ------------------------------------------------------------------------------------------------

    private void RenderEmptyNotice(DrawingContext context, DiffPaint paint, Rect view)
    {
        var diff = _diff!;
        var (icon, title, text) = diff.IsBinary
            ? ("file", T("Binärdatei", "Binary file"), T("Für Binärdateien gibt es keine Textansicht.", "Binary files have no text view."))
            : diff.IsTooLarge
                ? ("alert", T("Zu groß für die Anzeige", "Too large to show"), T("Die Änderung hat mehr als 5 MB oder 20 000 Zeilen.", "The change has more than 5 MB or 20,000 lines."))
                : DiffRows.HasModeChange(diff)
                    ? ("info", T("Nur der Dateimodus hat sich geändert", "Only the file mode has changed"), $"{diff.OldMode} → {diff.NewMode}")
                    : ("file-text", T("Keine Textänderungen", "No text changes"), diff.Kind == FileChangeKind.Added ? T("Die Datei ist leer.", "The file is empty.") : T("Der Inhalt ist gleich geblieben.", "The content is unchanged."));
        var titleText = paint.Label(title, paint.Text, 15, bold: true, maxWidth: Math.Max(40, view.Width - 48));
        var bodyText = paint.Label(text, paint.TextMuted, 13, maxWidth: Math.Max(40, view.Width - 48));
        var height = 36 + 14 + titleText.Height + 6 + bodyText.Height;
        var top = Math.Max(16, (view.Height - height) / 2);
        var center = view.Width / 2;
        var circle = new Rect(center - 26, top - 8, 52, 52);
        context.DrawEllipse(paint.Surface2, null, circle.Center, 26, 26);
        paint.DrawIcon(context, icon, new Rect(center - 13, top + 5, 26, 26), paint.TextMuted, 1.8);
        context.DrawText(titleText, new Point(center - titleText.Width / 2, top + 50));
        context.DrawText(bodyText, new Point(center - bodyText.Width / 2, top + 50 + titleText.Height + 6));
    }

    private void RenderModeNotice(DrawingContext context, DiffPaint paint, double y)
    {
        var diff = _diff!;
        paint.DrawIcon(context, "info", new Rect(14, y + 8, 14, 14), paint.TextMuted);
        var text = paint.Label(F("Dateimodus {0} → {1}", "File mode {0} → {1}", diff.OldMode, diff.NewMode), paint.TextMuted);
        context.DrawText(text, new Point(36, y + (NoticeHeight - text.Height) / 2));
        context.DrawLine(paint.BorderPen, new Point(0, y + NoticeHeight - 0.5), new Point(ViewWidth, y + NoticeHeight - 0.5));
    }

    // ---- hunk headers ---------------------------------------------------------------------------------------------

    private void RenderStickyHeader(DrawingContext context, DiffPaint paint, int first, Rect view)
    {
        if (first >= _rows.Count || _scroll.Y <= 0)
        {
            return;
        }

        var hunk = _rows[first].Hunk;
        if (hunk < 0)
        {
            return;
        }

        var headerRow = HeaderRowOf(hunk);
        if (headerRow < 0 || _tops[headerRow] - _scroll.Y >= 0)
        {
            return;
        }

        // pushed up by the header of the next hunk
        var top = 0.0;
        var next = HeaderRowOf(hunk + 1);
        if (next >= 0)
        {
            top = Math.Min(0, _tops[next] - _scroll.Y - HunkHeaderHeight);
        }

        var bounds = new Rect(0, top, view.Width, HunkHeaderHeight);
        _sticky = (hunk, bounds);
        RenderHunkHeader(context, paint, hunk, top, isSticky: true);
    }

    private int HeaderRowOf(int hunk)
    {
        for (var row = 0; row < _rows.Count; row++)
        {
            if (_rows[row].Kind == DiffRowKind.HunkHeader && _rows[row].Hunk == hunk)
            {
                return row;
            }
        }

        return -1;
    }

    private void RenderHunkHeader(DrawingContext context, DiffPaint paint, int hunk, double y, bool isSticky)
    {
        var width = ViewWidth;
        var band = new Rect(0, y, width, HunkHeaderHeight);
        context.FillRectangle(paint.Background2, band);
        if (y > 0.5 || isSticky)
        {
            context.DrawLine(paint.BorderPen, new Point(0, y + 0.5), new Point(width, y + 0.5));
        }

        context.DrawLine(paint.BorderPen, new Point(0, y + HunkHeaderHeight - 0.5), new Point(width, y + HunkHeaderHeight - 0.5));

        // the buttons from the right: positive to negative, left to right
        var buttonsLeft = PlaceButtons(context, paint, hunk, y, width);

        var header = _diff!.Hunks[hunk].Header;
        var (range, context2) = SplitHeader(header);
        var x = 14.0;
        var rangeText = paint.Label(range, paint.TextMuted, 12, mono: true, maxWidth: Math.Max(1, buttonsLeft - x - 12));
        context.DrawText(rangeText, new Point(x, y + (HunkHeaderHeight - rangeText.Height) / 2));
        x += rangeText.WidthIncludingTrailingWhitespace + 10;
        if (context2.Length > 0 && buttonsLeft - x > 40)
        {
            var contextText = paint.Label(context2, paint.Text, 12, mono: true, maxWidth: buttonsLeft - x - 12);
            context.DrawText(contextText, new Point(x, y + (HunkHeaderHeight - contextText.Height) / 2));
        }
    }

    /// <summary>"@@ -12,7 +12,9 @@ void Main()" → ("@@ -12,7 +12,9 @@", "void Main()").</summary>
    private static (string Range, string Context) SplitHeader(string header)
    {
        var end = header.IndexOf("@@", 2, StringComparison.Ordinal);
        return end < 0 ? (header, "") : (header[..(end + 2)], header[(end + 2)..].Trim());
    }

    /// <summary>Draws the buttons of a hunk header right-aligned and returns where they begin.</summary>
    private double PlaceButtons(DrawingContext context, DiffPaint paint, int hunk, double y, double width)
    {
        var withSelection = HunksWithSelection().Contains(hunk);
        var buttons = new List<(DiffActions Action, string Icon, string Text)>();
        if (_actions.HasFlag(DiffActions.Stage))
        {
            buttons.Add((DiffActions.Stage, "plus", withSelection ? T("Auswahl stagen", "Stage selection") : T("Hunk stagen", "Stage hunk")));
        }

        if (_actions.HasFlag(DiffActions.Unstage))
        {
            buttons.Add((DiffActions.Unstage, "minus", withSelection ? T("Auswahl zurücknehmen", "Unstage selection") : T("Hunk zurücknehmen", "Unstage hunk")));
        }

        if (_actions.HasFlag(DiffActions.Discard))
        {
            buttons.Add((DiffActions.Discard, "undo", withSelection ? T("Auswahl verwerfen", "Discard selection") : T("Verwerfen", "Discard")));
        }

        var right = width - 10;
        var top = y + (HunkHeaderHeight - ButtonHeight) / 2;
        for (var index = buttons.Count - 1; index >= 0; index--)
        {
            var (action, icon, text) = buttons[index];
            var foreground = action == DiffActions.Discard ? paint.DangerText : action == DiffActions.Stage ? paint.AccentText : paint.Text;
            var label = paint.Label(text, foreground, 12);
            var buttonWidth = ButtonPadding + ButtonIcon + 6 + label.Width + ButtonPadding;
            var bounds = new Rect(right - buttonWidth, top, buttonWidth, ButtonHeight);
            var hovered = _hoverButton is { } hover && hover.Hunk == hunk && hover.Action == action;
            var fill = action == DiffActions.Stage ? paint.AccentSoft : hovered ? paint.Surface3 : paint.Surface;
            context.DrawRectangle(fill, action == DiffActions.Stage ? null : paint.BorderPen, bounds.Deflate(0.5), 7, 7);
            if (hovered && action == DiffActions.Stage)
            {
                context.DrawRectangle(paint.Hover, null, bounds, 7, 7);
            }

            paint.DrawIcon(context, icon, new Rect(bounds.X + ButtonPadding, top + (ButtonHeight - ButtonIcon) / 2, ButtonIcon, ButtonIcon), foreground, 2.4);
            context.DrawText(label, new Point(bounds.X + ButtonPadding + ButtonIcon + 6, top + (ButtonHeight - label.Height) / 2));
            _buttons.Add(new HunkButton(hunk, action, bounds, withSelection));
            right = bounds.X - ButtonGap;
        }

        if (withSelection)
        {
            var count = SelectedChangeCount;
            var note = paint.Label(count == 1 ? T("1 Zeile ausgewählt", "1 line selected") : F("{0} Zeilen ausgewählt", "{0} lines selected", count), paint.TextMuted, 12);
            if (right - note.Width - 8 > 160)
            {
                context.DrawText(note, new Point(right - note.Width - 4, y + (HunkHeaderHeight - note.Height) / 2));
                right -= note.Width + 12;
            }
        }

        return right;
    }

    // ---- lines -----------------------------------------------------------------------------------------------------

    private void RenderUnifiedLine(DrawingContext context, DiffPaint paint, int row, DiffRow item, double y)
    {
        var line = _diff!.Hunks[item.Hunk].Lines[item.Left];
        var width = ViewWidth;
        var number = NumberWidth;
        var gutter = 2 * number;
        var rect = new Rect(0, y, width, RowHeight);
        FillLine(context, paint, line.Kind, rect, gutter);
        if (row == _hoverRow && !_selected.Contains(row))
        {
            context.FillRectangle(paint.Hover, rect);
        }

        if (_selected.Contains(row))
        {
            context.FillRectangle(paint.Selection, rect);
            context.FillRectangle(paint.Accent, new Rect(0, y, 3, RowHeight));
        }

        var numberBrush = line.Kind == DiffLineKind.Context ? paint.TextFaint : paint.TextMuted;
        DrawNumber(context, paint, line.OldNumber, number, y, numberBrush);
        DrawNumber(context, paint, line.NewNumber, gutter, y, numberBrush);
        DrawSign(context, paint, line.Kind, gutter, y);
        DrawCode(context, paint, item.Hunk, item.Left, line, gutter + SignWidth + TextGap, width, y);
    }

    private void RenderSide(DrawingContext context, DiffPaint paint, int row, int hunk, int index, double left, double y, bool isOld)
    {
        var right = isOld ? HalfWidth : ViewWidth;
        var rect = new Rect(left, y, Math.Max(0, right - left), RowHeight);
        if (index < 0)
        {
            context.FillRectangle(paint.Background2, rect);
            return;
        }

        var line = _diff!.Hunks[hunk].Lines[index];
        var number = NumberWidth;
        FillLine(context, paint, line.Kind, rect, left + number);
        if (row == _hoverRow && !_selected.Contains(row))
        {
            context.FillRectangle(paint.Hover, rect);
        }

        if (_selected.Contains(row))
        {
            context.FillRectangle(paint.Selection, rect);
            context.FillRectangle(paint.Accent, new Rect(left, y, 3, RowHeight));
        }

        var numberBrush = line.Kind == DiffLineKind.Context ? paint.TextFaint : paint.TextMuted;
        DrawNumber(context, paint, isOld ? line.OldNumber : line.NewNumber, left + number, y, numberBrush);
        DrawSign(context, paint, line.Kind, left + number, y);
        DrawCode(context, paint, hunk, index, line, left + number + SignWidth + TextGap, right, y);
    }

    /// <summary>The tint of the line and its gutter (up to <paramref name="gutterRight"/>).</summary>
    private static void FillLine(DrawingContext context, DiffPaint paint, DiffLineKind kind, Rect rect, double gutterRight)
    {
        if (kind == DiffLineKind.Added)
        {
            context.FillRectangle(paint.AddedBackground, rect);
            context.FillRectangle(paint.AddedGutter, new Rect(rect.X, rect.Y, Math.Max(0, gutterRight - rect.X), rect.Height));
        }
        else if (kind == DiffLineKind.Removed)
        {
            context.FillRectangle(paint.RemovedBackground, rect);
            context.FillRectangle(paint.RemovedGutter, new Rect(rect.X, rect.Y, Math.Max(0, gutterRight - rect.X), rect.Height));
        }
    }

    /// <summary>A line number right-aligned before <paramref name="right"/>.</summary>
    private static void DrawNumber(DrawingContext context, DiffPaint paint, int? value, double right, double y, IBrush brush)
    {
        if (value is not { } number)
        {
            return;
        }

        var text = paint.Label(number.ToString(CultureInfo.InvariantCulture), brush, 11.5, mono: true);
        context.DrawText(text, new Point(right - 10 - text.Width, y + (RowHeight - text.Height) / 2));
    }

    private static void DrawSign(DrawingContext context, DiffPaint paint, DiffLineKind kind, double x, double y)
    {
        var (sign, brush) = kind switch
        {
            DiffLineKind.Added => ("+", paint.AddedSign),
            DiffLineKind.Removed => ("−", paint.RemovedSign),
            _ => ("", paint.TextFaint),
        };
        if (sign.Length == 0)
        {
            return;
        }

        var text = paint.Code(sign, brush);
        context.DrawText(text, new Point(x + (SignWidth - text.Width) / 2, y + (RowHeight - text.Height) / 2));
    }

    /// <summary>The code of a line from <paramref name="left"/> to <paramref name="right"/>, scrolled horizontally, with its word marks.</summary>
    private void DrawCode(DrawingContext context, DiffPaint paint, int hunk, int index, DiffLine line, double left, double right, double y)
    {
        if (right - left < 4)
        {
            return;
        }

        using (context.PushClip(new Rect(left - 2, y, right - left + 2, RowHeight)))
        {
            var x = left - _scroll.X;
            if (line.Kind == DiffLineKind.NoNewlineAtEnd)
            {
                paint.DrawIcon(context, "wrap-text", new Rect(x, y + 4, 12, 12), paint.TextFaint, 2);
                var note = paint.Label(T("Kein Zeilenumbruch am Dateiende", "No newline at end of file"), paint.TextFaint, 12, italic: true);
                context.DrawText(note, new Point(x + 18, y + (RowHeight - note.Height) / 2));
                return;
            }

            var (display, map) = TabExpansion.Expand(line.Text, _tabWidth);
            var text = paint.Code(display, paint.Text);
            var origin = new Point(x, y + (RowHeight - text.Height) / 2);
            if (_words.TryGetValue((hunk, index), out var ranges))
            {
                var mark = line.Kind == DiffLineKind.Added ? paint.AddedWord : paint.RemovedWord;
                foreach (var (start, length) in ranges)
                {
                    var from = map is null ? start : map[start];
                    var to = map is null ? start + length : map[Math.Min(start + length, map.Length - 1)];
                    var from2 = Math.Clamp(from, 0, display.Length);
                    var to2 = Math.Clamp(to, from2, display.Length);
                    if (to2 > from2)
                    {
                        var box = new Rect(origin.X + from2 * paint.CharWidth, y + 2, (to2 - from2) * paint.CharWidth, RowHeight - 4);
                        context.DrawRectangle(mark, null, box, 3, 3);
                    }
                }
            }

            context.DrawText(text, origin);
            if (_mixedEndings && line.HasCarriageReturn)
            {
                var marker = paint.Code("↵", paint.TextFaint);
                context.DrawText(marker, new Point(origin.X + text.WidthIncludingTrailingWhitespace + 4, origin.Y));
            }
        }
    }

    /// <summary>A button of a hunk header: which hunk, what it does, where it was drawn, whether it acts on the selection.</summary>
    private sealed record HunkButton(int Hunk, DiffActions Action, Rect Bounds, bool ForSelection);
}
